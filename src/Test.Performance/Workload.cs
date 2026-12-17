namespace Test.Performance
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A named workload: setup, the per-call operation each worker repeats, optional background consumers, a
    /// correctness check, and cleanup. The same definition runs against PepperX and the reference Redis.
    /// </summary>
    public sealed class Workload
    {
        #region Public-Members

        /// <summary>Name, as in V020_PLAN.md M21-02.</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>One-line description.</summary>
        public string Description { get; set; } = String.Empty;

        /// <summary>Worker connections; zero uses the harness default.</summary>
        public int Connections { get; set; } = 0;

        /// <summary>
        /// Calls per second across all workers for a target (open loop, latency from the scheduled send); null uses the
        /// harness option <c>--rate</c>, whose default of zero is a closed loop.
        /// </summary>
        public Func<BenchTarget, double>? Rate { get; set; } = null;

        /// <summary>True when the workload also runs against the reference Redis.</summary>
        public bool RedisComparable { get; set; } = true;

        /// <summary>True when the workload applies only to Memory mode (and Redis).</summary>
        public bool MemoryOnly { get; set; } = false;

        /// <summary>
        /// True when the shared datasets (search documents, vector sets) must be dropped first, because the workload
        /// sizes itself from the server's memory use (cache-eviction) and leftovers differ in size between servers.
        /// </summary>
        public bool NeedsEmptyServer { get; set; } = false;

        /// <summary>True when the workload needs the PepperX REST API.</summary>
        public bool UsesRest { get; set; } = false;

        /// <summary>True when the workload needs the PepperX S3 endpoint with anonymous access.</summary>
        public bool UsesS3 { get; set; } = false;

        /// <summary>True when workers make no RESP connection of their own.</summary>
        public bool RestOnly { get; set; } = false;

        /// <summary>
        /// True when throughput and latency come from the consumers (<see cref="WorkloadContext.Delivered"/> and
        /// the consumer histograms), end to end, rather than from the workers' calls.
        /// </summary>
        public bool EndToEnd { get; set; } = false;

        /// <summary>Unit of the throughput figure, such as <c>ops</c> or <c>msgs</c>.</summary>
        public string Unit { get; set; } = "ops";

        /// <summary>Prepare data before the run.</summary>
        public Func<WorkloadContext, CancellationToken, Task>? SetupAsync { get; set; } = null;

        /// <summary>One call by one worker; returns the number of operations it completed.</summary>
        public Func<WorkloadContext, WorkerState, CancellationToken, Task<int>> OperationAsync { get; set; } = (c, w, t) => Task.FromResult(0);

        /// <summary>Background tasks (consumers, subscribers) started before the workers and stopped after them.</summary>
        public Func<WorkloadContext, CancellationToken, Task>? BackgroundAsync { get; set; } = null;

        /// <summary>Correctness check after the run; returns a failure message or null.</summary>
        public Func<WorkloadContext, CancellationToken, Task<string?>>? VerifyAsync { get; set; } = null;

        /// <summary>Remove the workload's data.</summary>
        public Func<WorkloadContext, CancellationToken, Task>? CleanupAsync { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a workload.
        /// </summary>
        public Workload()
        {
        }

        #endregion
    }
}
