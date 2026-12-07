using Microsoft.EntityFrameworkCore;
using STTproject.Data;

namespace STTproject.Features.Pricing;

// Price of one subd UOM on a given invoice date, derived from company price history.
public sealed record UomPriceInfo(
    int ItemsUomId,
    int SubdItemId,
    string SubdItemCode,
    string UomName,
    decimal ConversionToBase,
    decimal? StockPrice,
    int? CompanyItemPriceHistoryId,
    string? Issue,
    bool IsFree = false,
    // The company had no price yet on the invoice date.
    bool IsFallbackPrice = false,
    DateOnly? PriceEffectiveDate = null)
{
    // Kept so existing callers compile: the stock UOM is always 1 now.
    public decimal StockConvToBase => 1m;

    // Free company items (no stock UOM, never priced) count as priced at ₱0.
    public bool IsPriced => Issue is null && (IsFree || StockPrice.HasValue);

    // Display price of one unit of this UOM.
    public decimal UnitPrice => IsPriced && !IsFree
        ? Math.Round(StockPrice!.Value * ConversionToBase, 2, MidpointRounding.AwayFromZero)
        : 0m;

    // Quantity in company stock units (can be fractional: 3 PC = 0.25 CS).
    public decimal BaseQuantityFor(int quantity) =>
        Math.Round(Math.Abs(quantity) * ConversionToBase, 6, MidpointRounding.AwayFromZero);

    // Line amount, rounded once: |qty| × conversion × stock price.
    public decimal AmountFor(int quantity, bool isCredit)
    {
        if (!IsPriced || IsFree) return 0m;
        var amount = Math.Round(
            Math.Abs(quantity) * ConversionToBase * StockPrice!.Value,
            2, MidpointRounding.AwayFromZero);
        return isCredit ? -amount : amount;
    }
}

// A unit that isn't saved yet, priced as if it were (to preview moving invoice lines onto it).
public sealed record VirtualUom(int ItemsUomId, int SubdItemId, string UomName, decimal ConversionToBase);

public static class InvoicePricing
{
    // Prices every UOM (active or not) of the sub distributor's items on the invoice date.
    public static async Task<Dictionary<int, UomPriceInfo>> LoadUomPricesAsync(
        EntrielContext context,
        int subDistributorId,
        DateOnly invoiceDate,
        IEnumerable<int>? subdItemIds,
        CancellationToken ct = default,
        IReadOnlyList<VirtualUom>? extraUoms = null)
    {
        var priceListType = await context.SubDistributors.AsNoTracking()
            .Where(s => s.SubDistributorId == subDistributorId)
            .Select(s => s.PriceListType)
            .FirstOrDefaultAsync(ct);

        var itemsQuery = context.SubdItems.AsNoTracking()
            .Where(si => si.SubDistributorId == subDistributorId);

        var ids = subdItemIds?.Distinct().ToList();
        if (ids is not null)
            itemsQuery = itemsQuery.Where(si => ids.Contains(si.SubdItemId));

        var items = await itemsQuery
            .Select(si => new
            {
                si.SubdItemId,
                si.SubdItemCode,
                si.CompanyItemId,
                si.CompanyItem.StockUomName,
                si.CompanyItem.StockPrice,
                IsDual = si.CompanyItem.StockPriceRegional != null,
                HasListPrice = si.CompanyItem.StockPriceRegional != null || si.CompanyItem.StockPriceNational != null,
                Uoms = si.ItemsUoms
                    .Select(u => new { u.ItemsUomId, u.UomName, u.ConversionToBase, u.IsActive })
                    .ToList()
            })
            .ToListAsync(ct);

        var companyIds = items.Select(i => i.CompanyItemId).Distinct().ToList();
        var cutoff = invoiceDate.AddDays(1).ToDateTime(TimeOnly.MinValue);   // effective on or before the invoice date

        // Every price row of these items.
        var allHistory = await context.CompanyItemPriceHistories.AsNoTracking()
            .Where(h => companyIds.Contains(h.CompanyItemId))
            .Select(h => new { h.CompanyItemId, h.PriceListType, h.EffectivityDate, h.CompanyItemPriceHistoryId, h.NewPrice })
            .ToListAsync(ct);

        // Company items that have ever had a price row (any list, any date): these are never "free".
        var everPriced = allHistory.Select(h => h.CompanyItemId).ToHashSet();

        // Latest row on or before the invoice date per.
        var latest = allHistory
            .Where(h => h.EffectivityDate < cutoff)
            .GroupBy(h => (h.CompanyItemId, h.PriceListType))
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(h => h.EffectivityDate.Date)
                      .ThenByDescending(h => h.CompanyItemPriceHistoryId)
                      .First());

        // Earliest row per (company item, price list).
        var earliest = allHistory
            .GroupBy(h => (h.CompanyItemId, h.PriceListType))
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(h => h.EffectivityDate.Date)
                      .ThenBy(h => h.CompanyItemPriceHistoryId)
                      .First());

        var result = new Dictionary<int, UomPriceInfo>();

        foreach (var item in items)
        {
            var hasStockUom = !string.IsNullOrWhiteSpace(item.StockUomName);
            var hasAnyPrice = (item.StockPrice ?? 0m) != 0m || item.HasListPrice || everPriced.Contains(item.CompanyItemId);
            var isFree = !hasStockUom && !hasAnyPrice;

            string? itemIssue = null;
            string? listType = item.IsDual ? priceListType : null;
            var hasPrice = false;
            decimal? newPrice = null;
            int? historyId = null;
            var isFallback = false;
            DateOnly? effectiveDate = null;

            if (!isFree)
            {
                if (!hasStockUom)
                    itemIssue = "Company item has a price but no stock UOM";
                else if (item.IsDual && string.IsNullOrWhiteSpace(priceListType))
                    itemIssue = "Sub distributor has no price list (Regional/National)";
                else
                {
                    var key = (item.CompanyItemId, listType);
                    hasPrice = latest.TryGetValue(key, out var price);
                    if (!hasPrice && earliest.TryGetValue(key, out var first))
                    {
                        // The invoice predates the item's first price: use that first price.
                        price = first;
                        hasPrice = true;
                        isFallback = true;
                    }

                    if (!hasPrice)
                        itemIssue = "The company item has no price yet";
                    else
                    {
                        newPrice = price!.NewPrice;
                        historyId = price.CompanyItemPriceHistoryId;
                        effectiveDate = DateOnly.FromDateTime(price.EffectivityDate);
                    }
                }
            }

            var uoms = item.Uoms.Select(u => (u.ItemsUomId, u.UomName, u.ConversionToBase, u.IsActive))
                .Concat((extraUoms ?? Array.Empty<VirtualUom>()).Where(v => v.SubdItemId == item.SubdItemId)
                    .Select(v => (v.ItemsUomId, v.UomName, ConversionToBase: (decimal?)v.ConversionToBase, IsActive: true)));
            foreach (var u in uoms)
            {
                var conv = u.ConversionToBase ?? 0m;

                // Free items only need a UOM that belongs to them and is active; no conversion required.
                var issue = !u.IsActive ? "UOM is inactive"
                          : isFree ? null
                          : itemIssue ?? (conv <= 0m ? "UOM has no conversion" : null);

                result[u.ItemsUomId] = new UomPriceInfo(
                    u.ItemsUomId, item.SubdItemId, item.SubdItemCode, u.UomName,
                    conv,
                    issue is null && !isFree ? newPrice : (isFree && issue is null ? 0m : null),
                    issue is null && !isFree ? historyId : null,
                    issue,
                    IsFree: isFree && issue is null,
                    IsFallbackPrice: issue is null && !isFree && isFallback,
                    PriceEffectiveDate: issue is null && !isFree ? effectiveDate : null);
            }
        }

        return result;
    }
}