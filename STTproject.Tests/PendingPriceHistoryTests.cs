using STTproject.Services;

namespace STTproject.Tests
{
    /// <summary>Selection rules for the Map items price-history columns (perf step 2b).</summary>
    public class PendingPriceHistoryTests
    {
        private static readonly DateTime Jan10 = new(2027, 1, 10);
        private static readonly DateTime Feb01 = new(2027, 2, 1);
        private static readonly DateTime Dec01 = new(2026, 12, 1, 9, 30, 0);
        private static readonly DateTime Dec03 = new(2026, 12, 3, 14, 0, 0);

        private static PriceHistoryRow Pending(int id, int item, DateTime effective, decimal amount) => new(id, item, effective, amount, null);
        private static PriceHistoryRow Applied(int id, int item, DateTime applied) => new(id, item, applied.Date, 1m, applied);

        [Fact]
        public void Item_without_price_history_gets_no_entry()
        {
            var picks = PendingPriceHistory.Pick(new[] { Pending(1, 100, Jan10, 5m) });

            Assert.False(picks.ContainsKey(200));
        }

        [Fact]
        public void No_rows_at_all_gives_no_entries()
        {
            Assert.Empty(PendingPriceHistory.Pick(Array.Empty<PriceHistoryRow>()));
        }

        [Fact]
        public void Only_applied_rows_give_the_latest_applied_date_and_no_pending_increase()
        {
            var pick = PendingPriceHistory.Pick(new[] { Applied(1, 100, Dec01), Applied(2, 100, Dec03) })[100];

            Assert.Null(pick.EffectivityDate);
            Assert.Null(pick.PriceIncreaseAmount);
            Assert.Equal(Dec03, pick.RecentAppliedDate);
        }

        [Fact]
        public void Only_one_unapplied_row_gives_its_date_and_amount()
        {
            var pick = PendingPriceHistory.Pick(new[] { Pending(1, 100, Jan10, 12.5m) })[100];

            Assert.Equal(Jan10, pick.EffectivityDate);
            Assert.Equal(12.5m, pick.PriceIncreaseAmount);
            Assert.Null(pick.RecentAppliedDate);
        }

        [Fact]
        public void Multiple_pending_increases_take_the_latest_effectivity_date_and_that_rows_amount()
        {
            // Inserted in a different order than their dates, so the result can't depend on row order.
            var pick = PendingPriceHistory.Pick(new[]
            {
                Pending(1, 100, Feb01, 9m),
                Pending(2, 100, Jan10, 4m),
            })[100];

            Assert.Equal(Feb01, pick.EffectivityDate);
            Assert.Equal(9m, pick.PriceIncreaseAmount);
        }

        [Fact]
        public void Equal_latest_effectivity_dates_take_the_newest_row_so_date_and_amount_match()
        {
            var pick = PendingPriceHistory.Pick(new[]
            {
                Pending(7, 100, Jan10, 3m),
                Pending(9, 100, Jan10, 8m),   // newest row
                Pending(8, 100, Jan10, 5m),
            })[100];

            Assert.Equal(Jan10, pick.EffectivityDate);
            Assert.Equal(8m, pick.PriceIncreaseAmount);
        }

        [Fact]
        public void Pending_and_recently_applied_rows_are_picked_independently()
        {
            var pick = PendingPriceHistory.Pick(new[]
            {
                Applied(1, 100, Dec01),
                Pending(2, 100, Jan10, 6m),
                Applied(3, 100, Dec03),
            })[100];

            Assert.Equal(Jan10, pick.EffectivityDate);
            Assert.Equal(6m, pick.PriceIncreaseAmount);
            Assert.Equal(Dec03, pick.RecentAppliedDate);
        }

        [Fact]
        public void Items_are_kept_separate()
        {
            var picks = PendingPriceHistory.Pick(new[]
            {
                Pending(1, 100, Jan10, 1m),
                Pending(2, 200, Feb01, 2m),
                Applied(3, 300, Dec01),
            });

            Assert.Equal(1m, picks[100].PriceIncreaseAmount);
            Assert.Equal(2m, picks[200].PriceIncreaseAmount);
            Assert.Null(picks[300].PriceIncreaseAmount);
            Assert.Equal(Dec01, picks[300].RecentAppliedDate);
        }
    }
}
