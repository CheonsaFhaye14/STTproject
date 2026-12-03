using ClosedXML.Excel;
using Microsoft.JSInterop;
using STTproject.Features.User.SalesInvoice.DTOs;
using STTproject.Models;

namespace STTproject.Features.User.SalesInvoice.Services
{
    public class DownloadTemplateService
    {
        private readonly IJSRuntime _jsRuntime;

        public DownloadTemplateService(IJSRuntime jsRuntime)
        {
            _jsRuntime = jsRuntime;
        }

        public async Task GenerateAndDownloadExcelAsync(
            List<(string Code, string Name)>? customers = null,
            List<(string Code, string Name)>? skus = null,
            List<string>? uoms = null,
            List<(string SkuCode, string Uom, decimal Price)>? prices = null,
            string? SubDistributorName = null)
        {
            using (var workbook = new ClosedXML.Excel.XLWorkbook())
            {
                var worksheet = workbook.Worksheets.Add("Template");
                worksheet.Protect("!@#adhid");

                var customerTable = BuildHiddenPickerSheet(workbook, "CustomerList", customers);
                var skuTable = BuildHiddenPickerSheet(workbook, "SkuList", skus);
                var uomListRange = BuildHiddenListSheet(workbook, "UOMList", uoms);
                var priceTable = BuildHiddenPriceSheet(workbook, "PriceList", prices);

                if (uomListRange != null && !workbook.NamedRanges.Any(n => n.Name.Equals("AllUomList", StringComparison.OrdinalIgnoreCase)))
                {
                    workbook.NamedRanges.Add("AllUomList", uomListRange);
                }

                BuildSkuUomNamedRanges(workbook, skus, prices);

                var orderTypes = new[] { "Invoice", "Credit" };
                var orderTypeSheet = workbook.Worksheets.Add("OrderTypeList");
                orderTypeSheet.Visibility = XLWorksheetVisibility.Hidden;
                for (int i = 0; i < orderTypes.Length; i++)
                {
                    orderTypeSheet.Cell(i + 1, 1).Value = orderTypes[i];
                }
                var orderTypeSourceRange = orderTypeSheet.Range(1, 1, orderTypes.Length, 1);

                // ── Headers (9 columns) ──
                // A InvoiceCode | B InvoiceDate | C Customer picker | D OrderType
                // E Item picker | F UOM | G Quantity | H Amount (auto) | I SalesManName
                worksheet.Cell(1, 1).Value = "InvoiceCode";
                worksheet.Cell(1, 2).Value = "InvoiceDate";
                worksheet.Cell(1, 3).Value = "Customer (Code or Name)";
                worksheet.Cell(1, 4).Value = "OrderType";
                worksheet.Cell(1, 5).Value = "Item (SKU or Name)";
                worksheet.Cell(1, 6).Value = "UOM";
                worksheet.Cell(1, 7).Value = "Quantity";
                worksheet.Cell(1, 8).Value = "Amount";
                worksheet.Cell(1, 9).Value = "SalesManName";
                worksheet.Row(1).Style.Protection.Locked = true;

                worksheet.Columns(1, 9).Style.Protection.Locked = false;
                worksheet.Columns(10, 30).Style.Protection.Locked = false;
                worksheet.Range("A1:I1").Style.Protection.Locked = true;
                worksheet.SheetView.FreezeRows(1);
                worksheet.Column(1).Style.NumberFormat.Format = "@"; // InvoiceCode — avoid Excel stripping leading zeros

                const int maxRow = 1048576;
                const int formulaFillRows = 2000;

                // ── InvoiceDate validation (B) ──
                var dateRange = worksheet.Range($"B2:B{maxRow}");
                dateRange.Style.DateFormat.Format = "dd/MM/yyyy";
                var dateValidation = dateRange.CreateDataValidation();
                dateValidation.Date.Between(new DateTime(2000, 1, 1), new DateTime(2100, 12, 31));
                dateValidation.IgnoreBlanks = true;
                dateValidation.ShowInputMessage = true;
                dateValidation.InputTitle = "Invoice Date";
                dateValidation.InputMessage = "Enter date in format: dd/MM/yyyy (e.g., 15/05/2026)";
                dateValidation.ShowErrorMessage = true;
                dateValidation.ErrorTitle = "Invalid Date";
                dateValidation.ErrorMessage = "Please enter a valid date.";

                // ── Customer picker dropdown (C) — "Code - Name" list ──
                if (customerTable != null)
                {
                    var customerValidation = worksheet.Range($"C2:C{maxRow}").CreateDataValidation();
                    customerValidation.List(customerTable.Value.PickerColumn);
                    customerValidation.InCellDropdown = true;
                    customerValidation.IgnoreBlanks = true;
                    customerValidation.ShowInputMessage = true;
                    customerValidation.InputTitle = "Customer";
                    customerValidation.InputMessage = "Search/select by code or name.";
                    customerValidation.ShowErrorMessage = true;
                    customerValidation.ErrorStyle = XLErrorStyle.Stop;
                    customerValidation.ErrorTitle = "Invalid Customer";
                    customerValidation.ErrorMessage = "Please select a valid customer from the dropdown.";
                }

                // ── OrderType dropdown (D) ──
                var orderTypeRange = worksheet.Range($"D2:D{maxRow}").CreateDataValidation();
                orderTypeRange.List(orderTypeSourceRange);
                orderTypeRange.InCellDropdown = true;
                orderTypeRange.IgnoreBlanks = true;
                orderTypeRange.InputMessage = "Select from dropdown.";
                orderTypeRange.ShowInputMessage = true;
                orderTypeRange.InputTitle = "Order Type";
                orderTypeRange.ShowErrorMessage = true;
                orderTypeRange.ErrorStyle = XLErrorStyle.Stop;
                orderTypeRange.ErrorTitle = "Invalid Order Type";
                orderTypeRange.ErrorMessage = "Please select either Invoice or Credit";

                // ── Item picker dropdown (E) — "SkuCode - ItemName" list ──
                if (skuTable != null)
                {
                    var skuValidation = worksheet.Range($"E2:E{maxRow}").CreateDataValidation();
                    skuValidation.List(skuTable.Value.PickerColumn);
                    skuValidation.InCellDropdown = true;
                    skuValidation.IgnoreBlanks = true;
                    skuValidation.ShowInputMessage = true;
                    skuValidation.InputTitle = "Item";
                    skuValidation.InputMessage = "Search/select by SKU code or item name.";
                    skuValidation.ShowErrorMessage = true;
                    skuValidation.ErrorStyle = XLErrorStyle.Stop;
                    skuValidation.ErrorTitle = "Invalid Item";
                    skuValidation.ErrorMessage = "Please select a valid item from the dropdown.";
                }

                // ── UOM dropdown (F) — cascades off the item picker in column E ──
                // MATCH against SkuList!C:C (the picker-label column), NOT A:A — E holds the
                // combined "Code - Name" string, which only exists in column C of SkuList.
                // Row position still lines up with the SKU_<n> named ranges since C and A
                // share the same row numbering.
                if (uomListRange != null && skuTable != null)
                {
                    var uomValidation = worksheet.Range($"F2:F{maxRow}").CreateDataValidation();
                    var uomFormula = "=INDIRECT(\"SKU_\"&MATCH(E2,SkuList!C:C,0))";
                    uomValidation.List(uomFormula, true);
                    uomValidation.InCellDropdown = true;
                    uomValidation.IgnoreBlanks = true;
                    uomValidation.ShowInputMessage = true;
                    uomValidation.InputTitle = "Unit of Measure (UOM)";
                    uomValidation.InputMessage = "Select the item first — the UOM list narrows to it.";
                    uomValidation.ShowErrorMessage = true;
                    uomValidation.ErrorStyle = XLErrorStyle.Stop;
                    uomValidation.ErrorTitle = "Invalid UOM";
                    uomValidation.ErrorMessage = "Please select a valid UOM from the dropdown.";
                }
                else if (uomListRange != null)
                {
                    var uomValidation = worksheet.Range($"F2:F{maxRow}").CreateDataValidation();
                    uomValidation.List(uomListRange);
                    uomValidation.InCellDropdown = true;
                    uomValidation.IgnoreBlanks = true;
                    uomValidation.ShowInputMessage = true;
                    uomValidation.InputTitle = "Unit of Measure (UOM)";
                    uomValidation.InputMessage = "Select from dropdown.";
                    uomValidation.ShowErrorMessage = true;
                    uomValidation.ErrorStyle = XLErrorStyle.Stop;
                    uomValidation.ErrorTitle = "Invalid UOM";
                    uomValidation.ErrorMessage = "Please select a valid UOM from the dropdown.";
                }

                // ── Quantity validation (G) ──
                var qtyValidation = worksheet.Range($"G2:G{maxRow}").CreateDataValidation();
                qtyValidation.WholeNumber.GreaterThan(0);
                qtyValidation.IgnoreBlanks = true;
                qtyValidation.ShowInputMessage = true;
                qtyValidation.InputTitle = "Quantity";
                qtyValidation.InputMessage = "Must be a whole number greater than 0.";
                qtyValidation.ShowErrorMessage = true;
                qtyValidation.ErrorTitle = "Invalid Quantity";
                qtyValidation.ErrorMessage = "Quantity must be a whole number greater than 0";

                if (priceTable != null)
                {
                    for (int row = 2; row <= formulaFillRows; row++)
                    {
                        worksheet.Cell(row, 8).FormulaA1 =
                            $"=IFERROR(G{row}*VLOOKUP(INDEX(SkuList!A:A,MATCH(E{row},SkuList!C:C,0))&\"|\"&F{row},PriceList!A:B,2,FALSE),0)";
                    }
                }
                worksheet.Column(8).Style.Protection.Locked = true;

                var headerRow = worksheet.Row(1);
                headerRow.Style.Font.Bold = true;
                headerRow.Style.Fill.BackgroundColor = XLColor.LightGray;

                worksheet.Column(1).Width = 16;  // InvoiceCode
                worksheet.Column(2).Width = 14;  // InvoiceDate
                worksheet.Column(3).Width = CalcColumnWidth(customers?.Select(c => $"{c.Code} - {c.Name}"), "Customer (Code or Name)", 20, 55);
                worksheet.Column(4).Width = 12;  // OrderType
                worksheet.Column(5).Width = CalcColumnWidth(skus?.Select(s => $"{s.Code} - {s.Name}"), "Item (SKU or Name)", 20, 55);
                worksheet.Column(6).Width = CalcColumnWidth(uoms, "UOM", 10, 20);
                worksheet.Column(7).Width = 12; // Quantity
                worksheet.Column(8).Width = 14; // Amount
                worksheet.Column(9).Width = 20; // SalesManName

                using (var stream = new MemoryStream())
                {
                    workbook.SaveAs(stream);
                    stream.Position = 0;
                    var fileName = $"{SubDistributorName}_SalesInvoiceTemplate_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                    await _jsRuntime.InvokeVoidAsync("downloadFile", stream.ToArray(), fileName,
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
                }

            }
        }

        private static double CalcColumnWidth(IEnumerable<string?>? values, string header, double min = 10, double max = 60)
        {
            double longest = header.Length;
            if (values != null)
            {
                foreach (var v in values)
                {
                    if (!string.IsNullOrEmpty(v) && v.Length > longest)
                    {
                        longest = v.Length;
                    }
                }
            }

            return Math.Clamp(longest + 2, min, max);
        }

        private static (IXLRange PickerColumn, IXLRange FullTable)? BuildHiddenPickerSheet(
            XLWorkbook workbook, string sheetName, List<(string Code, string Name)>? rows)
        {
            if (rows == null || rows.Count == 0)
            {
                return null;
            }

            var sheet = workbook.Worksheets.Add(sheetName);
            sheet.Visibility = XLWorksheetVisibility.Hidden;

            for (int i = 0; i < rows.Count; i++)
            {
                sheet.Cell(i + 1, 1).Value = rows[i].Code;
                sheet.Cell(i + 1, 2).Value = rows[i].Name;
                sheet.Cell(i + 1, 3).Value = string.IsNullOrWhiteSpace(rows[i].Name)
                    ? rows[i].Code
                    : $"{rows[i].Code} - {rows[i].Name}";
            }

            var pickerColumn = sheet.Range(1, 3, rows.Count, 3);
            var fullTable = sheet.Range(1, 1, rows.Count, 3);
            return (pickerColumn, fullTable);
        }

        private static IXLRange? BuildHiddenPriceSheet(
            XLWorkbook workbook, string sheetName, List<(string SkuCode, string Uom, decimal Price)>? rows)
        {
            if (rows == null || rows.Count == 0)
            {
                return null;
            }

            var sheet = workbook.Worksheets.Add(sheetName);
            sheet.Visibility = XLWorksheetVisibility.Hidden;

            for (int i = 0; i < rows.Count; i++)
            {
                sheet.Cell(i + 1, 1).Value = $"{rows[i].SkuCode}|{rows[i].Uom}";
                sheet.Cell(i + 1, 2).Value = rows[i].Price;
            }

            return sheet.Range(1, 1, rows.Count, 2);
        }

        private static IXLRange? BuildHiddenListSheet(XLWorkbook workbook, string sheetName, List<string>? codes)
        {
            if (codes == null || codes.Count == 0)
            {
                return null;
            }

            var sheet = workbook.Worksheets.Add(sheetName);
            sheet.Visibility = XLWorksheetVisibility.Hidden;

            for (int i = 0; i < codes.Count; i++)
            {
                sheet.Cell(i + 1, 1).Value = codes[i];
            }

            return sheet.Range(1, 1, codes.Count, 1);
        }

        private static void BuildSkuUomNamedRanges(
            XLWorkbook workbook,
            List<(string Code, string Name)>? skus,
            List<(string SkuCode, string Uom, decimal Price)>? prices)
        {
            if (skus == null || skus.Count == 0 || prices == null || prices.Count == 0)
            {
                return;
            }

            var uomsBySku = prices
                .Where(p => !string.IsNullOrWhiteSpace(p.SkuCode) && !string.IsNullOrWhiteSpace(p.Uom))
                .GroupBy(p => p.SkuCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(x => x.Uom).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    StringComparer.OrdinalIgnoreCase);

            var sheet = workbook.Worksheets.Add("SkuUomData");
            sheet.Visibility = XLWorksheetVisibility.Hidden;

            for (int i = 0; i < skus.Count; i++)
            {
                var skuCode = skus[i].Code;
                if (!uomsBySku.TryGetValue(skuCode, out var skuUoms) || skuUoms.Count == 0)
                {
                    continue;
                }

                int row = i + 1;
                for (int col = 0; col < skuUoms.Count; col++)
                {
                    sheet.Cell(row, col + 1).Value = skuUoms[col];
                }

                var rangeName = $"SKU_{row}";
                if (!workbook.NamedRanges.Any(n => n.Name.Equals(rangeName, StringComparison.OrdinalIgnoreCase)))
                {
                    var namedRange = sheet.Range(row, 1, row, skuUoms.Count);
                    workbook.NamedRanges.Add(rangeName, namedRange);
                }
            }
        }

        // ── Import reports (errors, warnings) ───────────────────────────────────
        // Both reports repeat every original column of the affected row, then add their own columns at the end.
        // A multi-sheet file gets one output sheet per source worksheet, so each keeps its own columns.

        /// <summary>One line per source row; that row's errors are joined.</summary>
        public byte[] GenerateErrorReportExcel(
            ImportSalesInvoiceResult result,
            IEnumerable<ErrorReportEntry>? entries = null)
        {
            var list = (entries ?? result.Issues
                    .Where(i => i.RowNumber > 0)
                    .Select(i => new ErrorReportEntry(i.RowNumber, string.Empty, i.Message, i.SheetIndex)))
                .ToList();

            var lines = list
                .GroupBy(e => (e.SheetIndex, e.RowNumber))
                .Select(g => (Sheet: g.Key.SheetIndex, Row: g.Key.RowNumber, Extra: new XLCellValue[]
                {
                    string.Join("; ", g.Select(e => e.ErrorType).Where(t => t.Length > 0).Distinct()),
                    string.Join("; ", g.Select(e => e.Message).Distinct()),
                    g.Key.RowNumber
                }))
                .ToList();

            return BuildRowReport(result, lines,
                new[] { "Error Type", "Error", "Source Row" },
                "Errors", "#A32D2D", accentCol: 1);
        }

        /// <summary>
        /// The warning report is also a fix file: one line per source row of every affected invoice (so it re-imports as whole
        /// invoices, nothing duplicated), the original columns untouched, then the "Fix - ..." columns. The yellow pick cells are
        /// dropdowns fed from a hidden sheet; re-importing the file applies the picks as confirmed decisions.
        /// </summary>
        public byte[] GenerateWarningReportExcel(
            ImportSalesInvoiceResult result,
            IEnumerable<WarningReportEntry> entries)
        {
            var list = entries.ToList();
            var entryByExtra = new Dictionary<XLCellValue[], WarningReportEntry>(ReferenceEqualityComparer.Instance);
            var lines = new List<(int Sheet, int Row, XLCellValue[] Extra)>(list.Count);
            foreach (var e in list)
            {
                var extra = new XLCellValue[]
                {
                    e.Message,
                    e.CustomerPick ?? string.Empty,
                    e.ItemPick ?? string.Empty,
                    e.Status,
                    e.RowNumber
                };
                entryByExtra[extra] = e;
                lines.Add((e.SheetIndex, e.RowNumber, extra));
            }

            const int pickCustomerOffset = 1, pickItemOffset = 2;
            IXLWorksheet? picks = null;
            var picksNextRow = 1;
            var listRanges = new Dictionary<string, IXLRange>(StringComparer.Ordinal);
            var pickFill = XLColor.FromHtml("#FFF4C2");
            var naFill = XLColor.FromHtml("#EFEFEF");

            IXLRange ListRange(XLWorkbook wb, string key, IReadOnlyList<string> options)
            {
                if (listRanges.TryGetValue(key, out var existing)) return existing;
                picks ??= CreatePicksSheet(wb);
                var first = picksNextRow;
                foreach (var option in options)
                    picks.Cell(picksNextRow++, 1).SetValue(option);   // a value, never a formula
                return listRanges[key] = picks.Range(first, 1, picksNextRow - 1, 1);
            }

            void DecoratePick(IXLWorksheet sheet, IXLCell cell, string? key, IReadOnlyList<string>? options)
            {
                if (key is null || options is not { Count: > 0 })
                {
                    cell.Style.Fill.BackgroundColor = naFill;
                    return;
                }
                cell.Style.Fill.BackgroundColor = pickFill;
                cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                cell.Style.Border.OutsideBorderColor = XLColor.FromHtml("#C9A227");
                var dv = cell.CreateDataValidation();
                dv.List(ListRange(sheet.Workbook, key, options), true);
                dv.IgnoreBlanks = true;
                dv.ShowErrorMessage = true;
                dv.ErrorStyle = XLErrorStyle.Stop;
                dv.ErrorTitle = "Pick from the list";
                dv.ErrorMessage = "Choose one of the options in the dropdown, or leave the cell empty to decide later.";
            }

            return BuildRowReport(result, lines,
                new[]
                {
                    WarningFixFile.WarningHeader, WarningFixFile.PickCustomerHeader, WarningFixFile.PickItemHeader,
                    WarningFixFile.StatusHeader, WarningFixFile.SourceRowHeader
                },
                "Warnings", "#6B5410", accentCol: 0,
                // Re-imported as the original file: a template may pick its sheet by name, so keep the source sheet's name.
                useSourceSheetName: true,
                decorateRow: (sheet, excelRow, firstExtraCol, line) =>
                {
                    if (!entryByExtra.TryGetValue(line.Extra, out var e)) return;
                    DecoratePick(sheet, sheet.Cell(excelRow, firstExtraCol + pickCustomerOffset), e.CustomerListKey, e.CustomerOptions);
                    DecoratePick(sheet, sheet.Cell(excelRow, firstExtraCol + pickItemOffset), e.ItemListKey, e.ItemOptions);
                    if (!e.HasDecision)
                        sheet.Range(excelRow, firstExtraCol, excelRow, firstExtraCol + 4).Style.Font.FontColor = XLColor.FromHtml("#9A9A9A");
                },
                decorateSheet: (sheet, firstExtraCol) =>
                {
                    var header = sheet.Cell(1, firstExtraCol + pickCustomerOffset);
                    header.Style.Fill.BackgroundColor = XLColor.FromHtml("#C9A227");
                    sheet.Cell(1, firstExtraCol + pickItemOffset).Style.Fill.BackgroundColor = XLColor.FromHtml("#C9A227");
                    header.GetComment().AddText(
                        "How to fix these warnings:\n" +
                        "1. In the yellow cells, open the dropdown and choose the right customer or item.\n" +
                        "2. Leave a cell empty to decide later in the app.\n" +
                        "3. Save this file and import it again on the Sales Invoice page.\n" +
                        "Don't change the other columns or delete rows.");
                    sheet.Column(firstExtraCol + pickCustomerOffset).Width = 60;
                    sheet.Column(firstExtraCol + pickItemOffset).Width = 60;
                });
        }

        private static IXLWorksheet CreatePicksSheet(XLWorkbook workbook)
        {
            var sheet = workbook.Worksheets.Add(WarningFixFile.PicksSheetName);
            sheet.Visibility = XLWorksheetVisibility.Hidden;
            return sheet;
        }

        private static byte[] BuildRowReport(
            ImportSalesInvoiceResult result,
            List<(int Sheet, int Row, XLCellValue[] Extra)> lines,
            string[] extraHeaders,
            string singleSheetName,
            string accentHex,
            int accentCol,
            bool useSourceSheetName = false,
            Action<IXLWorksheet, int, int, (int Sheet, int Row, XLCellValue[] Extra)>? decorateRow = null,
            Action<IXLWorksheet, int>? decorateSheet = null)
        {
            using var workbook = new XLWorkbook();

            var bySheet = lines.GroupBy(l => l.Sheet).OrderBy(g => g.Key).ToList();
            if (bySheet.Count <= 1)
            {
                var only = bySheet.FirstOrDefault()?.Key ?? result.Sheets.Keys.DefaultIfEmpty(0).Min();
                var name = useSourceSheetName && result.Sheets.TryGetValue(only, out var onlySheet) && !string.IsNullOrWhiteSpace(onlySheet.Name)
                    ? UniqueSheetName(onlySheet.Name, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { WarningFixFile.PicksSheetName })
                    : singleSheetName;
                WriteRowSheet(workbook.Worksheets.Add(name), result, bySheet.FirstOrDefault()?.Key ?? 0,
                    lines, extraHeaders, accentHex, accentCol, decorateRow, decorateSheet);
            }
            else
            {
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { WarningFixFile.PicksSheetName };
                foreach (var group in bySheet)
                {
                    var name = result.Sheets.TryGetValue(group.Key, out var sourceSheet) ? sourceSheet.Name : $"Sheet {group.Key}";
                    WriteRowSheet(workbook.Worksheets.Add(UniqueSheetName(name, usedNames)), result, group.Key,
                        group, extraHeaders, accentHex, accentCol, decorateRow, decorateSheet);
                }
            }

            // The hidden dropdown sheet (if any) goes last, after every data sheet.
            if (workbook.Worksheets.TryGetWorksheet(WarningFixFile.PicksSheetName, out var picks))
                picks.Position = workbook.Worksheets.Count;
            workbook.Worksheets.First(ws => ws.Visibility == XLWorksheetVisibility.Visible).SetTabActive();

            using var ms = new MemoryStream();
            workbook.SaveAs(ms);
            return ms.ToArray();
        }

        private static void WriteRowSheet(
            IXLWorksheet sheet,
            ImportSalesInvoiceResult result,
            int sheetIndex,
            IEnumerable<(int Sheet, int Row, XLCellValue[] Extra)> lines,
            string[] extraHeaders,
            string accentHex,
            int accentCol,
            Action<IXLWorksheet, int, int, (int Sheet, int Row, XLCellValue[] Extra)>? decorateRow,
            Action<IXLWorksheet, int>? decorateSheet)
        {
            result.Sheets.TryGetValue(sheetIndex, out var source);
            var hasRaw = source is { RawHeaders.Count: > 0 };
            var headers = hasRaw ? source!.RawHeaders : result.OriginalHeaders;

            // A file that is itself a re-imported report already has "Fix - ..." columns. Drop them, so the new ones
            // aren't added twice. They always sit after the original columns, so the original order is kept.
            var keep = Enumerable.Range(0, headers.Count).Where(i => !WarningFixFile.IsFixHeader(headers[i])).ToList();
            var firstExtraCol = keep.Count + 1;

            for (int k = 0; k < keep.Count; k++)
            {
                var h = headers[keep[k]];
                sheet.Cell(1, k + 1).Value = string.IsNullOrWhiteSpace(h) ? $"Column {keep[k] + 1}" : h;
            }
            for (int i = 0; i < extraHeaders.Length; i++)
                sheet.Cell(1, firstExtraCol + i).Value = extraHeaders[i];

            var header = sheet.Row(1);
            header.Style.Font.Bold = true;
            header.Style.Fill.BackgroundColor = XLColor.FromHtml("#000000");
            header.Style.Font.FontColor = XLColor.FromHtml("#ffffff");
            sheet.SheetView.FreezeRows(1);

            int excelRow = 2;
            // OrderBy is stable, so several lines on one row keep their order.
            foreach (var line in lines.OrderBy(l => l.Row))
            {
                if (hasRaw && source!.OriginalCells.TryGetValue(line.Row, out var originals))
                {
                    // The cell exactly as uploaded: same type (a date stays a date) and same number format.
                    for (int k = 0; k < keep.Count; k++)
                    {
                        if (keep[k] >= originals.Length) continue;
                        var o = originals[keep[k]];
                        var target = sheet.Cell(excelRow, k + 1);
                        target.Value = o.Value;
                        if (!string.IsNullOrEmpty(o.NumberFormat)) target.Style.NumberFormat.Format = o.NumberFormat;
                        else target.Style.NumberFormat.NumberFormatId = o.NumberFormatId;
                    }
                }
                else if (hasRaw && source!.RawRows.TryGetValue(line.Row, out var cells))
                {
                    for (int k = 0; k < keep.Count; k++)
                        if (keep[k] < cells.Length)
                            sheet.Cell(excelRow, k + 1).Value = cells[keep[k]];
                }
                else if (result.RawValuesByRow.TryGetValue(new SourceRowKey(sheetIndex, line.Row), out var raw))
                {
                    for (int k = 0; k < keep.Count; k++)
                        sheet.Cell(excelRow, k + 1).Value = raw.TryGetValue(headers[keep[k]], out var v) ? v ?? string.Empty : string.Empty;
                }

                for (int i = 0; i < line.Extra.Length; i++)
                    sheet.Cell(excelRow, firstExtraCol + i).Value = line.Extra[i];

                var accentCell = sheet.Cell(excelRow, firstExtraCol + accentCol);
                accentCell.Style.Font.FontColor = XLColor.FromHtml(accentHex);
                accentCell.Style.Font.Bold = true;

                decorateRow?.Invoke(sheet, excelRow, firstExtraCol, line);
                excelRow++;
            }

            sheet.RangeUsed()?.SetAutoFilter();
            sheet.Columns().AdjustToContents(1, 60);
            decorateSheet?.Invoke(sheet, firstExtraCol);
        }

        // Excel sheet names: at most 31 characters, none of [ ] : * ? / \, and unique ignoring case.
        private static string UniqueSheetName(string wanted, HashSet<string> used)
        {
            var forbidden = new[] { '[', ']', ':', '*', '?', '/', '\\' };
            var clean = new string(wanted.Where(ch => !forbidden.Contains(ch)).ToArray()).Trim();
            if (clean.Length == 0) clean = "Sheet";
            if (clean.Length > 31) clean = clean[..31];

            var name = clean;
            for (var n = 2; !used.Add(name); n++)
            {
                var suffix = $" ({n})";
                name = clean[..Math.Min(clean.Length, 31 - suffix.Length)] + suffix;
            }
            return name;
        }
    }
}