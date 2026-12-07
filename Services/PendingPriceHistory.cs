namespace STTproject.Services;

// One CompanyItemPriceHistory row, as far as the Map items list needs it.
public sealed record PriceHistoryRow(
    int CompanyItemPriceHistoryId,
    int CompanyItemId,
    DateTime EffectivityDate,
    decimal PriceIncreaseAmount,
    DateTime? AppliedDate);

// What the Map items list shows from an item's price history.
public sealed record PriceHistoryPick(DateTime? EffectivityDate, decimal? PriceIncreaseAmount, DateTime? RecentAppliedDate);

// Picks, per company item, the price-history values the Map items list shows.
public static class PendingPriceHistory
{
    // Rows already filtered in SQL to: AppliedDate IS NULL OR AppliedDate &gt;= cutoff.
    public static Dictionary<int, PriceHistoryPick> Pick(IEnumerable<PriceHistoryRow> rows)
    {
        var result = new Dictionary<int, PriceHistoryPick>();

        foreach (var item in rows.GroupBy(r => r.CompanyItemId))
        {
            var pending = item
                .Where(r => r.AppliedDate is null)
                .OrderByDescending(r => r.EffectivityDate)
                .ThenByDescending(r => r.CompanyItemPriceHistoryId)
                .FirstOrDefault();

            var recentApplied = item
                .Where(r => r.AppliedDate is not null)
                .Max(r => r.AppliedDate);

            result[item.Key] = new PriceHistoryPick(pending?.EffectivityDate, pending?.PriceIncreaseAmount, recentApplied);
        }

        return result;
    }
}
