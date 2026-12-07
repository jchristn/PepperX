namespace PepperX.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Threading;

    /// <summary>
    /// Query Engine instruments (M15, D32), on <see cref="PepperXTelemetry.Meter"/>:
    /// <list type="bullet">
    /// <item><c>pepperx.search.queries</c> ({query}, counter) and <c>pepperx.search.query.duration</c> (s, histogram),
    /// tagged <c>pepperx.command</c> (lower-case: <c>ft.search</c>, <c>ft.aggregate</c>, <c>ft.cursor</c>,
    /// <c>ft.profile</c>, <c>ft.hybrid</c>) and <c>pepperx.status</c> (ok, error): every query on every protocol, in
    /// both modes</item>
    /// <item><c>pepperx.search.indexing</c> ({document}, counter; <c>pepperx.status</c>: ok, or error for a document
    /// the index refused): documents added to or updated in an index by the write path, background scans, and (Durable)
    /// the replay of other nodes' changes, so each node counts the indexing work it did</item>
    /// <item><c>pepperx.search.indexes</c> ({index}, gauge): indexes held by the registered Memory stores plus the
    /// cluster-wide Durable count last published with <see cref="SetDurableIndexCount"/></item>
    /// </list>
    /// Safe from any thread.
    /// </summary>
    public static class SearchTelemetry
    {
        #region Public-Members

        /// <summary>
        /// <c>pepperx.command</c> value of <c>FT.SEARCH</c>.
        /// </summary>
        public const string CommandSearch = "ft.search";

        /// <summary>
        /// <c>pepperx.command</c> value of <c>FT.AGGREGATE</c>.
        /// </summary>
        public const string CommandAggregate = "ft.aggregate";

        /// <summary>
        /// <c>pepperx.command</c> value of <c>FT.CURSOR READ</c>.
        /// </summary>
        public const string CommandCursor = "ft.cursor";

        /// <summary>
        /// <c>pepperx.command</c> value of <c>FT.PROFILE</c>.
        /// </summary>
        public const string CommandProfile = "ft.profile";

        /// <summary>
        /// <c>pepperx.command</c> value of <c>FT.HYBRID</c>.
        /// </summary>
        public const string CommandHybrid = "ft.hybrid";

        #endregion

        #region Private-Members

        private const string TagCommand = "pepperx.command";
        private const string TagStatus = "pepperx.status";

        private static long _DurableIndexes = 0;

        private static readonly Counter<long> _Queries = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.search.queries", "{query}", "Query Engine queries, by command and status.");
        private static readonly Histogram<double> _Duration = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.search.query.duration", "s", "Duration of Query Engine queries, by command and status.", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Counter<long> _Indexing = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.search.indexing", "{document}", "Documents indexed (added or updated in a search index), by status.");

        #endregion

        #region Constructors-and-Factories

        static SearchTelemetry()
        {
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.search.indexes", ObserveIndexes, "{index}", "Search indexes (Memory stores on this node plus the Durable cluster-wide count).");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create the instruments now (a server calls this at start so the gauge is published before the first query).
        /// </summary>
        public static void Initialize()
        {
            // The static constructor does the work.
        }

        /// <summary>
        /// Whether anything collects the query instruments (lets a caller skip the timestamp).
        /// </summary>
        /// <returns>True when enabled.</returns>
        public static bool QueriesEnabled()
        {
            return _Queries.Enabled || _Duration.Enabled;
        }

        /// <summary>
        /// Record a completed query.
        /// </summary>
        /// <param name="command">One of the <c>Command*</c> constants.</param>
        /// <param name="startTimestamp"><see cref="Stopwatch.GetTimestamp"/> when the query started.</param>
        /// <param name="ok">False when the query failed.</param>
        public static void RecordQuery(string command, long startTimestamp, bool ok)
        {
            if (!_Queries.Enabled && !_Duration.Enabled) return;
            TagList tags = new TagList
            {
                { TagCommand, command },
                { TagStatus, ok ? "ok" : "error" }
            };
            _Duration.Record(Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds, tags);
            _Queries.Add(1, tags);
        }

        /// <summary>
        /// Count one document applied to an index.
        /// </summary>
        /// <param name="ok">False when the index refused the document (an indexing failure).</param>
        public static void RecordIndexed(bool ok)
        {
            if (!_Indexing.Enabled) return;
            _Indexing.Add(1, new KeyValuePair<string, object?>(TagStatus, ok ? "ok" : "error"));
        }

        /// <summary>
        /// Publish the Durable cluster-wide index count (the statistics route and the telemetry refresher set it).
        /// </summary>
        /// <param name="count">Indexes.</param>
        public static void SetDurableIndexCount(long count)
        {
            Interlocked.Exchange(ref _DurableIndexes, count < 0 ? 0 : count);
        }

        #endregion

        #region Private-Methods

        private static long ObserveIndexes()
        {
            long total = Interlocked.Read(ref _DurableIndexes);
            try
            {
                total += MemoryTelemetry.SearchIndexCount();
            }
            catch (Exception)
            {
                // A gauge callback runs on the collection thread and must never throw.
            }
            return total;
        }

        #endregion
    }
}
