using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace STTproject.Services.Diagnostics
{
    /// <summary>
    /// Reports every database command's duration to <see cref="QueryCounter"/>, and logs commands slower than
    /// <see cref="SlowThreshold"/> with their SQL text. Parameter values are never read or logged
    /// (EnableSensitiveDataLogging stays off).
    ///
    /// A query's time is execution (until the first row is ready, which is where a large GROUP BY/SUM spends all its time)
    /// plus reading the rows (materialization). EF reports these separately: ReaderExecuted gives the execution time,
    /// and DataReaderDisposing gives only the reading time, so the execution time is kept per command until the reader
    /// is disposed and the two are recorded together as one query. Scalar and non-query commands are recorded when they finish.
    /// </summary>
    public sealed class QueryCountingInterceptor : DbCommandInterceptor
    {
        public static readonly TimeSpan SlowThreshold = TimeSpan.FromMilliseconds(300);

        private readonly QueryCounter counter;

        // Execution time of each open reader's command, until its reader is disposed. Weak keys: nothing is kept alive.
        private readonly ConditionalWeakTable<DbCommand, StrongBox<TimeSpan>> executeTimes = new();

        public QueryCountingInterceptor(QueryCounter counter)
        {
            this.counter = counter;
        }

        public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        {
            executeTimes.AddOrUpdate(command, new StrongBox<TimeSpan>(eventData.Duration));
            return result;
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            executeTimes.AddOrUpdate(command, new StrongBox<TimeSpan>(eventData.Duration));
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult DataReaderDisposing(DbCommand command, DataReaderDisposingEventData eventData, InterceptionResult result)
        {
            var execute = executeTimes.TryGetValue(command, out var box) ? box.Value : TimeSpan.Zero;
            executeTimes.Remove(command);
            counter.Record(execute + eventData.Duration, command.CommandText);
            return result;
        }

        public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
        {
            counter.Record(eventData.Duration, command.CommandText);
            return result;
        }

        public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
        {
            counter.Record(eventData.Duration, command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
        {
            counter.Record(eventData.Duration, command.CommandText);
            return result;
        }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            counter.Record(eventData.Duration, command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override void CommandFailed(DbCommand command, CommandErrorEventData eventData)
        {
            counter.Record(eventData.Duration, command.CommandText, failed: true);
        }

        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            counter.Record(eventData.Duration, command.CommandText, failed: true);
            return Task.CompletedTask;
        }
    }
}
