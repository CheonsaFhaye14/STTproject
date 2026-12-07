using STTproject.Features.User.SalesInvoice.DTOs;
using STTproject.Services;

namespace STTproject.Features.User.SalesInvoice.Services;

// Turns the issues found while preparing a file into the few ImportError records worth saving.
public static class ImportRowErrorAggregator
{
    // Code on an issue for a duplicate invoice number.
    public const string InvoiceDuplicateCode = "InvoiceDuplicate";

    // Errors that are judged on a whole invoice.
    private static readonly HashSet<string> WholeInvoiceCodes = new(StringComparer.Ordinal)
    {
        ImportErrorTypes.InvoiceInconsistent,
        ImportErrorTypes.InvoiceHeaderInvalid,
        // Not judged on the whole invoice.
        ImportErrorTypes.SalesmanMissing
    };

    public const int MaxSampleRows = 20;
    public const int MaxVariants = 5;

    private const int MaxValueLength = 300;
    private const int MaxCellLength = 2000;  // one spreadsheet cell; keeps a stray giant cell from bloating the evidence

    private readonly record struct GroupKey(string Code, string Field, string Value, string Context);

    // One affected Excel row: where it is, what was wrong, and the whole row as it was in the file.
    internal sealed record AffectedRow(
        string? SheetName,
        int SheetIndex,
        int RowNumber,
        string? InvoiceNumber,
        string? ProblemField,
        string? ProblemValue,
        Dictionary<string, string>? RowData,
        // True for a row the importer actually reported.
        bool IsReportedRow = true,
        // Structured facts for the details page (customer code/name, item code/name, uploaded unit).
        IReadOnlyDictionary<string, string?>? Details = null);

    private sealed class Group
    {
        public string Code = string.Empty;
        public string? Field;
        public string? Value;
        public string? Context;
        public string Message = string.Empty;
        public int? SuggestionCount;
        public int FirstRow;
        public readonly List<string> Variants = new();
        public readonly HashSet<(int Sheet, int Row)> Rows = new();
        public readonly HashSet<string> Invoices = new(StringComparer.Ordinal);
        public readonly List<object> Samples = new();
        public readonly List<AffectedRow> AffectedRows = new();
        public readonly HashSet<(int Sheet, int Row)> AffectedKeys = new();
        public bool Truncated;
        public bool ContextTruncated;
    }

    public static List<ImportErrorEntry> Aggregate(ImportSalesInvoiceResult result, int subDistributorId)
        => Aggregate(result, result.Issues, subDistributorId);

    // Aggregates exactly the given issues.
    public static List<ImportErrorEntry> Aggregate(
        ImportSalesInvoiceResult result, IEnumerable<ImportSalesInvoiceIssue> issues, int subDistributorId)
    {
        var groups = new List<Group>();                       // first-seen order, which is also the order they are saved in
        var index = new Dictionary<GroupKey, Group>();
        var wholeInvoice = new List<(Group Group, ImportSalesInvoiceIssue Issue)>();

        foreach (var issue in issues)
        {
            if (issue.IsHoldNote || issue.Code == InvoiceDuplicateCode) continue;

            var classified = !string.IsNullOrWhiteSpace(issue.Code);
            var code = classified ? issue.Code! : ImportErrorTypes.UnclassifiedError;
            // Unclassified issues are told apart by their message, since there is no value to go by.
            var value = classified ? issue.Value : issue.Header;

            var key = new GroupKey(code, Normalize(issue.ColumnName), Normalize(value), Normalize(issue.Context));
            if (!index.TryGetValue(key, out var group))
            {
                group = new Group
                {
                    Code = code,
                    Field = issue.ColumnName,
                    Value = Clip(value),
                    Context = Clip(issue.Context),
                    Message = issue.Header,
                    FirstRow = issue.RowNumber
                };
                index[key] = group;
                groups.Add(group);
            }

            group.SuggestionCount ??= issue.SuggestionCount;

            if (!string.IsNullOrWhiteSpace(value) && group.Variants.Count < MaxVariants && !group.Variants.Contains(value))
                group.Variants.Add(Clip(value)!);

            // The same row reported twice is one occurrence.
            if (!group.Rows.Add((issue.SheetIndex, issue.RowNumber))) continue;

            var invoice = Normalize(issue.InvoiceNumber);
            if (invoice.Length > 0) group.Invoices.Add(invoice);

            if (group.Samples.Count < MaxSampleRows)
                group.Samples.Add(new
                {
                    SheetName = result.Sheets.TryGetValue(issue.SheetIndex, out var sheet) ? sheet.Name : null,
                    issue.SheetIndex,
                    issue.RowNumber,
                    InvoiceCode = issue.InvoiceNumber
                });

            // The complete evidence: this row with every original column.
            if (issue.RowNumber > 0)
            {
                // Recorded before the capacity check.
                group.AffectedKeys.Add((issue.SheetIndex, issue.RowNumber));

                if (group.AffectedRows.Count < ImportLogService.MaxAffectedRows)
                {
                    group.AffectedRows.Add(new AffectedRow(
                        result.Sheets.TryGetValue(issue.SheetIndex, out var snapSheet) ? snapSheet.Name : null,
                        issue.SheetIndex,
                        issue.RowNumber,
                        issue.InvoiceNumber,
                        issue.ColumnName,
                        classified ? Clip(issue.Value) : null,
                        SnapshotRow(result, issue.SheetIndex, issue.RowNumber),
                        Details: MergeDetails(RowFacts(result, issue.SheetIndex, issue.RowNumber), issue.Details)));
                }
                else
                    group.Truncated = true;
            }

            if (classified && WholeInvoiceCodes.Contains(code))
                wholeInvoice.Add((group, issue));
        }

        // Context rows are added only after every reported row of every error is stored.
        if (wholeInvoice.Count > 0)
        {
            var rowsByInvoice = IndexRowsByInvoice(result);
            foreach (var (group, issue) in wholeInvoice)
                AddInvoiceContextRows(result, group, issue, rowsByInvoice);
        }

        return groups
            .Select(g => new ImportErrorEntry(
                g.Code,
                g.Message,
                g.Field,
                // A single occurrence keeps its row; an aggregated error has none (the rows are in the data).
                g.Rows.Count == 1 && g.FirstRow > 0 ? g.FirstRow : null,
                new
                {
                    g.Value,
                    Variants = g.Variants.Count > 1 ? g.Variants : null,
                    g.Context,
                    SubDistributorId = subDistributorId,
                    Occurrences = g.Rows.Count,
                    AffectedInvoices = g.Invoices.Count,
                    g.SuggestionCount,
                    SampleRows = g.Samples
                },
                // What identifies this error across batches.
                new ErrorIdentity(g.Value, g.Context),
                g.Rows.Count,
                // This batch's evidence for ImportErrorBatch.DataJson.
                BatchData: new
                {
                    Occurrences = g.Rows.Count,
                    AffectedInvoices = g.Invoices.OrderBy(i => i, StringComparer.Ordinal).ToList(),
                    Truncated = g.Truncated ? true : (bool?)null,
                    // Reported rows are complete, but the invoice's other rows did not all fit.
                    ContextTruncated = g.ContextTruncated ? true : (bool?)null,
                    AffectedRows = g.AffectedRows
                }))
            .ToList();
    }

    // Every row of the file, grouped by normalized invoice number.
    private static Dictionary<string, HashSet<(int Sheet, int Row)>> IndexRowsByInvoice(ImportSalesInvoiceResult result)
    {
        var byInvoice = new Dictionary<string, HashSet<(int Sheet, int Row)>>(StringComparer.Ordinal);

        void Add(string? invoiceCode, int sheetIndex, int rowNumber)
        {
            var invoice = Normalize(invoiceCode);
            if (invoice.Length == 0 || rowNumber <= 0) return;

            if (!byInvoice.TryGetValue(invoice, out var set))
                byInvoice[invoice] = set = new HashSet<(int Sheet, int Row)>();
            set.Add((sheetIndex, rowNumber));
        }

        foreach (var row in result.Rows) Add(row.InvoiceCode, row.SheetIndex, row.RowNumber);
        foreach (var errored in result.ErroredRows) Add(errored.InvoiceCode, errored.SheetIndex, errored.RowNumber);
        foreach (var (key, values) in result.RawValuesByRow)
        {
            if (key.IsFileLevel) continue;
            values.TryGetValue("InvoiceCode", out var rawCode);
            Add(rawCode, key.SheetIndex, key.RowNumber);
        }

        return byInvoice;
    }

    // Adds every other row of the reported invoice to the group's evidence as a context row.
    private static void AddInvoiceContextRows(
        ImportSalesInvoiceResult result,
        Group group,
        ImportSalesInvoiceIssue issue,
        Dictionary<string, HashSet<(int Sheet, int Row)>> rowsByInvoice)
    {
        if (!rowsByInvoice.TryGetValue(Normalize(issue.InvoiceNumber), out var rows)) return;

        var contextField = group.Code == ImportErrorTypes.SalesmanMissing && !string.IsNullOrWhiteSpace(group.Field) ? group.Field : null;

        foreach (var (sheetIndex, rowNumber) in rows.OrderBy(r => r.Sheet).ThenBy(r => r.Row))
        {
            if (group.AffectedKeys.Contains((sheetIndex, rowNumber))) continue;   // a reported row, or already listed

            if (group.AffectedRows.Count >= ImportLogService.MaxAffectedRows)
            {
                group.ContextTruncated = true;
                return;
            }

            group.AffectedKeys.Add((sheetIndex, rowNumber));
            group.AffectedRows.Add(new AffectedRow(
                result.Sheets.TryGetValue(sheetIndex, out var sheet) ? sheet.Name : null,
                sheetIndex,
                rowNumber,
                issue.InvoiceNumber,
                // The row's real value of the problem field.
                contextField,
                contextField is null ? null : ContextFieldValue(result, sheetIndex, rowNumber, contextField),
                SnapshotRow(result, sheetIndex, rowNumber),
                IsReportedRow: false,
                Details: RowFacts(result, sheetIndex, rowNumber)));
        }
    }

    private static readonly string[] QuantityFields = { "Quantity", "CaseQuantity", "DozenQuantity", "PieceQuantity", "InBoxQuantity" };

    // A few of the row's own values, by the importer's template field.
    private static Dictionary<string, string?>? RowFacts(ImportSalesInvoiceResult result, int sheetIndex, int rowNumber)
    {
        if (!result.RawValuesByRow.TryGetValue(new(sheetIndex, rowNumber), out var values)) return null;

        string? Get(string field)
        {
            foreach (var (name, value) in values)
                if (string.Equals(name, field, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value))
                    return Clip(value.Trim());
            return null;
        }

        return new Dictionary<string, string?>
        {
            ["RowCustomer"] = Get("CustomerName") ?? Get("CustomerCode"),
            ["RowInvoiceDate"] = Get("InvoiceDate"),
            ["RowItemCode"] = Get("SkuCode"),
            ["RowItem"] = Get("ItemName"),
            ["RowQty"] = QuantityFields.Select(Get).FirstOrDefault(q => q != null),
            ["RowAmount"] = Get("NetAmount"),
            ["RowSalesman"] = Get("SalesManName") ?? string.Empty
        };
    }

    // The error's own details win over the row facts (their keys differ anyway).
    private static IReadOnlyDictionary<string, string?>? MergeDetails(
        Dictionary<string, string?>? facts, IReadOnlyDictionary<string, string?>? own)
    {
        if (own is null) return facts;
        var merged = facts is null ? new Dictionary<string, string?>() : new Dictionary<string, string?>(facts);
        foreach (var (k, v) in own) merged[k] = v;
        return merged;
    }

    // The importer's own value for one template field of one row.
    private static string? ContextFieldValue(ImportSalesInvoiceResult result, int sheetIndex, int rowNumber, string field)
    {
        if (!result.RawValuesByRow.TryGetValue(new(sheetIndex, rowNumber), out var values)) return null;
        foreach (var (name, value) in values)
            if (string.Equals(name, field, StringComparison.OrdinalIgnoreCase))
                return Clip((value ?? string.Empty).Trim()) ?? string.Empty;
        return null;
    }

    // Trim, collapse inner whitespace, upper-case: how values are compared.
    internal static string Normalize(string? text) => ImportErrorFingerprint.Normalize(text);

    // The row exactly as it was in the file: header text to cell text, in column order.
    private static Dictionary<string, string>? SnapshotRow(ImportSalesInvoiceResult result, int sheetIndex, int rowNumber)
    {
        if (!result.Sheets.TryGetValue(sheetIndex, out var sheet)) return null;
        if (!sheet.RawRows.TryGetValue(rowNumber, out var cells) || cells is null) return null;

        var headers = sheet.RawHeaders;
        var data = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var i = 0; i < cells.Length; i++)
        {
            var value = cells[i] ?? string.Empty;
            var header = i < headers.Count ? (headers[i] ?? string.Empty).Trim() : string.Empty;
            if (header.Length == 0 && value.Length == 0) continue;

            var name = header.Length > 0 ? header : $"Column {ColumnLetter(i + 1)}";
            var unique = name;
            for (var n = 2; data.ContainsKey(unique); n++) unique = $"{name} ({n})";

            data[unique] = value.Length <= MaxCellLength ? value : value[..(MaxCellLength - 3)] + "...";
        }

        return data;
    }

    private static string ColumnLetter(int column)
    {
        var letters = string.Empty;
        for (; column > 0; column = (column - 1) / 26)
            letters = (char)('A' + (column - 1) % 26) + letters;
        return letters;
    }

    private static string? Clip(string? text) =>
        text is null ? null : text.Length <= MaxValueLength ? text : text[..(MaxValueLength - 3)] + "...";
}