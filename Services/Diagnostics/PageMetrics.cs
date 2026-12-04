using Microsoft.AspNetCore.Components.Server.Circuits;

namespace STTproject.Services.Diagnostics
{
    /// <summary>
    /// What pages inject to start a measured visit. Scoped, so it knows the current circuit (none while prerendering).
    /// </summary>
    public sealed class PageMetrics
    {
        private readonly QueryCounter counter;

        public PageMetrics(QueryCounter counter)
        {
            this.counter = counter;
        }

        /// <summary>Set by <see cref="CircuitIdHandler"/> when the live connection opens.</summary>
        internal string? CircuitId { get; set; }

        public PageVisit StartVisit(string page) => counter.StartVisit(page, CircuitId);
    }

    /// <summary>Tells <see cref="PageMetrics"/> the circuit id, so logs from the same browser tab can be grouped.</summary>
    public sealed class CircuitIdHandler : CircuitHandler
    {
        private readonly PageMetrics metrics;

        public CircuitIdHandler(PageMetrics metrics)
        {
            this.metrics = metrics;
        }

        public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
        {
            metrics.CircuitId = circuit.Id;
            return Task.CompletedTask;
        }
    }
}
