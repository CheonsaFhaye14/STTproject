using System.Globalization;
using ClosedXML.Excel;
using STTproject.Features.Admin.CompanyItem.DTOs;
using STTproject.Features.Admin.ImportTemplate.DTOs;
using STTproject.Features.Admin.ImportTemplate.Services;
using STTproject.Features.Admin.Subdistributor.DTOs;

namespace STTproject.Features.Admin.CompanyItem.Services;

// Unified import: one file, no mode selection. Columns come from the Company Item import template.
public sealed class ImportCompanyItemsService
{
    private const string Kcpi = "KCPI";
    private const string ImportType = "CompanyItem";

    private readonly IAdminCompanyItemService _companyItemService;
    private readonly IImportTemplateService _templates;

    public ImportCompanyItemsService(IAdminCompanyItemService companyItemService, IImportTemplateService templates)
    {
        _companyItemService = companyItemService;
        _templates = templates;
    }

    private sealed record RawPrices(string? Price, string? Regional, string? National);
    private sealed record ParsedRow(CompanyItemImportRowResult Row, RawPrices Raw, string? FilePrincipal);
    private sealed record PriceEntry(string? Type, string Label, DateTime Date, decimal Price,
        CompanyItemImportRowResult Row, bool DateWasBlank);

    // STEPS 1–5 — read, normalize, match, plan, validate.
    public async Task<CompanyItemImportResult> PrepareFromExcelAsync(
        Stream excelStream, string? principal, CancellationToken ct = default)
    {
        principal = string.IsNullOrWhiteSpace(principal) ? null : principal.Trim();
        var result = new CompanyItemImportResult { Principal = principal };
        var principalPreSelected = principal is not null;

        if (excelStream is null || !excelStream.CanRead)
        {
            result.AddError(0, string.Empty, "Import file is missing or unreadable.");
            return result;
        }

        // The picked principal's own template wins over the global one.
        ImportTemplateEditDto? template;
        try
        {
            template = await _templates.ResolveForImportAsync(ImportType, null, principal, ct);
        }
        catch (TemplateSelectionRequiredException ex)
        {
            result.AddError(0, string.Empty, ex.Message);
            return result;
        }
        if (template is null)
        {
            result.AddError(0, string.Empty,
                (principal is null
                    ? "No active global Company Item import template was found."
                    : $"No active Company Item import template was found for {principal} and there is no global default.") +
                " Ask an admin to set one up under Import Templates.");
            return result;
        }

        if (excelStream.CanSeek) excelStream.Position = 0;

        using var workbook = new XLWorkbook(excelStream);
        var plan = WorkbookReader.Plan(WorkbookResolver.Resolve(template, workbook), ImportType, int.MaxValue);

        // Every file header in column order, and which field each mapped one feeds.
        foreach (var sheet in plan.Sheets)
        {
            var fieldByColumn = sheet.Columns!.Headers.ToDictionary(kvp => kvp.Value, kvp => kvp.Key);
            for (var col = 1; col <= sheet.Inspection.LastCol; col++)
            {
                var header = sheet.Inspection.HeaderText(sheet.HeaderRow!.Value, sheet.HeaderRowCount, col);
                if (string.IsNullOrWhiteSpace(header)) continue;
                if (!result.OriginalHeaders.Contains(header, StringComparer.OrdinalIgnoreCase))
                    result.OriginalHeaders.Add(header);
                if (fieldByColumn.TryGetValue(col, out var field))
                    result.HeaderFields.TryAdd(header, field);
            }
        }

        if (plan.Rows is null)
        {
            foreach (var error in plan.Errors)
                result.AddError(0, string.Empty, error);
            return result;
        }

        // Step 2: read and normalize
        var parsed = new List<ParsedRow>();

        foreach (var row in plan.Rows.Rows())
        {
            if (row.Row.CellsUsed().All(c => c.IsEmpty())) continue;

            string? Get(string field) => row.Has(field) ? ReadValue(row, field) : null;

            var rowResult = new CompanyItemImportRowResult
            {
                RowNumber = row.RowNumber,
                SheetName = row.Sheet.Inspection.Name,
                CompanyItemCode = Get("CompanyItemCode") ?? string.Empty,
                CompanyItemName = Get("CompanyItemName") ?? string.Empty,
                PPG = Get("PPG"),
                Category = Get("Category"),
                StockUomName = Get("StockUom")?.Trim() ?? string.Empty
            };

            var sheet = row.Sheet;
            for (var col = 1; col <= sheet.Inspection.LastCol; col++)
            {
                var header = sheet.Inspection.HeaderText(sheet.HeaderRow!.Value, sheet.HeaderRowCount, col);
                if (!string.IsNullOrWhiteSpace(header))
                    rowResult.RawValues[header] = GetString(row.Row.Cell(col));
            }

            if (string.IsNullOrWhiteSpace(rowResult.CompanyItemCode) &&
                string.IsNullOrWhiteSpace(rowResult.CompanyItemName))
                continue;

            // Effectivity date is optional: a blank date means "effective today".
            var effCell = row.Cell("EffectivityDate");
            if (effCell is not null && !effCell.IsEmpty())
            {
                if (TryReadEffectivityDate(effCell, row.Rule("EffectivityDate")?.OptionsJson, out var effDate))
                    rowResult.PriceChangeEffectivityDate = effDate;
                else
                    rowResult.Issues.Add($"Effectivity Date '{GetString(effCell)}' is not a valid date. Use MM/dd/yyyy or yyyy-MM-dd.");
            }

            if (string.IsNullOrWhiteSpace(rowResult.CompanyItemCode))
                rowResult.Issues.Add("CompanyItem Code is required.");

            // The principal picked on the import screen always wins over the file's column.
            var filePrincipal = principalPreSelected ? principal : Get("Principal");
            parsed.Add(new ParsedRow(rowResult, new RawPrices(Get("Price"), Get("RegionalPrice"), Get("NationalPrice")), filePrincipal));
        }

        // Steps 3–5: match, plan, validate — one group per item
        var groupKeyed = parsed.GroupBy(p =>
            string.IsNullOrWhiteSpace(p.Row.CompanyItemCode)
                ? "row:" + p.Row.SheetName + ":" + p.Row.RowNumber
                : p.Row.CompanyItemCode.Trim().ToUpperInvariant());

        // Read every matching item and its price history up front (a few queries instead of two per item).
        var existingItems = await _companyItemService.GetByItemCodesAsync(
            parsed.Select(p => p.Row.CompanyItemCode).ToList(), ct);
        var histories = await _companyItemService.GetPriceHistoryRowsAsync(
            existingItems.Values.Select(i => i.CompanyItemId).ToList(), ct);

        foreach (var itemGroup in groupKeyed)
        {
            var items = itemGroup
                .OrderBy(p => p.Row.PriceChangeEffectivityDate ?? DateTime.MinValue)
                .ThenBy(p => p.Row.RowNumber)
                .ToList();

            var group = PlanGroup(items, principal, existingItems, histories);

            foreach (var r in group.Rows)
            {
                result.Rows.Add(r);
                foreach (var issue in r.Issues)
                    group.Issues.Add(new CompanyItemImportIssue(r.RowNumber, r.CompanyItemCode, issue));
            }

            result.PreparedGroups.Add(group);
        }

        result.Rows.Sort((a, b) => a.RowNumber.CompareTo(b.RowNumber));

        if (result.Rows.Count == 0 && !result.HasIssues)
            result.AddError(0, string.Empty, "No company item rows were found in the file.");

        return result;
    }

    private static PreparedCompanyItemGroup PlanGroup(
        List<ParsedRow> items, string? principal,
        IReadOnlyDictionary<string, CompanyItemListDto> existingItems,
        IReadOnlyDictionary<int, List<ExistingPriceHistoryRow>> histories)
    {
        var rows = items.Select(i => i.Row).ToList();
        var group = new PreparedCompanyItemGroup(rows) { Selected = false };
        var code = rows[0].CompanyItemCode.Trim();
        group.ItemCode = code;

        void Finish()
        {
            foreach (var r in rows) r.IsSuccess = r.Issues.Count == 0;
        }

        // Step 3: match the existing item
        CompanyItemListDto? item = code.Length > 0 && existingItems.TryGetValue(code, out var found) ? found : null;

        group.IsNewItem = item is null;
        group.ExistingCompanyItemId = item?.CompanyItemId;

        var itemPrincipal = item?.Principal;
        var isKcpi = string.Equals((item is null ? items[0].FilePrincipal : itemPrincipal)?.Trim(), Kcpi,
            StringComparison.OrdinalIgnoreCase);

        // Row-level checks and price interpretation
        foreach (var p in items)
        {
            var r = p.Row;

            // Regional Price only means something for KCPI; otherwise it is ignored entirely.
            var price = ReadPrice(p.Raw.Price, "Stock Price", r);
            var regional = isKcpi ? ReadPrice(p.Raw.Regional, "Regional Price", r) : null;
            var national = ReadPrice(p.Raw.National, "National Price", r);

            if (item is not null)
            {
                r.IsExistingItem = true;
                r.ExistingCompanyItemId = item.CompanyItemId;
                r.ExistingStockPrice = item.StockPrice;
                r.ExistingStockPriceRegional = item.StockPriceRegional;
                r.ExistingStockPriceNational = item.StockPriceNational;
                r.ExistingStockUomName = item.StockUomName;
                r.ExistingIsActive = item.IsActive;
                r.Principal = item.Principal;

                if (string.IsNullOrWhiteSpace(r.CompanyItemName)) r.CompanyItemName = item.ItemName ?? string.Empty;
                if (string.IsNullOrWhiteSpace(r.PPG)) r.PPG = item.PPG;

                // An import never silently changes an item's principal.
                if (!string.IsNullOrWhiteSpace(p.FilePrincipal) &&
                    !string.Equals(p.FilePrincipal.Trim(), item.Principal?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    r.Issues.Add(
                        $"CompanyItem Code '{code}' already belongs to principal '{item.Principal}', but the " +
                        $"imported principal is '{p.FilePrincipal}'. These principals must match.");
                }
            }
            else
            {
                r.Principal = p.FilePrincipal;
            }

            if (isKcpi)
            {
                r.StockPrice = price;
                r.StockPriceRegional = regional;
                r.StockPriceNational = national;

                if (price.HasValue)
                    r.Issues.Add("KCPI is priced by Regional Price and National Price. Leave Stock Price empty.");
            }
            else
            {
                r.StockPrice = price ?? national;
                r.StockPriceRegional = null;
                r.StockPriceNational = null;

                if (price.HasValue && national.HasValue)
                    r.Issues.Add("Provide either Stock Price or National Price, not both, for a non-KCPI principal.");
            }

            var hasAnyPrice = r.StockPrice.HasValue || r.StockPriceRegional.HasValue || r.StockPriceNational.HasValue;
            var uomCanBeFilled = item is not null
                && string.IsNullOrWhiteSpace(item.StockUomName)
                && !string.IsNullOrWhiteSpace(r.StockUomName);

            if (!hasAnyPrice && !uomCanBeFilled && r.Issues.Count == 0)
                r.Issues.Add("A price is required on every row.");

            if (isKcpi && item is null && hasAnyPrice && (!r.StockPriceRegional.HasValue || !r.StockPriceNational.HasValue))
                r.Issues.Add("A new KCPI item needs both Regional Price and National Price.");

            // A new item can only be created from complete details.
            if (item is null && code.Length > 0)
            {
                var missing = new List<string>();
                if (string.IsNullOrWhiteSpace(r.CompanyItemName)) missing.Add("an item name");
                if (string.IsNullOrWhiteSpace(r.StockUomName)) missing.Add("a Stock UOM");
                if (string.IsNullOrWhiteSpace(r.Principal)) missing.Add("a principal");

                if (missing.Count > 0)
                    r.Issues.Add($"CompanyItem Code '{code}' was not found, and it can't be created because the row has no {string.Join(", ", missing)}.");
            }
        }

        // An item is imported all-or-nothing: one bad row holds the whole item back.
        if (rows.Any(r => r.Issues.Count > 0))
        {
            var failing = rows.Where(r => r.Issues.Count > 0).Select(r => r.RowNumber).ToList();
            foreach (var r in rows.Where(r => r.Issues.Count == 0))
            {
                r.Issues.Add(
                    $"On hold: {FormatRowsText(failing)} for this item {(failing.Count == 1 ? "has an error" : "have errors")}. " +
                    "An item is only imported when all of its rows are valid.");
            }
            Finish();
            return group;
        }

        // New item: one consistent set of details
        static string Norm(string? v) => (v ?? string.Empty).Trim().ToLowerInvariant();
        var today = DateTime.Today;

        if (group.IsNewItem)
        {
            var first = rows[0];
            var rowsText = FormatRowsText(rows.Select(r => r.RowNumber));

            if (rows.Select(r => Norm(r.StockUomName)).Distinct().Count() > 1 ||
                rows.Select(r => Norm(r.Principal)).Distinct().Count() > 1)
            {
                foreach (var r in rows)
                    r.Issues.Add($"CompanyItem Code '{code}' would be created as a new item, but its rows have different Stock UOMs or principals ({rowsText}). A new item needs one consistent set of details.");
                Finish();
                return group;
            }

            if (rows.Any(r => Norm(r.CompanyItemName) != Norm(first.CompanyItemName) || Norm(r.PPG) != Norm(first.PPG)))
            {
                foreach (var r in rows)
                    AddWarningOnce(r, $"Rows for '{code}' have different names or PPGs ({rowsText}). The new item will be created with the details from row {first.RowNumber}.");
            }

            // Rows are date-ordered, so the first row in the plan carries the item details.
            if (!rows.Any(r => (r.PriceChangeEffectivityDate ?? today).Date <= today))
            {
                foreach (var r in rows)
                    r.Issues.Add("A new item needs at least one price effective today or earlier, so it has a current price. Every date for this item is in the future.");
                Finish();
                return group;
            }

            group.Operations.Add(new CompanyItemPlannedOperation(
                CompanyItemOperationKind.CreateItem,
                $"Create company item '{code}' ({first.CompanyItemName}, {first.Principal}, {first.StockUomName})",
                first.RowNumber));
        }

        // Every price the file wants to record, per price list
        var entries = new List<PriceEntry>();
        foreach (var r in rows)
        {
            var blank = !r.PriceChangeEffectivityDate.HasValue;
            var date = (r.PriceChangeEffectivityDate ?? today).Date;
            if (r.StockPrice is decimal s) entries.Add(new PriceEntry(null, "Stock Price", date, s, r, blank));
            if (r.StockPriceRegional is decimal rg) entries.Add(new PriceEntry(PriceListTypes.Regional, "Regional Price", date, rg, r, blank));
            if (r.StockPriceNational is decimal n) entries.Add(new PriceEntry(PriceListTypes.National, "National Price", date, n, r, blank));
        }

        // Same price list + date more than once in the file.
        foreach (var dup in entries.GroupBy(e => (e.Type, e.Date)).Where(g => g.Count() > 1))
        {
            var first = dup.First();
            var rowText = FormatRowsText(dup.Select(e => e.Row.RowNumber));
            var dupRows = dup.Select(e => e.Row).Distinct().ToList();

            if (dup.Select(e => e.Price).Distinct().Count() > 1)
            {
                foreach (var r in dupRows)
                    r.Issues.Add($"{first.Label} has conflicting prices for {first.Date:yyyy-MM-dd} ({rowText}).");
            }
            else
            {
                group.Operations.Add(new CompanyItemPlannedOperation(CompanyItemOperationKind.SkipDuplicate,
                    $"{first.Label} {first.Price:N2} on {first.Date:yyyy-MM-dd} is repeated in the file ({rowText}); imported once."));
            }
        }

        if (rows.Any(r => r.Issues.Count > 0)) { Finish(); return group; }

        var distinct = entries.GroupBy(e => (e.Type, e.Date)).Select(g => g.First()).ToList();

        // Compare with what is already saved
        IReadOnlyList<ExistingPriceHistoryRow> history = group.IsNewItem
            ? Array.Empty<ExistingPriceHistoryRow>()
            : histories.TryGetValue(item!.CompanyItemId, out var saved) ? saved : Array.Empty<ExistingPriceHistoryRow>();

        decimal? CurrentPrice(string? type) =>
            item is null ? null
            : string.IsNullOrEmpty(type) ? item.StockPrice
            : SameListType(type, PriceListTypes.Regional) ? item.StockPriceRegional
            : item.StockPriceNational;

        var importable = new List<PriceEntry>();

        foreach (var typeGroup in distinct.GroupBy(e => e.Type))
        {
            var label = typeGroup.First().Label;
            var existing = history.Where(h => SameListType(h.PriceListType, typeGroup.Key)).ToList();
            var newForType = new List<PriceEntry>();

            foreach (var e in typeGroup)
            {
                var clash = existing.FirstOrDefault(h => h.EffectivityDate.Date == e.Date);
                var current = CurrentPrice(typeGroup.Key);

                if (clash is not null && clash.NewPrice == e.Price)
                {
                    group.Operations.Add(new CompanyItemPlannedOperation(CompanyItemOperationKind.SkipDuplicate,
                        $"{label} {e.Price:N2} on {e.Date:yyyy-MM-dd} already exists.", e.Row.RowNumber));
                }
                else if (clash is not null)
                {
                    e.Row.Issues.Add($"{label} on {e.Date:yyyy-MM-dd}: the price history already records {clash.NewPrice:N2}, but the file has {e.Price:N2}.");
                }
                else if (e.DateWasBlank && !group.IsNewItem && current == e.Price)
                {
                    // No date and no change: nothing to record.
                    group.Operations.Add(new CompanyItemPlannedOperation(CompanyItemOperationKind.SkipDuplicate,
                        $"{label} {e.Price:N2} is already the current price.", e.Row.RowNumber));
                }
                else
                {
                    newForType.Add(e);
                }
            }

            // Rows that match saved history are fine; only new prices are blocked by a pending change.
            if (newForType.Count > 0 && existing.Any(h => h.AppliedDate == null))
            {
                foreach (var r in newForType.Select(e => e.Row).Distinct())
                    r.Issues.Add($"{label}: this item already has a scheduled price change that has not taken effect yet. Resolve it before importing prices.");
                continue;
            }

            importable.AddRange(newForType);
        }

        if (rows.Any(r => r.Issues.Count > 0)) { Finish(); return group; }

        // Step 4: classify what each importable entry will do
        foreach (var typeGroup in importable.GroupBy(e => e.Type))
        {
            var existing = history.Where(h => SameListType(h.PriceListType, typeGroup.Key)).ToList();
            DateTime? newestApplied = existing
                .Where(h => h.AppliedDate != null)
                .Select(h => (DateTime?)h.EffectivityDate.Date)
                .DefaultIfEmpty(null)
                .Max();

            // The live price changes only for the newest non-future entry.
            var latestEffective = typeGroup.Where(e => e.Date <= today).OrderByDescending(e => e.Date).FirstOrDefault();
            var current = CurrentPrice(typeGroup.Key);

            // Every saved row is already applied here, so this is the full timeline so far.
            var timeline = existing.Select(h => (Date: h.EffectivityDate.Date, Price: h.NewPrice)).ToList();

            foreach (var e in typeGroup.OrderBy(x => x.Date))
            {
                decimal? previous = timeline.Where(t => t.Date < e.Date)
                    .OrderByDescending(t => t.Date)
                    .Select(t => (decimal?)t.Price)
                    .FirstOrDefault();

                // A future row with no price change would show as a pending +0.00 increase.
                if (e.Date > today && previous == e.Price)
                {
                    group.Operations.Add(new CompanyItemPlannedOperation(CompanyItemOperationKind.SkipDuplicate,
                        $"{e.Label} {e.Price:N2} on {e.Date:yyyy-MM-dd} is the same as the price before it; not scheduled.", e.Row.RowNumber));
                    continue;
                }

                group.Entries.Add(new HistoricalPriceRow(e.Type, e.Date, e.Price));
                timeline.Add((e.Date, e.Price));

                if (e.Date > today)
                {
                    group.Operations.Add(new CompanyItemPlannedOperation(CompanyItemOperationKind.SchedulePrice,
                        $"{e.Label} {e.Price:N2} will be scheduled for {e.Date:yyyy-MM-dd}.", e.Row.RowNumber));
                }
                else if (ReferenceEquals(e, latestEffective) && (newestApplied is null || e.Date > newestApplied))
                {
                    var from = current.HasValue ? current.Value.ToString("N2") : "(none)";
                    group.Operations.Add(new CompanyItemPlannedOperation(CompanyItemOperationKind.ApplyCurrentPrice,
                        group.IsNewItem
                            ? $"{e.Label} {e.Price:N2} effective {e.Date:yyyy-MM-dd} (initial price)."
                            : $"{e.Label} changes from {from} to {e.Price:N2} (effective {e.Date:yyyy-MM-dd}).",
                        e.Row.RowNumber));
                }
                else
                {
                    group.Operations.Add(new CompanyItemPlannedOperation(CompanyItemOperationKind.AddPriceHistory,
                        $"{e.Label} {e.Price:N2} effective {e.Date:yyyy-MM-dd} will be added to the price history.", e.Row.RowNumber));
                }
            }
        }

        // Stock UOM: only a blank one is filled in.
        if (item is not null)
        {
            var fileUom = rows.Select(r => r.StockUomName?.Trim() ?? string.Empty).FirstOrDefault(u => u.Length > 0) ?? string.Empty;
            var existingUom = item.StockUomName?.Trim() ?? string.Empty;

            if (existingUom.Length == 0 && fileUom.Length > 0)
            {
                group.BackfillStockUomName = fileUom;
                foreach (var r in rows) r.BackfillStockUom = true;
                group.Operations.Add(new CompanyItemPlannedOperation(CompanyItemOperationKind.BackfillStockUom,
                    $"Set the missing Stock UOM to '{fileUom}'."));
            }
            else if (existingUom.Length > 0 && fileUom.Length > 0 &&
                     !string.Equals(existingUom, fileUom, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var r in rows)
                    AddWarningOnce(r, $"The file's Stock UOM '{fileUom}' differs from the item's '{existingUom}' and will not be changed.");
            }
        }

        // No work = already imported: not an error, the results modal lists it separately.
        Finish();
        return group;
    }

    // STEP 6 — commit the selected groups.
    public async Task<CompanyItemCommitSummary> CommitPreparedGroupsAsync(
        IEnumerable<PreparedCompanyItemGroup> groups, int userId, CancellationToken ct = default)
    {
        var summary = new CompanyItemCommitSummary();
        if (userId <= 0 || groups is null) return summary;

        var today = DateTime.Today;

        foreach (var group in groups.Where(g => g.Selected && !g.IsSaved))
        {
            var code = group.ItemCode;

            if (group.HasIssues || group.Rows.Any(r => !r.IsSuccess))
            {
                summary.Outcomes.Add(new(code, CompanyItemCommitStatus.Skipped, "Skipped: the item has validation errors."));
                continue;
            }

            if (!group.HasWork)
            {
                summary.PricesSkipped += group.Operations.Count(o => o.Kind == CompanyItemOperationKind.SkipDuplicate);
                summary.Outcomes.Add(new(code, CompanyItemCommitStatus.Skipped, "Skipped: nothing new to import."));
                continue;
            }

            try
            {
                var entries = group.Entries.Distinct().OrderBy(e => e.EffectivityDate).ToList();
                int? itemId = group.ExistingCompanyItemId;
                string? error = null;

                if (group.IsNewItem)
                {
                    var first = group.Rows.OrderBy(r => r.PriceChangeEffectivityDate ?? DateTime.MinValue).ThenBy(r => r.RowNumber).First();

                    var created = await _companyItemService.CreateItemWithHistoricalPricesAsync(new CompanyItemCreateDto
                    {
                        ItemCode = first.CompanyItemCode,
                        ItemName = first.CompanyItemName,
                        PPG = first.PPG,
                        Category = first.Category,
                        Principal = first.Principal,
                        StockUomName = first.StockUomName?.Trim() ?? string.Empty,
                        IsActive = true,
                        CreatedBy = userId
                    }, entries, userId, ct);

                    itemId = created.CompanyItemId;
                    if (!created.Result.Success) error = created.Result.Error;
                }
                else if (entries.Count > 0)
                {
                    var applied = await _companyItemService.ApplyHistoricalPricesAsync(itemId!.Value, entries, userId, ct);
                    if (!applied.Success) error = applied.Error;
                }

                if (error is not null || itemId is null)
                {
                    FailGroup(group, $"Save failed: {error ?? "the item was not saved."}");
                    summary.Failed++;
                    summary.Outcomes.Add(new(code, CompanyItemCommitStatus.Failed, error ?? "The item was not saved."));
                    continue;
                }

                if (group.BackfillStockUomName is not null)
                {
                    // Null fields on the DTO keep the current values; only the Stock UOM is set.
                    var filled = await _companyItemService.UpdateCompanyItemAsync(new CompanyItemUpdateDto
                    {
                        CompanyItemId = itemId.Value,
                        StockUomName = group.BackfillStockUomName,
                        IsActive = group.Rows[0].ExistingIsActive ?? true,
                        UpdatedBy = userId
                    });

                    if (filled == null)
                    {
                        FailGroup(group, "Prices were saved, but the Stock UOM could not be set.");
                        summary.Failed++;
                        summary.Outcomes.Add(new(code, CompanyItemCommitStatus.Failed, "Prices were saved, but the Stock UOM could not be set."));
                        continue;
                    }
                    summary.StockUomBackfilled++;
                }

                foreach (var r in group.Rows) r.CompanyItemId = itemId;
                group.IsSaved = true;

                summary.PricesScheduled += entries.Count(e => e.EffectivityDate.Date > today);
                summary.PricesApplied += entries.Count(e => e.EffectivityDate.Date <= today);
                summary.PricesSkipped += group.Operations.Count(o => o.Kind == CompanyItemOperationKind.SkipDuplicate);

                if (group.IsNewItem) summary.ItemsCreated++; else summary.ItemsUpdated++;

                summary.Outcomes.Add(new(code,
                    group.IsNewItem ? CompanyItemCommitStatus.Created : CompanyItemCommitStatus.Updated,
                    DescribeOutcome(group, entries, today)));
            }
            catch (Exception ex)
            {
                var msg = ex.GetBaseException().Message;
                FailGroup(group, $"Save failed: {msg}");
                summary.Failed++;
                summary.Outcomes.Add(new(code, CompanyItemCommitStatus.Failed, msg));
            }
        }

        return summary;
    }

    private static void FailGroup(PreparedCompanyItemGroup group, string message)
    {
        foreach (var r in group.Rows)
        {
            r.Issues.Add(message);
            r.IsSuccess = false;
        }
        group.Issues.Add(new CompanyItemImportIssue(group.Rows[0].RowNumber, group.ItemCode, message));
    }

    private static string DescribeOutcome(PreparedCompanyItemGroup group, List<HistoricalPriceRow> entries, DateTime today)
    {
        var parts = new List<string>();
        if (group.IsNewItem) parts.Add("item created");
        var applied = entries.Count(e => e.EffectivityDate.Date <= today);
        var scheduled = entries.Count - applied;
        if (applied > 0) parts.Add($"{applied} price{(applied == 1 ? "" : "s")} applied");
        if (scheduled > 0) parts.Add($"{scheduled} scheduled");
        if (group.BackfillStockUomName is not null) parts.Add("Stock UOM filled in");
        return parts.Count == 0 ? "No changes." : string.Join(", ", parts) + ".";
    }

    // Helpers

    // US month-first.
    private static readonly string[] EffectivityDateFormats =
    {
        "MM/dd/yyyy HH:mm:ss", "M/d/yyyy H:mm:ss", "M/d/yyyy h:mm:ss tt", "M/d/yyyy h:mm tt", "M/d/yyyy H:mm",
        "MM/dd/yyyy", "M/d/yyyy", "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy/MM/dd",
        "MMM d, yyyy", "MMMM d, yyyy", "d-MMM-yyyy", "dd-MMM-yy"
    };

    private static bool TryReadEffectivityDate(IXLCell cell, string? optionsJson, out DateTime date)
    {
        date = default;

        // The admin set a text format or pattern on the template column: use exactly that.
        if (!string.IsNullOrWhiteSpace(optionsJson) && cell.DataType is not (XLDataType.DateTime or XLDataType.Number))
        {
            if (!DateOptions.Parse(optionsJson).TryRead(GetString(cell), out var parsed, out _, out _)) return false;
            date = parsed.Date;
            return true;
        }

        try
        {
            if (cell.DataType == XLDataType.DateTime)
            {
                date = cell.GetDateTime().Date;
                return true;
            }

            if (cell.DataType == XLDataType.Number)
            {
                var serial = cell.GetDouble();
                if (serial > 20000 && serial < 80000)
                {
                    date = DateTime.FromOADate(serial).Date;
                    return true;
                }
                return false;
            }
        }
        catch
        {
            // fall through to text parsing
        }

        var text = cell.HasFormula ? cell.CachedValue.ToString()?.Trim() : cell.GetString().Trim();
        if (string.IsNullOrWhiteSpace(text)) return false;

        if (DateTime.TryParseExact(text, EffectivityDateFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces, out var exact))
        {
            date = exact.Date;
            return true;
        }

        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var loose))
        {
            date = loose.Date;
            return true;
        }

        return false;
    }

    private static decimal? ReadPrice(string? text, string label, CompanyItemImportRowResult row)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out var value))
        {
            var rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
            if (rounded > 0) return rounded;
        }

        row.Issues.Add($"{label} '{text}' is not a valid number.");
        return null;
    }

    private static bool SameListType(string? a, string? b) =>
        string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    private static void AddWarningOnce(CompanyItemImportRowResult row, string message)
    {
        if (!row.Warnings.Contains(message)) row.Warnings.Add(message);
    }

    private static string FormatRowsText(IEnumerable<int> rowNumbers)
    {
        var rows = rowNumbers.Distinct().OrderBy(r => r).ToList();
        if (rows.Count == 1) return $"row {rows[0]}";
        if (rows.Count <= 5) return $"rows {string.Join(", ", rows.Take(rows.Count - 1))} & {rows[^1]}";
        return $"rows {string.Join(", ", rows.Take(5))} and {rows.Count - 5} more";
    }

    private static string GetString(IXLCell cell) =>
        cell.HasFormula ? cell.CachedValue.ToString()?.Trim() ?? string.Empty : cell.GetString().Trim();

    // Reads a text field and applies the column's "how to read it" rule from the template.
    private static string ReadValue(LogicalRow row, string field)
    {
        var cell = row.Cell(field);
        if (cell is null) return string.Empty;

        var raw = GetString(cell);
        if (raw.Length == 0) return raw;

        var rule = row.Rule(field);
        if (rule is null || rule.RuleType == ColumnRuleTypes.Direct) return raw;

        if (ImportRules.TryApply(raw, rule.RuleType, rule.OptionsJson, out var applied, out _))
            return applied;

        return rule.RuleType == ColumnRuleTypes.ValueMap ? string.Empty : raw;
    }

    // Downloadable Excel report: original columns + an "Error" column, failed rows only.
    public byte[] GenerateErrorReportExcel(CompanyItemImportResult result)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Errors");

        var headers = result.OriginalHeaders.Count > 0
            ? result.OriginalHeaders
            : new List<string>
            {
                "CompanyItem Code", "CompanyItem Name", "Principal", "PPG",
                "Price", "Regional Price", "National Price", "Effectivity Date"
            };

        for (int i = 0; i < headers.Count; i++)
            sheet.Cell(1, i + 1).Value = headers[i];

        var errorColumn = headers.Count + 1;
        sheet.Cell(1, errorColumn).Value = "Error";
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("#FDECEA");

        int excelRow = 2;
        foreach (var row in result.Rows.Where(r => !r.IsSuccess).OrderBy(r => r.RowNumber))
        {
            for (int i = 0; i < headers.Count; i++)
            {
                row.RawValues.TryGetValue(headers[i], out var value);
                sheet.Cell(excelRow, i + 1).Value = value ?? string.Empty;
            }

            var errorCell = sheet.Cell(excelRow, errorColumn);
            errorCell.Value = string.Join("; ", row.Issues);
            errorCell.Style.Font.FontColor = XLColor.FromHtml("#A32D2D");
            errorCell.Style.Font.Bold = true;
            excelRow++;
        }

        sheet.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return ms.ToArray();
    }
}