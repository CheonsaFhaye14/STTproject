using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace STTproject.Services.Diagnostics
{
    /// <summary>
    /// Counts database commands and SQL time per page visit, for performance measurement.
    ///
    /// Blazor Server keeps one long-lived circuit per browser tab, so an HTTP request id doesn't cover interactive queries.
    /// Instead each page visit gets its own <see cref="PageVisit"/>, and each load runs inside
    /// <c>using (visit.Measure("Step"))</c>. That sets an <see cref="AsyncLocal{T}"/> scope which flows into every awaited
    /// call, so <see cref="QueryCountingInterceptor"/> can add each command to the right visit and step. Nothing is reset:
    /// components loading at the same time each count into their own scope, and late queries of an old page still count
    /// toward the old visit. Commands outside any scope are counted as unattributed.
    ///
    /// Only durations and command text are recorded, never parameter values.
    /// </summary>
    public sealed class QueryCounter
    {
        /// <summary>Visits older than this are removed even if never closed, so memory can't grow without bound.</summary>
        public static readonly TimeSpan MaxVisitAge = TimeSpan.FromMinutes(10);

        private static readonly AsyncLocal<MeasureScope?> current = new();

        private readonly ConcurrentDictionary<Guid, PageVisit> visits = new();
        private readonly ILogger<QueryCounter> logger;
        private readonly Func<DateTime> utcNow;
        private long unattributedCount;

        public QueryCounter(ILogger<QueryCounter> logger) : this(logger, () => DateTime.UtcNow) { }

        internal QueryCounter(ILogger<QueryCounter> logger, Func<DateTime> utcNow)
        {
            this.logger = logger;
            this.utcNow = utcNow;
        }

        /// <summary>Open visits (for tests and diagnostics).</summary>
        public int OpenVisitCount => visits.Count;

        public long UnattributedCount => Interlocked.Read(ref unattributedCount);

        /// <summary>The innermost measure scope of the current async flow, or null.</summary>
        internal static MeasureScope? Current
        {
            get => current.Value;
            set => current.Value = value;
        }

        /// <summary>Starts a page visit. <paramref name="circuitId"/> is null while prerendering.</summary>
        public PageVisit StartVisit(string page, string? circuitId)
        {
            SweepExpired();
            var visit = new PageVisit(this, page, circuitId, utcNow());
            visits[visit.Id] = visit;
            return visit;
        }

        /// <summary>Called by the interceptor for every finished (or failed) command.</summary>
        public void Record(TimeSpan duration, string commandText, bool failed = false)
        {
            var scope = Current;
            if (scope is null)
            {
                Interlocked.Increment(ref unattributedCount);
                logger.LogDebug("Perf unattributed SQL {DurationMs} ms", (long)duration.TotalMilliseconds);
            }
            else
            {
                scope.Visit.Add(duration);
                for (var s = scope; s is not null; s = s.Parent)
                {
                    s.Add(duration);
                }
            }

            if (duration >= QueryCountingInterceptor.SlowThreshold || failed)
            {
                logger.LogWarning("Perf {Kind} SQL {DurationMs} ms [{Page}/{Step} visit {VisitId}]: {CommandText}",
                    failed ? "failed" : "slow",
                    (long)duration.TotalMilliseconds,
                    scope?.Visit.Page ?? "-", scope?.Step ?? "-", scope?.Visit.ShortId ?? "-",
                    commandText);
            }
        }

        internal void LogStep(MeasureScope scope, TimeSpan elapsed)
        {
            var v = scope.Visit;
            logger.LogInformation(
                "Perf {Page} [{Phase}] {Step}: {ElapsedMs} ms, {Queries} queries, {SqlMs} ms SQL | visit so far: {VisitQueries} queries, {VisitSqlMs} ms SQL, {SinceStartMs} ms since start [visit {VisitId} circuit {Circuit}]",
                v.Page, v.Phase, scope.Step, (long)elapsed.TotalMilliseconds, scope.Queries, scope.SqlMilliseconds,
                v.Queries, v.SqlMilliseconds, v.ElapsedMilliseconds, v.ShortId, v.ShortCircuit);
        }

        internal void LogMark(PageVisit v, string name)
        {
            logger.LogInformation(
                "Perf {Page} [{Phase}] {Mark} at {SinceStartMs} ms | visit so far: {VisitQueries} queries, {VisitSqlMs} ms SQL [visit {VisitId} circuit {Circuit}]",
                v.Page, v.Phase, name, v.ElapsedMilliseconds, v.Queries, v.SqlMilliseconds, v.ShortId, v.ShortCircuit);
        }

        /// <summary>Removes a visit once it's closed and none of its loads are still running.</summary>
        internal void TryRemove(PageVisit v)
        {
            if (!v.IsClosed || v.ActiveScopes > 0) return;
            if (!visits.TryRemove(v.Id, out _)) return;

            logger.LogInformation(
                "Perf {Page} [{Phase}] closed after {SinceStartMs} ms: {VisitQueries} queries, {VisitSqlMs} ms SQL [visit {VisitId} circuit {Circuit}]",
                v.Page, v.Phase, v.ElapsedMilliseconds, v.Queries, v.SqlMilliseconds, v.ShortId, v.ShortCircuit);
        }

        internal void SweepExpired()
        {
            var cutoff = utcNow() - MaxVisitAge;
            foreach (var (id, v) in visits)
            {
                if (v.StartedUtc >= cutoff) continue;
                if (visits.TryRemove(id, out _))
                {
                    logger.LogInformation(
                        "Perf {Page} [{Phase}] expired without closing ({ActiveScopes} loads still open): {VisitQueries} queries, {VisitSqlMs} ms SQL [visit {VisitId}]",
                        v.Page, v.Phase, v.ActiveScopes, v.Queries, v.SqlMilliseconds, v.ShortId);
                }
            }
        }
    }

    /// <summary>One visit of one page. Dispose (or <see cref="Close"/>) when the page is left.</summary>
    public sealed class PageVisit : IDisposable
    {
        private readonly QueryCounter owner;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long queries;
        private long sqlTicks;
        private int activeScopes;
        private int closed;

        internal PageVisit(QueryCounter owner, string page, string? circuitId, DateTime startedUtc)
        {
            this.owner = owner;
            Page = page;
            CircuitId = circuitId;
            StartedUtc = startedUtc;
        }

        public Guid Id { get; } = Guid.NewGuid();
        public string Page { get; }
        public string? CircuitId { get; }
        public DateTime StartedUtc { get; }

        /// <summary>"prerender" before the live connection exists, otherwise "interactive".</summary>
        public string Phase => CircuitId is null ? "prerender" : "interactive";

        public string ShortId => Id.ToString("N")[..8];
        public string ShortCircuit => CircuitId is null ? "-" : CircuitId.Length <= 8 ? CircuitId : CircuitId[..8];

        public long Queries => Interlocked.Read(ref queries);
        public long SqlMilliseconds => Interlocked.Read(ref sqlTicks) / TimeSpan.TicksPerMillisecond;
        public long ElapsedMilliseconds => clock.ElapsedMilliseconds;
        public int ActiveScopes => Volatile.Read(ref activeScopes);
        public bool IsClosed => Volatile.Read(ref closed) == 1;

        internal void Add(TimeSpan duration)
        {
            Interlocked.Increment(ref queries);
            Interlocked.Add(ref sqlTicks, duration.Ticks);
        }

        /// <summary>
        /// Starts a measured step. Everything awaited inside the using block, including materializing EF queries
        /// (ToListAsync, SumAsync…), counts toward this step and visit.
        /// </summary>
        public MeasureScope Measure(string step)
        {
            Interlocked.Increment(ref activeScopes);
            return new MeasureScope(this, step, QueryCounter.Current);
        }

        /// <summary>Runs <paramref name="work"/> as its own measured step (safe to run several at once with Task.WhenAll).
        /// Call it through the <see cref="PageVisitExtensions.TimeAsync{T}"/> extension, which also accepts a null visit.</summary>
        internal async Task<T> RunMeasuredAsync<T>(string step, Func<Task<T>> work)
        {
            using var _ = Measure(step);
            return await work();
        }

        internal async Task RunMeasuredAsync(string step, Func<Task> work)
        {
            using var _ = Measure(step);
            await work();
        }

        /// <summary>Logs a milestone such as the first interactive render.</summary>
        public void Mark(string name) => owner.LogMark(this, name);

        public void Close()
        {
            if (Interlocked.Exchange(ref closed, 1) == 1) return;
            owner.TryRemove(this);
        }

        public void Dispose() => Close();

        internal void ScopeEnded(MeasureScope scope, TimeSpan elapsed)
        {
            owner.LogStep(scope, elapsed);
            Interlocked.Decrement(ref activeScopes);
            owner.TryRemove(this);
        }
    }

    /// <summary>A measured step. Sets itself as the current scope until disposed.</summary>
    public sealed class MeasureScope : IDisposable
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long queries;
        private long sqlTicks;
        private int disposed;

        internal MeasureScope(PageVisit visit, string step, MeasureScope? parent)
        {
            Visit = visit;
            Step = step;
            // Only nest inside a parent from the same visit; a stray scope from another page isn't inherited.
            Parent = parent?.Visit == visit ? parent : null;
            QueryCounter.Current = this;
        }

        public PageVisit Visit { get; }
        public string Step { get; }
        public MeasureScope? Parent { get; }

        public long Queries => Interlocked.Read(ref queries);
        public long SqlMilliseconds => Interlocked.Read(ref sqlTicks) / TimeSpan.TicksPerMillisecond;

        internal void Add(TimeSpan duration)
        {
            Interlocked.Increment(ref queries);
            Interlocked.Add(ref sqlTicks, duration.Ticks);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 1) return;
            clock.Stop();
            if (ReferenceEquals(QueryCounter.Current, this))
            {
                QueryCounter.Current = Parent;
            }
            Visit.ScopeEnded(this, clock.Elapsed);
        }
    }

    public static class PageVisitExtensions
    {
        /// <summary>Runs <paramref name="work"/> as its own measured step, or just runs it when there's no visit.</summary>
        public static Task<T> TimeAsync<T>(this PageVisit? visit, string step, Func<Task<T>> work) =>
            visit is null ? work() : visit.RunMeasuredAsync(step, work);

        public static Task TimeAsync(this PageVisit? visit, string step, Func<Task> work) =>
            visit is null ? work() : visit.RunMeasuredAsync(step, work);
    }
}
