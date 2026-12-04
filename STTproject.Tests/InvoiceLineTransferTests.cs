using STTproject.Features.Pricing;
using STTproject.Features.User.MapItem.Services;
using Xunit;

namespace STTproject.Tests.MapItem;

// Moving invoice lines off a unit or item keeps the stock quantity and re-prices on the invoice date.
public class InvoiceLineTransferTests
{
    private const decimal PerPiece = 0.0833333333m;   // 1 PC of a 12-piece case, as saved

    // ── Quantity ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(2, 12, 1, 24)]          // 2 BOX(12) → 24 PC(1)
    [InlineData(24, 1, 12, 2)]          // 24 PC → 2 BOX(12)
    [InlineData(3, 1, 1, 3)]            // same conversion
    [InlineData(-2, 12, 1, -24)]        // sign is kept
    public void Quantity_keeps_the_stock_quantity(int qty, double from, double to, int expected) =>
        Assert.Equal(expected, InvoiceLineTransferService.ConvertQuantity(qty, (decimal)from, (decimal)to));

    [Fact]
    public void A_per_piece_conversion_rounds_to_a_whole_case() =>
        Assert.Equal(1, InvoiceLineTransferService.ConvertQuantity(12, PerPiece, 1m));

    [Theory]
    [InlineData(5, 1, 12)]              // 5 PC isn't a whole BOX(12)
    [InlineData(1, 1, 2)]               // would round to zero
    public void A_quantity_that_isnt_whole_in_the_target_is_refused(int qty, double from, double to) =>
        Assert.Null(InvoiceLineTransferService.ConvertQuantity(qty, (decimal)from, (decimal)to));

    [Fact]
    public void A_drifted_conversion_counts_as_the_one_it_was_meant_to_be()
    {
        Assert.Equal(1000, InvoiceLineTransferService.ConvertQuantity(1000, 2.000004m, 2m));
        Assert.Equal("qty unchanged", InvoiceLineTransferService.QuantityRule(2.000004m, 2m));
    }

    [Theory]
    [InlineData(2.000004, "PK (×2)")]
    [InlineData(0.0833333333, "PK (1/12)")]
    [InlineData(1, "PK")]
    [InlineData(2.5, "PK (×2.5)")]
    public void A_unit_label_shows_its_conversion_plainly(double conversion, string expected) =>
        Assert.Equal(expected, new TransferUomInfo(1, 1, "PK", (decimal)conversion, true).Label);

    [Fact]
    public void A_missing_conversion_only_moves_when_both_are_missing()
    {
        Assert.Equal(4, InvoiceLineTransferService.ConvertQuantity(4, null, null));
        Assert.Null(InvoiceLineTransferService.ConvertQuantity(4, null, 1m));
        Assert.Null(InvoiceLineTransferService.ConvertQuantity(4, 12m, null));
    }

    // ── Line plan ────────────────────────────────────────────────────────

    private static UomPriceInfo Target(decimal conversion, decimal? stockPrice = 120m, string? issue = null, bool free = false) =>
        new(9, 5, "ITEM1", "PC", conversion, stockPrice, 77, issue, IsFree: free);

    [Fact]
    public void A_moved_line_is_re_priced_from_the_target_unit()
    {
        var p = InvoiceLineTransferService.PlanLine(2, 1m, Target(PerPiece), isCredit: false, isFreeLine: false);   // 2 CASE → PC

        Assert.False(p.IsBlocked);
        Assert.Equal(24, p.Quantity);
        Assert.Equal(240.00m, p.Amount);                  // 24 × 0.0833333333 × 120, rounded once
        Assert.Equal(2.0m, Math.Round(p.BaseQuantity, 4));
    }

    [Fact]
    public void A_credit_line_stays_negative() =>
        Assert.Equal(-120m, InvoiceLineTransferService.PlanLine(1, 1m, Target(1m), isCredit: true, isFreeLine: false).Amount);

    [Fact]
    public void A_free_line_stays_at_zero_even_when_the_target_has_no_price()
    {
        var p = InvoiceLineTransferService.PlanLine(3, 1m, Target(1m, stockPrice: null, issue: "The company item has no price yet"),
            isCredit: false, isFreeLine: true);

        Assert.False(p.IsBlocked);
        Assert.Equal(0m, p.Amount);
    }

    [Fact]
    public void A_target_that_cant_be_priced_blocks_the_line()
    {
        var p = InvoiceLineTransferService.PlanLine(3, 1m, Target(1m, stockPrice: null, issue: "The company item has no price yet"),
            isCredit: false, isFreeLine: false);

        Assert.Equal("The company item has no price yet", p.BlockedReason);
    }

    [Fact]
    public void A_fraction_blocks_the_line_with_a_reason()
    {
        var p = InvoiceLineTransferService.PlanLine(5, 1m, Target(12m), isCredit: false, isFreeLine: false);

        Assert.True(p.IsBlocked);
        Assert.StartsWith("Would be 0.4167 PC;", p.BlockedReason);
    }

    // ── Preview text and suggestions ─────────────────────────────────────

    [Theory]
    [InlineData(12, 1, "qty ×12")]
    [InlineData(1, 12, "qty ÷12")]
    [InlineData(1, 1, "qty unchanged")]
    public void The_quantity_rule_reads_plainly(double from, double to, string expected) =>
        Assert.Equal(expected, InvoiceLineTransferService.QuantityRule((decimal)from, (decimal)to));

    private static TransferUomInfo Uom(int id, string name, decimal? conv, bool active = true) => new(id, 1, name, conv, active);

    [Fact]
    public void The_suggested_target_prefers_the_same_conversion_and_name()
    {
        var from = Uom(1, "BOX", 12m);

        Assert.Equal(4, InvoiceLineTransferService.SuggestTarget(from,
            new[] { Uom(2, "PC", 1m), Uom(3, "CASE", 12m), Uom(4, "BOX", 12m) }));   // same conversion and name
        Assert.Equal(3, InvoiceLineTransferService.SuggestTarget(from,
            new[] { Uom(2, "BOX", 24m), Uom(3, "CASE", 12m) }));                    // then same conversion
    }

    [Fact]
    public void The_suggestion_never_picks_an_inactive_unit_or_the_unit_itself()
    {
        var from = Uom(1, "PC", 1m);
        var targets = new[] { Uom(1, "PC", 1m), Uom(2, "PIECE", 1m, active: false) };

        Assert.Null(InvoiceLineTransferService.SuggestTarget(from, targets));
    }

    [Fact]
    public void Without_a_matching_conversion_the_same_unit_name_is_suggested()
    {
        var from = Uom(1, "PC", 1m);
        var targets = new[] { Uom(5, "CS", 24m), Uom(6, "PC", PerPiece) };

        Assert.Equal(6, InvoiceLineTransferService.SuggestTarget(from, targets));
    }

    // ── Plain-language sizes ─────────────────────────────────────────────

    [Theory]
    [InlineData(1, "CS", "1 CS")]
    [InlineData(2.000004, "CS", "2 CS")]
    [InlineData(0.0416666667, "CS", "24 per CS")]
    [InlineData(2, null, "×2")]
    public void A_unit_size_reads_in_the_company_stock_unit(double conversion, string? stock, string expected) =>
        Assert.Equal(expected, new TransferUomInfo(1, 1, "PC", (decimal)conversion, true, StockUomName: stock).SizeText);

    [Fact]
    public void A_unit_detail_adds_todays_price() =>
        Assert.Equal("PC — 2 CS · ₱1,713.34",
            new TransferUomInfo(1, 1, "PC", 2m, true, Price: 1713.34m, StockUomName: "CS").OptionText);

    [Theory]
    [InlineData(2, 1, "1 PC = 2 Piece", false)]
    [InlineData(1, 12, "12 PC = 1 Piece", false)]
    [InlineData(2.000004, 2, "same size", true)]
    public void Two_units_compare_in_words(double from, double to, string expected, bool ok) =>
        Assert.Equal((expected, ok), InvoiceLineTransferService.CompareSizes(
            new TransferUomInfo(1, 1, "PC", (decimal)from, true), new TransferUomInfo(2, 2, "Piece", (decimal)to, true)));

    [Theory]
    [InlineData(16, 1, "16 PK")]
    [InlineData(0.0833333333, 1, "1/12 PK")]
    [InlineData(1.25, 2, "2.5 PK")]
    public void A_quantity_reads_as_stock(double conversion, int qty, string expected) =>
        Assert.Equal(expected, new TransferUomInfo(1, 1, "Case", (decimal)conversion, true, StockUomName: "PK").StockFor(qty));

    [Fact]
    public void Same_named_units_compare_as_old_and_new() =>
        Assert.Equal("1.0909 old Case = 1 new Case", InvoiceLineTransferService.CompareSizes(
            new TransferUomInfo(1, 1, "Case", 16m, true), new TransferUomInfo(2, 2, "Case", 17.4545m, true), oldNew: true).Text);

    [Fact]
    public void The_exact_quantity_shows_the_fraction() =>
        Assert.Equal(0.9167m, InvoiceLineTransferService.ExactQuantity(1, 16m, 17.4545m));

    [Theory]
    [InlineData("PR-GATSBY HRD & FREE3G 33+3X16", "PR-GATSBY MAT & HRD3G 33+3X16", true)]
    [InlineData("NBD EXT WHT REP & PROT 200ML SPF30X24", "PR-GATSBY HRD & FREE3G 33+3X16", false)]
    [InlineData("NBD EXT WHT REP & PROT 200ML SPF30X24", "NBD EXT WHT REP & PROT 100ML SPF30X24", true)]
    public void Only_similar_names_are_suggested(string a, string b, bool similar) =>
        Assert.Equal(similar, InvoiceLineTransferService.NameSimilarity(a, b) >= 0.3);

    // ── The unit card's state (what the move dialog asks) ───────────────

    private static TransferMoveSummary Summary(int toId, int lines, int blocked = 0, int sizeBlocked = 0, int notWhole = 0,
        QuantityMode mode = QuantityMode.KeepStock) =>
        new("Case", "Case", lines, "") { ToItemsUomId = toId, Blocked = blocked, SizeBlocked = sizeBlocked, NotWholeLines = notWhole, Mode = mode };

    private static readonly TransferUomInfo NewCase = new(2, 2, "Case", 17.4545m, true);

    [Fact]
    public void A_unit_with_no_target_asks_to_pick_one() =>
        Assert.Equal(STTproject.Features.User.MapItem.Components.Modals.UnitMoveCard.UnitState.Pick,
            STTproject.Features.User.MapItem.Components.Modals.UnitMoveCard.StateOf(null, null, null));

    [Fact]
    public void Sizes_that_dont_divide_ask_before_calling_it_an_error()
    {
        var s = Summary(2, 12, blocked: 12, sizeBlocked: 12, notWhole: 12);
        Assert.Equal(STTproject.Features.User.MapItem.Components.Modals.UnitMoveCard.UnitState.Need,
            STTproject.Features.User.MapItem.Components.Modals.UnitMoveCard.StateOf(NewCase, null, s));
        Assert.Equal(STTproject.Features.User.MapItem.Components.Modals.UnitMoveCard.UnitState.Blocked,
            STTproject.Features.User.MapItem.Components.Modals.UnitMoveCard.StateOf(NewCase, QuantityMode.KeepStock, s));
    }

    [Fact]
    public void Keeping_the_invoice_quantity_makes_the_unit_ready() =>
        Assert.Equal(STTproject.Features.User.MapItem.Components.Modals.UnitMoveCard.UnitState.Ready,
            STTproject.Features.User.MapItem.Components.Modals.UnitMoveCard.StateOf(NewCase, QuantityMode.KeepEntered,
                Summary(2, 12, notWhole: 12, mode: QuantityMode.KeepEntered)));

    [Fact]
    public void A_preview_for_another_target_is_still_checking() =>
        Assert.Equal(STTproject.Features.User.MapItem.Components.Modals.UnitMoveCard.UnitState.Checking,
            STTproject.Features.User.MapItem.Components.Modals.UnitMoveCard.StateOf(NewCase, null, Summary(99, 12)));

    // ── Keeping the numbers on the invoices (the old conversion was wrong) ──

    [Fact]
    public void Keeping_the_numbers_moves_a_line_that_wouldnt_be_whole()
    {
        // 1 PC (1/12 PK) into a 1 PK unit: blocked when keeping the stock amount, moved as 1 when keeping the numbers.
        Assert.True(InvoiceLineTransferService.PlanLine(1, PerPiece, Target(1m), false, false).IsBlocked);

        var p = InvoiceLineTransferService.PlanLine(1, PerPiece, Target(1m), false, false, QuantityMode.KeepEntered);
        Assert.False(p.IsBlocked);
        Assert.Equal(1, p.Quantity);
        Assert.Equal(120m, p.Amount);          // re-priced from the new unit
    }

    [Fact]
    public void Keeping_the_numbers_still_needs_a_price() =>
        Assert.True(InvoiceLineTransferService.PlanLine(1, PerPiece, Target(1m, stockPrice: null, issue: "no price"), false, false,
            QuantityMode.KeepEntered).IsBlocked);

    [Fact]
    public void Keeping_the_numbers_leaves_the_quantity_rule_unchanged() =>
        Assert.Equal("qty unchanged", InvoiceLineTransferService.QuantityRule(PerPiece, 1m, QuantityMode.KeepEntered));
}
