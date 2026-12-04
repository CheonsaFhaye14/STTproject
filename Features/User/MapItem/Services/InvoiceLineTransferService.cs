using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using STTproject.Data;
using STTproject.Features.Pricing;

namespace STTproject.Features.User.MapItem.Services;

/// <summary>A unit of a subd item, with how many saved invoice lines use it.</summary>
public sealed record TransferUomInfo(int ItemsUomId, int SubdItemId, string UomName, decimal? Conversion, bool IsActive,
    int Lines = 0, int Invoices = 0, decimal? Price = null, string? StockUomName = null)
{
    /// <summary>
    /// The unit's size in the company stock UOM, in words: "1 CS" (the stock unit), "2 CS", "24 per CS".
    /// Without a stock UOM (free item) the bare conversion: "×2".
    /// </summary>
    public string SizeText
    {
        get
        {
            var c = InvoiceLineTransferService.Snap(Conversion);
            if (c is not > 0) return "no conversion";
            var stock = string.IsNullOrWhiteSpace(StockUomName) ? null : StockUomName.Trim();
            if (stock is null) return c == 1m ? "×1" : $"×{InvoiceLineTransferService.FormatRatio(c.Value)}";
            return c >= 1m
                ? $"{InvoiceLineTransferService.FormatRatio(c.Value)} {stock}"
                : $"{InvoiceLineTransferService.FormatRatio(1m / c.Value)} per {stock}";
        }
    }

    /// <summary>
    /// How much stock a quantity of this unit is: "16 PK", "1/12 PK", "2.5 PK". Null without a conversion or stock UOM.
    /// </summary>
    public string? StockFor(decimal quantity)
    {
        var c = InvoiceLineTransferService.Snap(Conversion);
        if (c is not > 0 || string.IsNullOrWhiteSpace(StockUomName)) return null;
        var v = quantity * c.Value;
        var stock = StockUomName.Trim();
        if (v is > 0 and < 1m)
        {
            var per = Math.Round(1m / v);
            if (per > 1 && Math.Abs(1m / v - per) <= 0.0001m * per) return $"1/{per:0} {stock}";
        }
        return $"{InvoiceLineTransferService.FormatRatio(v)} {stock}";
    }

    /// <summary>"2 CS · ₱1,713.34": size and today's price.</summary>
    public string Detail => Price is decimal p ? $"{SizeText} · ₱{p:N2}" : SizeText;

    /// <summary>For a dropdown: "PC — 2 CS · ₱1,713.34".</summary>
    public string OptionText => $"{UomName} — {Detail}";

    /// <summary>"PK (×2)", "PC (1/12)", or just the name at conversion 1. Drifted saves (2.000004) read as meant (2).</summary>
    public string Label => InvoiceLineTransferService.ConversionText(Conversion) is { } text ? $"{UomName} ({text})" : UomName;
}

/// <summary>A subd item with its units. Lines / Invoices count the saved invoices that use it.</summary>
public sealed record TransferItemInfo(int SubdItemId, int SubDistributorId, string Code, string Name, int CompanyItemId,
    bool IsActive, IReadOnlyList<TransferUomInfo> Uoms, int Lines = 0, int Invoices = 0,
    string? CompanyItemCode = null, string? CompanyItemName = null)
{
    public string Label => $"{Code} - {Name}";

    /// <summary>"10014235 - TWIN EARL GREY …", or null when the company item isn't loaded.</summary>
    public string? CompanyItemLabel =>
        string.IsNullOrWhiteSpace(CompanyItemCode) && string.IsNullOrWhiteSpace(CompanyItemName) ? null
        : string.IsNullOrWhiteSpace(CompanyItemCode) ? CompanyItemName
        : string.IsNullOrWhiteSpace(CompanyItemName) ? CompanyItemCode
        : $"{CompanyItemCode} - {CompanyItemName}";
}

/// <summary>
/// A line that can't move. WouldBe is the quantity it would get in the new unit when that isn't a whole number
/// (keeping the stock amount); null when it's blocked for another reason (no price, …).
/// </summary>
public sealed record TransferBlockedLine(string InvoiceCode, DateOnly InvoiceDate, string FromUom, int Quantity, string Reason,
    int FromItemsUomId = 0, int ToItemsUomId = 0, string? ToUom = null, decimal? WouldBe = null)
{
    public bool IsSizeBlock => WouldBe is not null;
}

/// <summary>One "from → to" pair of a move: how many lines can move, how many can't, and the amounts of those that can.</summary>
public sealed record TransferMoveSummary(string FromUom, string ToUom, int Lines, string QuantityRule)
{
    public int FromItemsUomId { get; init; }
    public int ToItemsUomId { get; init; }
    public int Blocked { get; init; }
    /// <summary>Blocked because the quantity wouldn't be whole in the new unit.</summary>
    public int SizeBlocked { get; init; }
    public int Movable => Lines - Blocked;
    public decimal AmountBefore { get; init; }
    public decimal AmountAfter { get; init; }
    /// <summary>How quantities change for this unit.</summary>
    public QuantityMode Mode { get; init; }
    /// <summary>Lines whose quantity wouldn't be whole when keeping the stock (whatever the chosen mode).</summary>
    public int NotWholeLines { get; init; }
    /// <summary>One line to show before / after: the first blocked one, else the first one.</summary>
    public TransferExampleLine? Example { get; init; }
}

/// <summary>
/// One invoice line before and after the move. NewQuantity / NewAmount are null when it can't move;
/// WouldBe is then the fraction it would get (keeping the stock), and Reason why it can't.
/// </summary>
public sealed record TransferExampleLine(string InvoiceCode, DateOnly InvoiceDate, int Quantity, decimal Amount,
    int? NewQuantity, decimal? NewAmount, decimal? WouldBe, string? Reason);

public sealed class TransferPreview
{
    public int Invoices { get; init; }
    public int Lines { get; init; }
    public decimal AmountBefore { get; init; }
    public decimal AmountAfter { get; init; }
    public List<TransferMoveSummary> Moves { get; init; } = new();
    public List<TransferBlockedLine> Blocked { get; init; } = new();
    /// <summary>Identifies exactly what was previewed; the move is refused if the data changed since.</summary>
    public string Fingerprint { get; init; } = string.Empty;
    /// <summary>The move can't be planned at all (bad target, missing unit choice, …).</summary>
    public string? Error { get; init; }

    public bool CanMove => Error is null && Blocked.Count == 0;

    /// <summary>Some lines are blocked only because their quantity isn't whole in the new unit (keeping the stock amount).</summary>
    public bool HasSizeBlocks { get; init; }

    public static TransferPreview Fail(string error) => new() { Error = error };
}

public sealed record TransferResult(bool Ok, string? Error, TransferPreview? Preview = null);

/// <summary>What happens to a moved line's quantity.</summary>
public enum QuantityMode
{
    /// <summary>Same stock amount: 2 CS becomes 24 PC. For when both units' conversions are right.</summary>
    KeepStock,
    /// <summary>Same number as entered: 1 PC becomes 1 PK, re-priced. For when the old unit's conversion was wrong.</summary>
    KeepEntered
}

/// <summary>Outcome of moving one invoice line: its new quantity and amount, or why it can't move.</summary>
public readonly record struct LinePlan(int Quantity, decimal Amount, decimal BaseQuantity, string? BlockedReason)
{
    public bool IsBlocked => BlockedReason is not null;
}

/// <summary>
/// Moves saved invoice lines off a unit (or a whole item) so it can be deleted.
/// The stock quantity is kept: 2 BOX(×12) becomes 24 PC. A line whose quantity would not be a whole number in the
/// target unit is blocked, and nothing moves while any line is blocked. Moved lines are re-priced on their invoice date
/// with the same rules as saving an invoice (<see cref="InvoicePricing"/>), so the amount only changes by rounding or
/// when the target item has a different company price.
/// </summary>
public sealed class InvoiceLineTransferService
{
    private readonly IDbContextFactory<EntrielContext> _contextFactory;
    private readonly ILogger<InvoiceLineTransferService> _logger;

    public InvoiceLineTransferService(IDbContextFactory<EntrielContext> contextFactory, ILogger<InvoiceLineTransferService> logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    // ── Pure rules (unit tested) ─────────────────────────────────────────

    /// <summary>
    /// The quantity in the target unit that keeps the same stock quantity, or null when it isn't a whole number.
    /// Same conversion (or both missing) keeps the quantity. Conversions such as 0.0833333333 (1/12) are allowed a
    /// tiny rounding error: 12 PC → 0.9999999996 CS counts as 1.
    /// </summary>
    public static int? ConvertQuantity(int quantity, decimal? fromConversion, decimal? toConversion)
    {
        // Drifted saves (2.000004) count as the conversion they were meant to be (2), or large quantities would never be whole.
        fromConversion = Snap(fromConversion);
        toConversion = Snap(toConversion);
        if (fromConversion == toConversion) return quantity;
        if (fromConversion is not > 0 || toConversion is not > 0) return null;

        var exact = quantity * fromConversion.Value / toConversion.Value;
        var whole = Math.Round(exact, 0, MidpointRounding.AwayFromZero);
        if (Math.Abs(exact - whole) > 0.001m) return null;
        if (whole is > int.MaxValue or < int.MinValue) return null;
        if (whole == 0 && quantity != 0) return null;
        return (int)whole;
    }

    /// <summary>The quantity in the target unit that keeps the stock amount, whole or not (4 decimals). Null without conversions.</summary>
    public static decimal? ExactQuantity(int quantity, decimal? fromConversion, decimal? toConversion)
    {
        fromConversion = Snap(fromConversion);
        toConversion = Snap(toConversion);
        if (fromConversion == toConversion) return quantity;
        if (fromConversion is not > 0 || toConversion is not > 0) return null;
        return Math.Round(quantity * fromConversion.Value / toConversion.Value, 4, MidpointRounding.AwayFromZero);
    }

    /// <summary>Plans one line: converted quantity, then the target unit's price on the invoice date.</summary>
    public static LinePlan PlanLine(int quantity, decimal? fromConversion, UomPriceInfo target, bool isCredit, bool isFreeLine,
        QuantityMode mode = QuantityMode.KeepStock)
    {
        var toConversion = target.ConversionToBase > 0 ? target.ConversionToBase : (decimal?)null;
        var newQty = mode == QuantityMode.KeepEntered ? quantity : ConvertQuantity(quantity, fromConversion, toConversion);
        if (newQty is null)
            return new LinePlan(quantity, 0m, 0m,
                fromConversion is > 0 && toConversion is > 0
                    ? $"Would be {FormatRatio(ExactQuantity(quantity, fromConversion, toConversion) ?? 0m)} {target.UomName}; invoice quantities must be whole numbers"
                    : "One of the units has no conversion");

        if (!isFreeLine && !target.IsPriced)
            return new LinePlan(newQty.Value, 0m, 0m, target.Issue ?? "The target unit has no price on this invoice date");

        var amount = isFreeLine ? 0m : target.AmountFor(newQty.Value, isCredit);
        return new LinePlan(newQty.Value, amount, target.BaseQuantityFor(newQty.Value), null);
    }

    /// <summary>"qty ×12", "qty ÷12" or "qty unchanged" for one unit pair.</summary>
    public static string QuantityRule(decimal? fromConversion, decimal? toConversion, QuantityMode mode = QuantityMode.KeepStock)
    {
        if (mode == QuantityMode.KeepEntered) return "qty unchanged";
        fromConversion = Snap(fromConversion);
        toConversion = Snap(toConversion);
        if (fromConversion == toConversion || fromConversion is not > 0 || toConversion is not > 0) return "qty unchanged";
        var ratio = fromConversion.Value / toConversion.Value;
        return ratio >= 1m
            ? $"qty ×{FormatConversion(Math.Round(ratio, 4))}"
            : $"qty ÷{FormatConversion(Math.Round(1m / ratio, 4))}";
    }

    /// <summary>
    /// The best target unit for a source unit: same conversion and same name, then same conversion, then same name.
    /// Names are compared the way the stock UOM is matched (CS = CASE, PC = PIECE, …).
    /// </summary>
    public static int? SuggestTarget(TransferUomInfo from, IReadOnlyList<TransferUomInfo> targets)
    {
        var active = targets.Where(t => t.IsActive && t.ItemsUomId != from.ItemsUomId).ToList();
        var name = StockUomSuggester.Canon(from.UomName);
        bool SameConv(TransferUomInfo t) => Snap(t.Conversion) is decimal c && Snap(from.Conversion) is decimal f && c == f;
        bool SameName(TransferUomInfo t) => StockUomSuggester.Canon(t.UomName) == name;

        return (active.FirstOrDefault(t => SameConv(t) && SameName(t))
                ?? active.FirstOrDefault(SameConv)
                ?? active.FirstOrDefault(SameName))?.ItemsUomId;
    }

    /// <summary>
    /// How alike two item names are, 0 to 1: the share of words they have in common ("PR-GATSBY HRD &amp; FREE3G 33+3X16"
    /// vs "PR-GATSBY MAT &amp; HRD3G 33+3X16" ≈ 0.5). Words are letters/digits; one-letter words and "&amp;" don't count.
    /// </summary>
    public static double NameSimilarity(string? a, string? b)
    {
        static HashSet<string> Words(string? s) => (s ?? "")
            .ToUpperInvariant()
            .Split(s is null ? Array.Empty<char>() : s.Where(c => !char.IsLetterOrDigit(c)).Distinct().ToArray(),
                StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 1)
            .ToHashSet();

        var x = Words(a);
        var y = Words(b);
        if (x.Count == 0 || y.Count == 0) return 0;
        return (double)x.Intersect(y).Count() / x.Union(y).Count();
    }

    /// <summary>A size ratio for people: whole numbers as is ("24"), else up to 4 decimals ("4.8").</summary>
    public static string FormatRatio(decimal value)
    {
        var whole = Math.Round(value);
        return Math.Abs(value - whole) < 0.0001m ? whole.ToString("0", CultureInfo.InvariantCulture) : FormatConversion(Math.Round(value, 4));
    }

    /// <summary>
    /// How one unit compares to another, in words: "same size", "1 PC = 2 Piece", "12 PC = 1 CS".
    /// Ok is true when the sizes match (the quantity stays the same).
    /// </summary>
    public static (string Text, bool Ok) CompareSizes(TransferUomInfo from, TransferUomInfo to, bool oldNew = false)
    {
        var f = Snap(from.Conversion);
        var t = Snap(to.Conversion);
        if (f == t) return ("same size", true);
        if (f is not > 0 || t is not > 0) return ("size unknown", false);
        var ratio = f.Value / t.Value;
        // "old Case" / "new Case" when both units are called the same, so it's clear which is which.
        var a = oldNew ? $"old {from.UomName}" : from.UomName;
        var b = oldNew ? $"new {to.UomName}" : to.UomName;
        return ratio >= 1m
            ? ($"1 {a} = {FormatRatio(ratio)} {b}", false)
            : ($"{FormatRatio(1m / ratio)} {a} = 1 {b}", false);
    }

    public static string FormatConversion(decimal value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>A saved conversion as it was meant: 2.000004 → 2, 0.0833333 → 1/12 (same rule as the UOM window).</summary>
    public static decimal? Snap(decimal? conversion) =>
        conversion is decimal c && c > 0 ? Components.Modals.AddUom.SnapConversion(c) : conversion;

    /// <summary>"×2", "1/12", or null for conversion 1 / none.</summary>
    public static string? ConversionText(decimal? conversion)
    {
        if (Snap(conversion) is not decimal c || c <= 0 || c == 1m) return null;
        if (c < 1m)
        {
            var per = Math.Round(1m / c);
            if (per > 1 && Math.Abs(1m / c - per) <= 0.0001m * per) return $"1/{per:0}";
        }
        return $"×{FormatConversion(c)}";
    }

    // ── Reads ────────────────────────────────────────────────────────────

    /// <summary>The item with every unit (active or not) and how many saved invoice lines use each.</summary>
    public async Task<TransferItemInfo?> GetItemAsync(int subdItemId, CancellationToken ct = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(ct);

        var item = await context.SubdItems.AsNoTracking()
            .Where(si => si.SubdItemId == subdItemId)
            .Select(si => new
            {
                si.SubdItemId, si.SubDistributorId, si.SubdItemCode, si.ItemName, si.CompanyItemId, si.IsActive,
                CompanyItemCode = si.CompanyItem.ItemCode, CompanyItemName = si.CompanyItem.ItemName,
                si.CompanyItem.StockUomName
            })
            .FirstOrDefaultAsync(ct);
        if (item is null) return null;

        var usage = await context.SalesInvoiceItems.AsNoTracking()
            .Where(l => l.SubdItemId == subdItemId)
            .Select(l => new { l.ItemsUomId, l.SalesInvoiceId })
            .ToListAsync(ct);

        var uoms = await context.ItemsUoms.AsNoTracking()
            .Where(u => u.SubdItemId == subdItemId)
            .OrderByDescending(u => u.IsActive).ThenBy(u => u.UomName)
            .Select(u => new { u.ItemsUomId, u.UomName, u.ConversionToBase, u.IsActive })
            .ToListAsync(ct);

        var prices = await TodayPricesAsync(context, item.SubDistributorId, new[] { subdItemId }, ct);

        var rows = uoms.Select(u =>
        {
            var lines = usage.Where(x => x.ItemsUomId == u.ItemsUomId).ToList();
            return new TransferUomInfo(u.ItemsUomId, subdItemId, u.UomName, u.ConversionToBase, u.IsActive,
                lines.Count, lines.Select(x => x.SalesInvoiceId).Distinct().Count(),
                prices.GetValueOrDefault(u.ItemsUomId), item.StockUomName);
        }).ToList();

        return new TransferItemInfo(item.SubdItemId, item.SubDistributorId, item.SubdItemCode, item.ItemName, item.CompanyItemId,
            item.IsActive, rows, usage.Count, usage.Select(x => x.SalesInvoiceId).Distinct().Count(),
            item.CompanyItemCode, item.CompanyItemName);
    }

    /// <summary>Active items of the sub distributor (with their active units) that lines can be moved to.</summary>
    public async Task<List<TransferItemInfo>> GetTargetItemsAsync(int subDistributorId, int excludeSubdItemId, CancellationToken ct = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(ct);

        var items = await context.SubdItems.AsNoTracking()
            .Where(si => si.SubDistributorId == subDistributorId && si.IsActive && si.SubdItemId != excludeSubdItemId)
            .OrderBy(si => si.SubdItemCode)
            .Select(si => new
            {
                si.SubdItemId, si.SubDistributorId, si.SubdItemCode, si.ItemName, si.CompanyItemId,
                si.CompanyItem.StockUomName,
                Uoms = si.ItemsUoms.Where(u => u.IsActive)
                    .Select(u => new { u.ItemsUomId, u.UomName, u.ConversionToBase })
                    .ToList()
            })
            .ToListAsync(ct);

        var prices = await TodayPricesAsync(context, subDistributorId, items.Select(i => i.SubdItemId), ct);

        return items
            .Where(i => i.Uoms.Count > 0)
            .Select(i => new TransferItemInfo(i.SubdItemId, i.SubDistributorId, i.SubdItemCode, i.ItemName, i.CompanyItemId, true,
                i.Uoms.OrderBy(u => u.ConversionToBase ?? decimal.MaxValue).ThenBy(u => u.UomName)
                      .Select(u => new TransferUomInfo(u.ItemsUomId, i.SubdItemId, u.UomName, u.ConversionToBase, true,
                          Price: prices.GetValueOrDefault(u.ItemsUomId), StockUomName: i.StockUomName))
                      .ToList()))
            .ToList();
    }

    /// <summary>Today's price of each unit (for display only; moved lines are priced on their own invoice date).</summary>
    private static async Task<Dictionary<int, decimal?>> TodayPricesAsync(
        EntrielContext context, int subDistributorId, IEnumerable<int> subdItemIds, CancellationToken ct)
    {
        var prices = await InvoicePricing.LoadUomPricesAsync(
            context, subDistributorId, DateOnly.FromDateTime(DateTime.Today), subdItemIds, ct);
        return prices.ToDictionary(kv => kv.Key, kv => kv.Value.IsPriced ? kv.Value.UnitPrice : (decimal?)null);
    }

    // ── Preview ──────────────────────────────────────────────────────────

    /// <summary>Moving every line of one unit to another active unit of the same item.</summary>
    public async Task<TransferPreview> PreviewUomAsync(int fromItemsUomId, int toItemsUomId, QuantityMode mode = QuantityMode.KeepStock,
        CancellationToken ct = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(ct);
        var subdItemId = await context.ItemsUoms.AsNoTracking()
            .Where(u => u.ItemsUomId == fromItemsUomId).Select(u => (int?)u.SubdItemId).FirstOrDefaultAsync(ct);
        if (subdItemId is null) return TransferPreview.Fail("The unit no longer exists.");

        var (preview, _) = await PlanAsync(context, subdItemId.Value,
            new Dictionary<int, int> { [fromItemsUomId] = toItemsUomId }, requireAllUnits: false, sameItem: true,
            new Dictionary<int, QuantityMode> { [fromItemsUomId] = mode }, track: false, ct);
        return preview;
    }

    /// <summary>
    /// Moving every line of a unit to a unit of the same item that isn't saved yet (added in the units window).
    /// Priced as that unit would be; the real move runs after it's saved (<see cref="MoveToSavedUnitAsync"/>).
    /// </summary>
    public async Task<TransferPreview> PreviewUomToNewAsync(int fromItemsUomId, string newUomName, decimal conversion,
        QuantityMode mode = QuantityMode.KeepStock, int newUnitId = NewUnitId, CancellationToken ct = default)
    {
        if (newUnitId >= 0) throw new ArgumentOutOfRangeException(nameof(newUnitId), "An unsaved unit's id must be negative.");
        await using var context = await _contextFactory.CreateDbContextAsync(ct);
        var subdItemId = await context.ItemsUoms.AsNoTracking()
            .Where(u => u.ItemsUomId == fromItemsUomId).Select(u => (int?)u.SubdItemId).FirstOrDefaultAsync(ct);
        if (subdItemId is null) return TransferPreview.Fail("The unit no longer exists.");
        if (conversion <= 0) return TransferPreview.Fail($"{newUomName} needs a conversion first.");

        var virt = new VirtualUom(newUnitId, subdItemId.Value, newUomName.Trim(), conversion);
        var (preview, _) = await PlanAsync(context, subdItemId.Value,
            new Dictionary<int, int> { [fromItemsUomId] = newUnitId }, requireAllUnits: false, sameItem: true,
            new Dictionary<int, QuantityMode> { [fromItemsUomId] = mode }, track: false, ct, virt);
        return preview;
    }

    /// <summary>The id an unsaved unit has in a preview.</summary>
    public const int NewUnitId = -1;

    /// <summary>
    /// A move queued on an unsaved unit, run after the item was saved: finds the (now saved) unit by name, checks every
    /// line again and moves them, then deletes the old unit. All or nothing; the error says why when it can't.
    /// </summary>
    public async Task<TransferResult> MoveToSavedUnitAsync(int fromItemsUomId, string toUomName, QuantityMode mode, int userId,
        CancellationToken ct = default)
    {
        int? toId;
        await using (var context = await _contextFactory.CreateDbContextAsync(ct))
        {
            var from = await context.ItemsUoms.AsNoTracking()
                .Where(u => u.ItemsUomId == fromItemsUomId).Select(u => new { u.SubdItemId }).FirstOrDefaultAsync(ct);
            if (from is null) return new TransferResult(false, "The old unit no longer exists.");
            var name = toUomName.Trim();
            toId = await context.ItemsUoms.AsNoTracking()
                .Where(u => u.SubdItemId == from.SubdItemId && u.IsActive && u.ItemsUomId != fromItemsUomId && u.UomName == name)
                .Select(u => (int?)u.ItemsUomId).FirstOrDefaultAsync(ct);
        }
        if (toId is null) return new TransferResult(false, $"{toUomName} wasn't saved as an active unit.");

        var preview = await PreviewUomAsync(fromItemsUomId, toId.Value, mode, ct);
        if (preview.Error is not null) return new TransferResult(false, preview.Error, preview);
        if (preview.Blocked.Count > 0)
            return new TransferResult(false, $"{preview.Blocked.Count} of {preview.Lines} lines can't move ({preview.Blocked[0].Reason}).", preview);
        return await MoveUomAndDeleteAsync(fromItemsUomId, toId.Value, preview.Fingerprint, userId, mode, ct);
    }

    /// <summary>
    /// Moving every line of an item to another item. <paramref name="uomMap"/>: source unit → target unit.
    /// <paramref name="modes"/>: source unit → how its quantities change (missing: keep the stock).
    /// </summary>
    public async Task<TransferPreview> PreviewItemAsync(int fromSubdItemId, IReadOnlyDictionary<int, int> uomMap,
        IReadOnlyDictionary<int, QuantityMode>? modes = null, bool partial = false, CancellationToken ct = default)
    {
        // partial: check only the units already matched (the rest are still being picked). The move always needs every unit.
        await using var context = await _contextFactory.CreateDbContextAsync(ct);
        var (preview, _) = await PlanAsync(context, fromSubdItemId, uomMap, requireAllUnits: !partial, sameItem: false, modes, track: false, ct);
        return preview;
    }

    // ── Move ─────────────────────────────────────────────────────────────

    /// <summary>Moves the unit's lines to the target unit, then deletes the unit. All or nothing.</summary>
    public Task<TransferResult> MoveUomAndDeleteAsync(int fromItemsUomId, int toItemsUomId, string fingerprint, int userId,
        QuantityMode mode = QuantityMode.KeepStock, CancellationToken ct = default) =>
        MoveAsync(async context =>
        {
            var subdItemId = await context.ItemsUoms.AsNoTracking()
                .Where(u => u.ItemsUomId == fromItemsUomId).Select(u => (int?)u.SubdItemId).FirstOrDefaultAsync(ct);
            return subdItemId;
        },
        new Dictionary<int, int> { [fromItemsUomId] = toItemsUomId }, requireAllUnits: false, sameItem: true,
        new Dictionary<int, QuantityMode> { [fromItemsUomId] = mode }, fingerprint, userId,
        async (context, _) =>
        {
            var uom = await context.ItemsUoms.FirstOrDefaultAsync(u => u.ItemsUomId == fromItemsUomId, ct);
            if (uom is not null) context.ItemsUoms.Remove(uom);
        }, ct);

    /// <summary>Moves every line of the item to another item, then deletes the item and its units. All or nothing.</summary>
    public Task<TransferResult> MoveItemAndDeleteAsync(int fromSubdItemId, IReadOnlyDictionary<int, int> uomMap, string fingerprint,
        int userId, IReadOnlyDictionary<int, QuantityMode>? modes = null, CancellationToken ct = default) =>
        MoveAsync(_ => Task.FromResult<int?>(fromSubdItemId), uomMap, requireAllUnits: true, sameItem: false, modes, fingerprint, userId,
        async (context, _) =>
        {
            var uoms = await context.ItemsUoms.Where(u => u.SubdItemId == fromSubdItemId).ToListAsync(ct);
            context.ItemsUoms.RemoveRange(uoms);
            await context.SaveChangesAsync(ct);   // units first, so the item's delete doesn't trip the relationship
            var item = await context.SubdItems.FirstOrDefaultAsync(si => si.SubdItemId == fromSubdItemId, ct);
            if (item is not null) context.SubdItems.Remove(item);
        }, ct);

    private async Task<TransferResult> MoveAsync(
        Func<EntrielContext, Task<int?>> resolveItem,
        IReadOnlyDictionary<int, int> uomMap, bool requireAllUnits, bool sameItem, IReadOnlyDictionary<int, QuantityMode>? modes,
        string fingerprint, int userId,
        Func<EntrielContext, IReadOnlyDictionary<int, int>, Task> deleteSource,
        CancellationToken ct)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(ct);
        await using var tx = await context.Database.BeginTransactionAsync(ct);
        try
        {
            var subdItemId = await resolveItem(context);
            if (subdItemId is null) return new TransferResult(false, "The unit or item no longer exists.");

            var (preview, plan) = await PlanAsync(context, subdItemId.Value, uomMap, requireAllUnits, sameItem, modes, track: true, ct);
            if (preview.Error is not null) return new TransferResult(false, preview.Error, preview);
            if (preview.Blocked.Count > 0) return new TransferResult(false, "Some lines can't be moved.", preview);
            if (!string.Equals(preview.Fingerprint, fingerprint, StringComparison.Ordinal))
                return new TransferResult(false, "The invoices changed since the preview. Check the new preview and try again.", preview);

            var now = DateTime.Now;
            foreach (var (line, p, target) in plan)
            {
                line.SubdItemId = target.SubdItemId;
                line.ItemsUomId = target.ItemsUomId;
                line.Quantity = p.Quantity;
                line.Amount = p.Amount;
                line.BaseQuantity = p.BaseQuantity;
                line.StockPriceUsed = target.StockPrice;
                line.CompanyItemPriceHistoryId = target.CompanyItemPriceHistoryId;
                line.PricedAt = now;
                line.UpdatedDate = now;
                line.UpdatedBy = userId > 0 ? userId : line.UpdatedBy;
            }

            await RemapArchivedLinesAsync(context, uomMap, modes, ct);
            await context.SaveChangesAsync(ct);

            await deleteSource(context, uomMap);
            await context.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new TransferResult(true, null, preview);
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(ct);
            var msg = ex.GetBaseException().Message;
            _logger.LogError(ex, "Moving invoice lines failed: {Message}", msg);
            return new TransferResult(false, $"Unable to move the invoice lines: {msg}");
        }
    }

    /// <summary>
    /// Deleted (archived) invoices that used the unit point to the target too, so restoring them still works.
    /// Quantities follow the same rule as the live lines; a row that wouldn't be whole stays as it is.
    /// Their archived amount is kept as it was.
    /// </summary>
    private static async Task RemapArchivedLinesAsync(EntrielContext context, IReadOnlyDictionary<int, int> uomMap,
        IReadOnlyDictionary<int, QuantityMode>? modes, CancellationToken ct)
    {
        var ids = uomMap.Keys.Concat(uomMap.Values).Distinct().ToList();
        var uoms = await context.ItemsUoms.AsNoTracking()
            .Where(u => ids.Contains(u.ItemsUomId))
            .Select(u => new { u.ItemsUomId, u.SubdItemId, u.ConversionToBase })
            .ToDictionaryAsync(u => u.ItemsUomId, ct);

        var fromIds = uomMap.Keys.ToList();
        var archived = await context.DeletedSalesInvoiceItems.Where(a => fromIds.Contains(a.ItemsUomId)).ToListAsync(ct);
        foreach (var a in archived)
        {
            if (!uoms.TryGetValue(a.ItemsUomId, out var from) || !uoms.TryGetValue(uomMap[a.ItemsUomId], out var to)) continue;
            var qty = ModeFor(modes, a.ItemsUomId) == QuantityMode.KeepEntered ? a.Quantity : ConvertQuantity(a.Quantity, from.ConversionToBase, to.ConversionToBase);
            if (qty is null) continue;

            a.SubdItemId = to.SubdItemId;
            a.ItemsUomId = to.ItemsUomId;
            a.Quantity = qty.Value;
            if (to.ConversionToBase is > 0)
                a.BaseQuantity = Math.Round(Math.Abs(qty.Value) * to.ConversionToBase.Value, 6, MidpointRounding.AwayFromZero);
        }
    }

    // ── Planning ─────────────────────────────────────────────────────────

    private static QuantityMode ModeFor(IReadOnlyDictionary<int, QuantityMode>? modes, int fromItemsUomId) =>
        modes is not null && modes.TryGetValue(fromItemsUomId, out var m) ? m : QuantityMode.KeepStock;

    private async Task<(TransferPreview Preview, List<(SalesInvoiceItem Line, LinePlan Plan, UomPriceInfo Target)> Plan)> PlanAsync(
        EntrielContext context, int fromSubdItemId, IReadOnlyDictionary<int, int> uomMap,
        bool requireAllUnits, bool sameItem, IReadOnlyDictionary<int, QuantityMode>? modes, bool track, CancellationToken ct,
        VirtualUom? newTarget = null)
    {
        var empty = new List<(SalesInvoiceItem, LinePlan, UomPriceInfo)>();

        var source = await context.SubdItems.AsNoTracking()
            .Where(si => si.SubdItemId == fromSubdItemId)
            .Select(si => new { si.SubdItemId, si.SubDistributorId })
            .FirstOrDefaultAsync(ct);
        if (source is null) return (TransferPreview.Fail("The item no longer exists."), empty);

        if (uomMap.Count == 0) return (TransferPreview.Fail("Choose where the invoice lines should go."), empty);

        var ids = uomMap.Keys.Concat(uomMap.Values).Distinct().ToList();
        var uoms = await context.ItemsUoms.AsNoTracking()
            .Where(u => ids.Contains(u.ItemsUomId))
            .Select(u => new
            {
                u.ItemsUomId, u.SubdItemId, u.UomName, u.ConversionToBase, u.IsActive,
                ItemActive = u.SubdItem.IsActive, u.SubdItem.SubDistributorId
            })
            .ToDictionaryAsync(u => u.ItemsUomId, ct);

        // A unit not saved yet: same item, active.
        if (newTarget is not null && uoms.Values.FirstOrDefault(u => u.SubdItemId == newTarget.SubdItemId) is { } sibling)
            uoms[newTarget.ItemsUomId] = new
            {
                ItemsUomId = newTarget.ItemsUomId, SubdItemId = newTarget.SubdItemId, UomName = newTarget.UomName,
                ConversionToBase = (decimal?)newTarget.ConversionToBase, IsActive = true,
                ItemActive = sibling.ItemActive, SubDistributorId = sibling.SubDistributorId
            };

        foreach (var (fromId, toId) in uomMap)
        {
            if (!uoms.TryGetValue(fromId, out var from) || from.SubdItemId != fromSubdItemId)
                return (TransferPreview.Fail("A unit to move no longer belongs to this item."), empty);
            if (!uoms.TryGetValue(toId, out var to))
                return (TransferPreview.Fail("The target unit no longer exists."), empty);
            if (fromId == toId)
                return (TransferPreview.Fail("Choose a different unit to move the lines to."), empty);
            if (!to.IsActive || !to.ItemActive)
                return (TransferPreview.Fail($"{to.UomName} is inactive. Choose an active unit."), empty);
            if (to.SubDistributorId != source.SubDistributorId)
                return (TransferPreview.Fail("The target item belongs to another sub distributor."), empty);
            if (sameItem ? to.SubdItemId != fromSubdItemId : to.SubdItemId == fromSubdItemId)
                return (TransferPreview.Fail(sameItem ? "Choose a unit of the same item." : "Choose a unit of another item."), empty);
        }

        if (!sameItem && uomMap.Values.Select(v => uoms[v].SubdItemId).Distinct().Count() > 1)
            return (TransferPreview.Fail("Move all units to the same item."), empty);

        var linesQuery = context.SalesInvoiceItems.Include(l => l.SalesInvoice)
            .Where(l => l.SubdItemId == fromSubdItemId);
        if (!track) linesQuery = linesQuery.AsNoTracking();
        if (!requireAllUnits)
        {
            var fromIds = uomMap.Keys.ToList();
            linesQuery = linesQuery.Where(l => fromIds.Contains(l.ItemsUomId));
        }
        var lines = await linesQuery.OrderBy(l => l.SalesInvoiceItemId).ToListAsync(ct);

        if (requireAllUnits)
        {
            var unmapped = lines.Where(l => !uomMap.ContainsKey(l.ItemsUomId)).Select(l => l.ItemsUomId).Distinct().ToList();
            if (unmapped.Count > 0)
            {
                var names = await context.ItemsUoms.AsNoTracking()
                    .Where(u => unmapped.Contains(u.ItemsUomId)).Select(u => u.UomName).ToListAsync(ct);
                return (TransferPreview.Fail($"Choose a target unit for {string.Join(", ", names)}."), empty);
            }
        }

        // Each invoice date has its own company price.
        var targetItemIds = uomMap.Values.Select(v => uoms[v].SubdItemId).Distinct().ToList();
        var pricesByDate = new Dictionary<DateOnly, Dictionary<int, UomPriceInfo>>();
        foreach (var date in lines.Select(l => l.SalesInvoice.SalesInvoiceDate).Distinct())
            pricesByDate[date] = await InvoicePricing.LoadUomPricesAsync(context, source.SubDistributorId, date, targetItemIds, ct,
                newTarget is null ? null : new[] { newTarget });

        var plan = new List<(SalesInvoiceItem, LinePlan, UomPriceInfo)>();
        var blocked = new List<TransferBlockedLine>();
        var fp = new StringBuilder();
        foreach (var (k, v) in uomMap.OrderBy(kv => kv.Key))
            fp.Append(k).Append('>').Append(v).Append(':').Append(ModeFor(modes, k)).Append(';');
        var sizeBlocks = false;
        var tally = uomMap.Keys.ToDictionary(k => k, _ => (Blocked: 0, Size: 0, Before: 0m, After: 0m, NotWhole: 0));
        var examples = new Dictionary<int, (TransferExampleLine Line, bool Blocked)>();
        void Example(int fromId, TransferExampleLine ex, bool isBlocked)
        {
            // The first blocked line explains the problem best; otherwise the first line.
            if (!examples.TryGetValue(fromId, out var cur) || (isBlocked && !cur.Blocked)) examples[fromId] = (ex, isBlocked);
        }

        decimal before = 0m, after = 0m;
        foreach (var line in lines)
        {
            var from = uoms[line.ItemsUomId];
            var toId = uomMap[line.ItemsUomId];
            var invoice = line.SalesInvoice;
            var mode = ModeFor(modes, line.ItemsUomId);
            if (ConvertQuantity(line.Quantity, from.ConversionToBase, uoms[toId].ConversionToBase) is null)
            {
                var tw = tally[line.ItemsUomId];
                tally[line.ItemsUomId] = tw with { NotWhole = tw.NotWhole + 1 };
            }

            if (!pricesByDate[invoice.SalesInvoiceDate].TryGetValue(toId, out var target))
            {
                blocked.Add(new TransferBlockedLine(invoice.SalesInvoiceCode, invoice.SalesInvoiceDate, from.UomName, line.Quantity,
                    "The target unit can't be priced", line.ItemsUomId, toId, uoms[toId].UomName));
                Example(line.ItemsUomId, new TransferExampleLine(invoice.SalesInvoiceCode, invoice.SalesInvoiceDate, line.Quantity,
                    line.Amount, null, null, null, "The new unit can't be priced"), true);
                var tb = tally[line.ItemsUomId];
                tally[line.ItemsUomId] = tb with { Blocked = tb.Blocked + 1 };
                continue;
            }

            var isCredit = string.Equals(invoice.OrderType?.Trim(), "Credit", StringComparison.OrdinalIgnoreCase);
            var isFree = string.Equals(line.PriceSource, "Free", StringComparison.OrdinalIgnoreCase);
            var p = PlanLine(line.Quantity, from.ConversionToBase, target, isCredit, isFree, mode);

            fp.Append(line.SalesInvoiceItemId).Append(':').Append(line.ItemsUomId).Append(':').Append(line.Quantity)
              .Append(':').Append(line.Amount.ToString(CultureInfo.InvariantCulture)).Append('|');

            if (p.IsBlocked)
            {
                var toConv = target.ConversionToBase > 0 ? target.ConversionToBase : (decimal?)null;
                var isSize = mode == QuantityMode.KeepStock && ConvertQuantity(line.Quantity, from.ConversionToBase, toConv) is null
                    && ExactQuantity(line.Quantity, from.ConversionToBase, toConv) is not null;
                if (isSize) sizeBlocks = true;
                blocked.Add(new TransferBlockedLine(invoice.SalesInvoiceCode, invoice.SalesInvoiceDate, from.UomName, line.Quantity,
                    p.BlockedReason!, line.ItemsUomId, toId, target.UomName,
                    isSize ? ExactQuantity(line.Quantity, from.ConversionToBase, toConv) : null));
                Example(line.ItemsUomId, new TransferExampleLine(invoice.SalesInvoiceCode, invoice.SalesInvoiceDate, line.Quantity,
                    line.Amount, null, null, isSize ? ExactQuantity(line.Quantity, from.ConversionToBase, toConv) : null,
                    isSize ? "Invoice quantities must be whole numbers" : p.BlockedReason), true);
                var tb = tally[line.ItemsUomId];
                tally[line.ItemsUomId] = tb with { Blocked = tb.Blocked + 1, Size = tb.Size + (isSize ? 1 : 0) };
                continue;
            }

            before += line.Amount;
            after += p.Amount;
            var tm = tally[line.ItemsUomId];
            tally[line.ItemsUomId] = tm with { Before = tm.Before + line.Amount, After = tm.After + p.Amount };
            Example(line.ItemsUomId, new TransferExampleLine(invoice.SalesInvoiceCode, invoice.SalesInvoiceDate, line.Quantity,
                line.Amount, p.Quantity, p.Amount, null, null), false);
            plan.Add((line, p, target));
        }

        var moves = uomMap
            .Select(kv => (From: uoms[kv.Key], To: uoms[kv.Value], Lines: lines.Count(l => l.ItemsUomId == kv.Key), T: tally[kv.Key]))
            .Where(m => m.Lines > 0)
            .Select(m => new TransferMoveSummary(m.From.UomName, m.To.UomName, m.Lines,
                QuantityRule(m.From.ConversionToBase, m.To.ConversionToBase, ModeFor(modes, m.From.ItemsUomId)))
            {
                FromItemsUomId = m.From.ItemsUomId,
                ToItemsUomId = m.To.ItemsUomId,
                Blocked = m.T.Blocked,
                SizeBlocked = m.T.Size,
                AmountBefore = m.T.Before,
                AmountAfter = m.T.After,
                Mode = ModeFor(modes, m.From.ItemsUomId),
                NotWholeLines = m.T.NotWhole,
                Example = examples.TryGetValue(m.From.ItemsUomId, out var ex) ? ex.Line : null
            })
            .ToList();

        var preview = new TransferPreview
        {
            Invoices = lines.Select(l => l.SalesInvoiceId).Distinct().Count(),
            Lines = lines.Count,
            AmountBefore = before,
            AmountAfter = after,
            Moves = moves,
            Blocked = blocked,
            HasSizeBlocks = sizeBlocks,
            Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fp.ToString())))[..16]
        };
        return (preview, plan);
    }
}
