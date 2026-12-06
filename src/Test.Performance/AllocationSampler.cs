namespace Test.Performance
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.Tracing;
    using System.Linq;

    /// <summary>
    /// Samples allocations by type during a measured window (the runtime's <c>GCAllocationTick</c> event, one per
    /// roughly 100 KB allocated), so the allocating types on the hot path can be found without an external profiler.
    /// Enabled with <c>PEPPERX_PERF_ALLOC_TYPES=1</c>.
    /// </summary>
    public sealed class AllocationSampler : EventListener
    {
        #region Public-Members

        /// <summary>True when sampling is requested by the environment.</summary>
        public static bool Requested
        {
            get
            {
                return Environment.GetEnvironmentVariable("PEPPERX_PERF_ALLOC_TYPES") == "1";
            }
        }

        #endregion

        #region Private-Members

        private const int _GcKeyword = 0x1;
        private readonly ConcurrentDictionary<string, long> _Bytes = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private volatile bool _Active = false;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start counting.
        /// </summary>
        public void Start()
        {
            _Bytes.Clear();
            _Active = true;
        }

        /// <summary>
        /// Stop counting and print the top allocating types.
        /// </summary>
        /// <param name="label">Label for the report.</param>
        /// <param name="operations">Operations in the window, for a per-operation estimate.</param>
        public void StopAndReport(string label, long operations)
        {
            _Active = false;
            long total = _Bytes.Values.Sum();
            Console.WriteLine("  allocation sample for " + label + " (sampled bytes, about " + (operations > 0 ? (total / (double)operations).ToString("F0") : "?") + " B/op):");
            foreach (KeyValuePair<string, long> kv in _Bytes.OrderByDescending(k => k.Value).Take(30))
            {
                Console.WriteLine("    " + kv.Value.ToString("N0").PadLeft(16) + "  " + (operations > 0 ? (kv.Value / (double)operations).ToString("F1").PadLeft(8) : "") + "  " + kv.Key);
            }
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "Microsoft-Windows-DotNETRuntime")
            {
                EnableEvents(eventSource, EventLevel.Verbose, (EventKeywords)_GcKeyword);
            }
        }

        /// <inheritdoc/>
        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (!_Active || eventData.EventName == null || !eventData.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal)) return;
            if (eventData.Payload == null || eventData.PayloadNames == null) return;
            string type = "?";
            long amount = 0;
            for (int i = 0; i < eventData.PayloadNames.Count; i++)
            {
                string name = eventData.PayloadNames[i];
                if (name == "TypeName") type = eventData.Payload[i]?.ToString() ?? "?";
                else if (name == "AllocationAmount64") amount = Convert.ToInt64(eventData.Payload[i]);
                else if (name == "AllocationAmount" && amount == 0) amount = Convert.ToInt64(eventData.Payload[i]);
            }
            _Bytes.AddOrUpdate(type, amount, (_, v) => v + amount);
        }

        #endregion
    }
}
