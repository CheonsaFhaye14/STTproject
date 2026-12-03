using ClosedXML.Excel;
using STTproject.Features.User.SalesInvoice.DTOs;
using STTproject.Features.User.SalesInvoice.Services;
using Xunit;

namespace STTproject.Tests.SalesInvoice;

// The warning report doubles as a fix file: picks are chosen in Excel and read back on re-import.
public class WarningFixFileTests
{
    // ── Pick labels and tokens ───────────────────────────────────────────

    [Fact]
    public void A_customer_label_reads_back_to_its_id()
    {
        var label = WarningFixFile.CustomerLabel(new CustomerCandidateOption(1234, "CONLINK0001", "ALLIAH PHARMACY", "Davao"));

        Assert.StartsWith("CONLINK0001 - ALLIAH PHARMACY", label);
        Assert.Equal(WarningFixFile.PickState.Valid, WarningFixFile.ParseCustomer(label, out var id));
        Assert.Equal(1234, id);
    }

    [Fact]
    public void An_item_label_reads_back_to_its_item_and_uom()
    {
        var label = WarningFixFile.ItemLabel(new ItemCandidateOption(55, "ITEM001", "Paracetamol 500mg", 910, "BOX", 120m));

        Assert.Equal(WarningFixFile.PickState.Valid, WarningFixFile.ParseItem(label, out var item, out var uom));
        Assert.Equal((55, 910), (item, uom));
    }

    [Fact]
    public void A_very_long_label_is_cut_to_255_characters_but_keeps_its_token()
    {
        var label = WarningFixFile.CustomerLabel(new CustomerCandidateOption(7, "C1", new string('X', 400), null));

        Assert.True(label.Length <= 255);
        Assert.Equal(WarningFixFile.PickState.Valid, WarningFixFile.ParseCustomer(label, out var id));
        Assert.Equal(7, id);
    }

    [Theory]
    [InlineData(null, WarningFixFile.PickState.Blank)]
    [InlineData("   ", WarningFixFile.PickState.Blank)]
    [InlineData("ALLIAH PHARMACY", WarningFixFile.PickState.Unreadable)]
    [InlineData("ALLIAH [C:abc]", WarningFixFile.PickState.Unreadable)]
    public void Blank_and_typed_customer_picks_are_told_apart(string? value, WarningFixFile.PickState expected) =>
        Assert.Equal(expected, WarningFixFile.ParseCustomer(value, out _));

    [Theory]
    [InlineData("C1 - ONE [C:1]", "C1 - ONE")]
    [InlineData("ITEM1 - Chips · BOX @ ₱10.00 [I:5/U:9]", "ITEM1 - Chips · BOX @ ₱10.00")]
    [InlineData("typed text", "typed text")]
    public void A_pick_shown_in_a_note_drops_its_id_token(string value, string expected) =>
        Assert.Equal(expected, WarningFixFile.StripToken(value));

    [Fact]
    public void Every_added_header_carries_the_fix_prefix()
    {
        foreach (var h in new[] { WarningFixFile.WarningHeader, WarningFixFile.PickCustomerHeader, WarningFixFile.PickItemHeader,
                                  WarningFixFile.StatusHeader, WarningFixFile.SourceRowHeader })
            Assert.True(WarningFixFile.IsFixHeader(h), h);
    }

    // ── Report workbook ──────────────────────────────────────────────────

    private static ImportSalesInvoiceResult OneSheet(params string[] headers)
    {
        var r = new ImportSalesInvoiceResult();
        var s = r.GetOrAddSheet(1, "Sales");
        s.RawHeaders = headers.ToList();
        return r;
    }

    private static XLWorkbook Report(ImportSalesInvoiceResult result, params WarningReportEntry[] entries) =>
        new(new MemoryStream(new DownloadTemplateService(null!).GenerateWarningReportExcel(result, entries)));

    private static readonly string[] CustomerOptions =
    {
        WarningFixFile.CustomerLabel(new CustomerCandidateOption(1, "C1", "ONE", null)),
        WarningFixFile.CustomerLabel(new CustomerCandidateOption(2, "C2", "TWO", null)),
    };

    [Fact]
    public void Each_row_appears_once_with_original_columns_then_the_fix_columns()
    {
        var r = OneSheet("Invoice", "Customer", "Qty");
        r.Sheets[1].RawRows[5] = new[] { "INV1", "VL_01", "2" };
        r.Sheets[1].RawRows[6] = new[] { "INV1", "VL_01", "3" };

        using var wb = Report(r,
            new WarningReportEntry(5, 1, "Customer match", "choose", "Pending", "C|INV1", CustomerOptions),
            new WarningReportEntry(6, 1, "Customer match", "choose", "Pending", "C|INV1", CustomerOptions));

        var ws = wb.Worksheet("Sales");
        Assert.Equal(new[] { "Invoice", "Customer", "Qty", WarningFixFile.WarningHeader, WarningFixFile.PickCustomerHeader,
                             WarningFixFile.PickItemHeader, WarningFixFile.StatusHeader, WarningFixFile.SourceRowHeader },
            Enumerable.Range(1, 8).Select(c => ws.Cell(1, c).GetString()));
        Assert.Equal("3", ws.Cell(3, 3).GetString());
        Assert.Equal(3, ws.LastRowUsed()!.RowNumber());            // header + 2 rows, nothing duplicated
        Assert.Equal(string.Empty, ws.Cell(2, 5).GetString());     // a pending pick is left blank
    }

    [Fact]
    public void Pick_cells_are_dropdowns_fed_by_a_hidden_last_sheet()
    {
        var r = OneSheet("Invoice");
        r.Sheets[1].RawRows[5] = new[] { "INV1" };
        r.Sheets[1].RawRows[6] = new[] { "INV1" };

        using var wb = Report(r,
            new WarningReportEntry(5, 1, "Customer match", "choose", "Pending", "C|INV1", CustomerOptions),
            new WarningReportEntry(6, 1, "Customer match", "choose", "Pending", "C|INV1", CustomerOptions));

        var picks = wb.Worksheet(WarningFixFile.PicksSheetName);
        Assert.Equal(XLWorksheetVisibility.Hidden, picks.Visibility);
        Assert.Equal(wb.Worksheets.Count, picks.Position);
        Assert.Equal(2, picks.LastRowUsed()!.RowNumber());          // the shared list is written once
        Assert.Equal(CustomerOptions[1], picks.Cell(2, 1).GetString());

        var ws = wb.Worksheet("Sales");
        var pickCol = 3;                                            // Invoice, Fix - Warning, Fix - Pick Customer
        Assert.True(ws.Cell(2, pickCol).HasDataValidation);
        Assert.True(ws.Cell(3, pickCol).HasDataValidation);
        Assert.False(ws.Cell(2, pickCol + 1).HasDataValidation);    // no item decision on this row
    }

    [Fact]
    public void Original_dates_and_numbers_are_written_back_unchanged()
    {
        var r = OneSheet("TransDate", "NETAmt");
        r.Sheets[1].RawRows[5] = new[] { "06/08/2026 12:00:00 am", "1053.66" };
        r.Sheets[1].OriginalCells[5] = new[]
        {
            new OriginalCell(new DateTime(2026, 8, 6), "dd/mm/yyyy", 0),
            new OriginalCell(1053.66, null, 0)
        };

        using var wb = Report(r, new WarningReportEntry(5, 1, "", "", ""));

        var ws = wb.Worksheet("Sales");
        Assert.True(ws.Cell(2, 1).Value.IsDateTime);
        Assert.Equal(new DateTime(2026, 8, 6), ws.Cell(2, 1).GetDateTime());
        Assert.Equal("dd/mm/yyyy", ws.Cell(2, 1).Style.NumberFormat.Format);
        Assert.True(ws.Cell(2, 2).Value.IsNumber);
        Assert.Equal(1053.66, ws.Cell(2, 2).GetDouble());
    }

    [Fact]
    public void A_confirmed_pick_is_prefilled()
    {
        var r = OneSheet("Invoice");
        r.Sheets[1].RawRows[5] = new[] { "INV1" };

        using var wb = Report(r,
            new WarningReportEntry(5, 1, "Customer match", "confirmed", "Confirmed", "C|INV1", CustomerOptions, CustomerOptions[1]));

        Assert.Equal(CustomerOptions[1], wb.Worksheet("Sales").Cell(2, 3).GetString());
    }

    [Fact]
    public void Fix_columns_from_an_earlier_report_are_not_added_twice()
    {
        var r = OneSheet("Invoice", "Qty", WarningFixFile.WarningHeader, WarningFixFile.PickCustomerHeader);
        r.Sheets[1].RawRows[5] = new[] { "INV1", "2", "old", "old pick" };

        using var wb = Report(r, new WarningReportEntry(5, 1, "", "", ""));

        var ws = wb.Worksheet("Sales");
        var headers = Enumerable.Range(1, ws.LastColumnUsed()!.ColumnNumber()).Select(c => ws.Cell(1, c).GetString()).ToList();
        Assert.Equal(1, headers.Count(h => h == WarningFixFile.PickCustomerHeader));
        Assert.Equal(new[] { "Invoice", "Qty", WarningFixFile.WarningHeader }, headers.Take(3));
    }
}
