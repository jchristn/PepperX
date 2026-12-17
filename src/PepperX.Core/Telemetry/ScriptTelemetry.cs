namespace PepperX.Core.Telemetry
{
    using System;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Lua script instruments, on <see cref="PepperXTelemetry.Meter"/>:
    /// <list type="bullet">
    /// <item><c>pepperx.script.runs</c> ({run}, counter) and <c>pepperx.script.duration</c> (s, histogram), tagged
    /// <c>pepperx.outcome</c>: completed, error, time_limit, memory_limit, command_limit, killed, disconnected, busy, failed</item>
    /// <item><c>pepperx.script.commands</c> ({command}, counter): commands that scripts called</item>
    /// <item><c>pepperx.script.wait.duration</c> (s, histogram): from the call to the start of the script, while it waits for a slot and
    /// for its container or keys</item>
    /// <item><c>pepperx.script.retries</c> ({retry}, counter): runs repeated after a conflict (Durable)</item>
    /// <item><c>pepperx.script.cache.lookups</c> ({lookup}, counter; <c>pepperx.outcome</c>: hit, stored, miss)</item>
    /// <item><c>pepperx.script.compile.duration</c> (s, histogram)</item>
    /// </list>
    /// Each run has one <c>script.execute</c> span. No instrument or span holds script text, keys, or arguments; spans name a script by
    /// its SHA-1. Safe from any thread.
    /// </summary>
    public static class ScriptTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Span name of one script.
        /// </summary>
        public const string SpanName = "script.execute";

        /// <summary>
        /// Lookup outcome: the compiled script was in this process.
        /// </summary>
        public const string LookupHit = "hit";

        /// <summary>
        /// Lookup outcome: the source came from the script store, or from the caller.
        /// </summary>
        public const string LookupStored = "stored";

        /// <summary>
        /// Lookup outcome: the script is not known (<c>NOSCRIPT</c>).
        /// </summary>
        public const string LookupMiss = "miss";

        #endregion

        #region Private-Members

        private const string _TagOutcome = "pepperx.outcome";

        private static readonly Counter<long> _Runs = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.script.runs", "{run}", "Lua scripts run, by outcome.");
        private static readonly Histogram<double> _Duration = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.script.duration", "s", "Duration of Lua scripts with their waits, by outcome.", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Counter<long> _Commands = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.script.commands", "{command}", "Commands that Lua scripts called.");
        private static readonly Histogram<double> _Wait = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.script.wait.duration", "s", "Time that Lua scripts waited before they started.", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Counter<long> _Retries = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.script.retries", "{retry}", "Lua scripts run again after a conflict (Durable).");
        private static readonly Counter<long> _Lookups = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.script.cache.lookups", "{lookup}", "Lookups of compiled Lua scripts, by outcome.");
        private static readonly Histogram<double> _Compile = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.script.compile.duration", "s", "Time to compile Lua scripts.", tags: null, advice: PepperXTelemetry.SecondsAdvice);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a run.
        /// </summary>
        /// <param name="outcome">Outcome.</param>
        /// <param name="elapsed">Time from the call to the reply.</param>
        /// <param name="waited">Time before the script started, or null when it never did.</param>
        /// <param name="commands">Commands that it called.</param>
        /// <param name="attempts">How often it ran.</param>
        public static void RecordRun(string outcome, TimeSpan elapsed, TimeSpan? waited, long commands, int attempts)
        {
            TagList tags = new TagList { { _TagOutcome, outcome } };
            _Runs.Add(1, tags);
            _Duration.Record(elapsed.TotalSeconds, tags);
            if (waited.HasValue) _Wait.Record(waited.Value.TotalSeconds);
            if (commands > 0) _Commands.Add(commands);
            if (attempts > 1) _Retries.Add(attempts - 1);
        }

        /// <summary>
        /// Record a lookup of a compiled script.
        /// </summary>
        /// <param name="outcome">Outcome.</param>
        public static void RecordLookup(string outcome)
        {
            _Lookups.Add(1, new TagList { { _TagOutcome, outcome } });
        }

        /// <summary>
        /// Record a compilation.
        /// </summary>
        /// <param name="elapsed">Time taken.</param>
        public static void RecordCompile(TimeSpan elapsed)
        {
            _Compile.Record(elapsed.TotalSeconds);
        }

        #endregion
    }
}
