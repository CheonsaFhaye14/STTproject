namespace STTproject.Services;

/// <summary>One CompanyItemPriceHistory row, as far as the Map items list needs it.</summary>
public sealed record PriceHistoryRow(
    int CompanyItemPriceHistoryId,
    int CompanyItemId,
    DateTime EffectivityDate,
    decimal PriceIncreaseAmount,
    DateTime? AppliedDate);

/// <summary>What the Map items list shows from an item's price history.</summary>
public sealed record PriceHistoryPick(DateTime? EffectivityDate, decimal? PriceIncreaseAmount, DateTime? RecentAppliedDate);

/// <summary>
/// Picks, per company item, the price-history values the Map items list shows. The caller reads the relevant rows once
/// (pending, or applied on/after the recent cutoff) instead of looking them up three times per item.
///
/// Rules (same as the previous per-item subqueries):
/// - Pending increase = the unapplied row (AppliedDate null) with the latest EffectivityDate; its EffectivityDate and
///   PriceIncreaseAmount come from that same row.
/// - RecentAppliedDate = the latest AppliedDate among rows applied on/after the cutoff.
/// Equal latest EffectivityDates: the previous query had no tie-breaker (SQL Server could return either row, and the
/// date and amount came from separate lookups). Now the newest row (highest CompanyItemPriceHistoryId) wins, so the
/// date and amount always belong to one row.
/// </summary>
public static class PendingPriceHistory
{
    /// <param name="rows">Rows already filtered in SQL to: AppliedDate IS NULL OR AppliedDate &gt;= cutoff.
    /// Applied rows aren't re-checked against the cutoff here, so the database's own comparison decides.</param>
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
