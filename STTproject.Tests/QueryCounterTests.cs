using Microsoft.Extensions.Logging.Abstractions;
using STTproject.Services.Diagnostics;

namespace STTproject.Tests
{
    public class QueryCounterTests
    {
        private static QueryCounter NewCounter(Func<DateTime>? now = null) =>
            new(NullLogger<QueryCounter>.Instance, now ?? (() => DateTime.UtcNow));

        private static readonly TimeSpan Ms10 = TimeSpan.FromMilliseconds(10);

        [Fact]
        public void Command_outside_any_scope_is_unattributed()
        {
            var counter = NewCounter();
            var visit = counter.StartVisit("Home", "circuit1");

            counter.Record(Ms10, "SELECT 1");

            Assert.Equal(0, visit.Queries);
            Assert.Equal(1, counter.UnattributedCount);
        }

        [Fact]
        public async Task Concurrent_loads_count_into_their_own_visit_and_step()
        {
            var counter = NewCounter();
            var home = counter.StartVisit("Home", "c1");
            var admin = counter.StartVisit("Admin", "c2");

            async Task<int> Load(int commands)
            {
                for (var i = 0; i < commands; i++)
                {
                    await Task.Yield();
                    counter.Record(Ms10, "SELECT x");
                }
                return commands;
            }

            using (home.Measure("Home.Init"))
            {
                // Two pages' loads interleave; each command must land on its own visit.
                var a = Task.Run(() => admin.TimeAsync("Admin.Sales", () => Load(5)));
                var b = home.TimeAsync("Home.Recent", () => Load(3));
                var c = admin.TimeAsync("Admin.Records", () => Load(2));
                await Task.WhenAll(a, b, c);
                counter.Record(Ms10, "SELECT home-own");
            }

            Assert.Equal(4, home.Queries);   // 3 in Home.Recent + 1 directly in Home.Init
            Assert.Equal(7, admin.Queries);  // 5 + 2
            Assert.Equal(0, counter.UnattributedCount);
        }

        [Fact]
        public async Task Nested_step_counts_toward_parent_step_but_visit_once()
        {
            var counter = NewCounter();
            var visit = counter.StartVisit("Admin", "c1");
            MeasureScope outer;
            MeasureScope? inner = null;

            using (outer = visit.Measure("Outer"))
            {
                await visit.TimeAsync("Inner", async () =>
                {
                    inner = QueryCounter.Current;
                    await Task.Yield();
                    counter.Record(Ms10, "SELECT inner");
                });
                counter.Record(Ms10, "SELECT outer");
            }

            Assert.Equal(2, visit.Queries);
            Assert.Equal(2, outer.Queries);
            Assert.Equal(1, inner!.Queries);
        }

        [Fact]
        public async Task Scope_ends_restore_the_previous_scope()
        {
            var counter = NewCounter();
            var visit = counter.StartVisit("Home", null);

            using (visit.Measure("Outer"))
            {
                var outerScope = QueryCounter.Current;
                await visit.TimeAsync("Inner", () => Task.CompletedTask);
                Assert.Same(outerScope, QueryCounter.Current);
            }

            Assert.Null(QueryCounter.Current);
            Assert.Equal("prerender", visit.Phase);
        }

        [Fact]
        public void Closed_visit_is_removed_only_after_its_loads_finish()
        {
            var counter = NewCounter();
            var visit = counter.StartVisit("Home", "c1");

            var scope = visit.Measure("Slow load");
            visit.Close();
            Assert.Equal(1, counter.OpenVisitCount); // still loading

            counter.Record(Ms10, "SELECT late");      // a late query still counts toward the old visit
            scope.Dispose();

            Assert.Equal(0, counter.OpenVisitCount);
            Assert.Equal(1, visit.Queries);
        }

        [Fact]
        public void Closing_twice_or_disposing_a_scope_twice_is_harmless()
        {
            var counter = NewCounter();
            var visit = counter.StartVisit("Home", "c1");
            var scope = visit.Measure("Load");
            scope.Dispose();
            scope.Dispose();
            visit.Dispose();
            visit.Close();

            Assert.Equal(0, visit.ActiveScopes);
            Assert.Equal(0, counter.OpenVisitCount);
        }

        [Fact]
        public void Visits_never_closed_are_swept_after_max_age()
        {
            var now = new DateTime(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc);
            var counter = NewCounter(() => now);
            counter.StartVisit("Prerendered page that never closed", null);

            now += QueryCounter.MaxVisitAge - TimeSpan.FromSeconds(1);
            counter.StartVisit("Home", "c1");
            Assert.Equal(2, counter.OpenVisitCount);

            now += TimeSpan.FromSeconds(2);
            counter.StartVisit("Home", "c1");
            Assert.Equal(2, counter.OpenVisitCount); // the old one is gone
        }

        [Fact]
        public async Task Null_visit_just_runs_the_work()
        {
            PageVisit? visit = null;
            var result = await visit.TimeAsync("x", () => Task.FromResult(42));
            Assert.Equal(42, result);
        }
    }
}
