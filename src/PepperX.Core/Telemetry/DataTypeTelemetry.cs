namespace PepperX.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Threading;
    using PepperX.Core.Enums;
    using PepperX.Core.Services;

    /// <summary>
    /// Data-type instruments (M15-01), on <see cref="PepperXTelemetry.Meter"/>:
    /// <list type="bullet">
    /// <item><c>pepperx.datatype.operations</c> ({operation}, counter) and <c>pepperx.datatype.operation.duration</c>
    /// (s, histogram), tagged <c>pepperx.datatype.family</c> (string, hash, list, set, sortedset, geo, stream, json,
    /// ...), <c>pepperx.command</c> (lower-case Redis command), and <c>pepperx.status</c>: every data-type command on
    /// every protocol (RESP, REST <c>/command</c>, WebSockets, MCP), in both modes</item>
    /// <item><c>pepperx.keyspace.keys</c> ({key}, gauge; <c>pepperx.value_type</c>): keys by type, both modes</item>
    /// <item><c>pepperx.resp.transactions</c> ({transaction}, counter; <c>pepperx.outcome</c>: executed, watch_aborted,
    /// exec_aborted, discarded, error)</item>
    /// <item><c>pepperx.resp.pubsub.messages</c> ({message}, counter; <c>pepperx.pubsub.kind</c>: channel, pattern,
    /// shard) and <c>pepperx.resp.pubsub.subscribers</c> ({subscriber}, up-down counter; same tag)</item>
    /// <item><c>pepperx.resp.blocked_clients</c> ({client}, up-down counter)</item>
    /// <item><c>pepperx.snapshot.writes</c> ({snapshot}, observable counter; <c>pepperx.outcome</c>: written, skipped,
    /// superseded, failed), <c>pepperx.snapshot.lag_seconds</c> (s, gauge), <c>pepperx.snapshot.dirty</c> ({value},
    /// gauge): the Durable snapshot writers registered with <see cref="RegisterSnapshotWriter"/></item>
    /// <item><c>pepperx.server.mode</c> ({node}, gauge, always 1; <c>pepperx.mode</c>): lets a dashboard show the mode</item>
    /// </list>
    /// Spans (M15-03): <c>datatype.transaction</c> per Durable command transaction and <c>datatype.exec</c> per
    /// Durable MULTI/EXEC; <c>snapshot.pass</c> per snapshot pass that wrote something. Memory-mode commands get no
    /// span of their own (the protocol span covers them). Safe from any thread.
    /// </summary>
    public static class DataTypeTelemetry
    {
        #region Public-Members

        /// <summary>
        /// Span name of one Durable data-type command's PostgreSQL transaction.
        /// </summary>
        public const string TransactionSpanName = "datatype.transaction";

        /// <summary>
        /// Span name of one Durable MULTI/EXEC (or <c>/transaction</c>) PostgreSQL transaction.
        /// </summary>
        public const string ExecSpanName = "datatype.exec";

        /// <summary>
        /// Span name of a snapshot pass that wrote at least one snapshot.
        /// </summary>
        public const string SnapshotPassSpanName = "snapshot.pass";

        /// <summary>
        /// Transaction outcome: the commands ran.
        /// </summary>
        public const string OutcomeExecuted = "executed";

        /// <summary>
        /// Transaction outcome: a watched key changed and nothing ran.
        /// </summary>
        public const string OutcomeWatchAborted = "watch_aborted";

        /// <summary>
        /// Transaction outcome: a queued command did not parse (<c>EXECABORT</c>).
        /// </summary>
        public const string OutcomeExecAborted = "exec_aborted";

        /// <summary>
        /// Transaction outcome: <c>DISCARD</c>.
        /// </summary>
        public const string OutcomeDiscarded = "discarded";

        /// <summary>
        /// Transaction outcome: the transaction failed with an error.
        /// </summary>
        public const string OutcomeError = "error";

        #endregion

        #region Private-Members

        private const string TagFamily = "pepperx.datatype.family";
        private const string TagCommand = "pepperx.command";
        private const string TagStatus = "pepperx.status";
        private const string TagOutcome = "pepperx.outcome";
        private const string TagValueType = "pepperx.value_type";
        private const string TagPubSubKind = "pepperx.pubsub.kind";
        private const string TagMode = "pepperx.mode";

        private static readonly string[] _FamilyNames = BuildFamilyNames();
        private static readonly object _Sync = new object();
        private static readonly List<StructuredSnapshotWriter> _Writers = new List<StructuredSnapshotWriter>();
        private static readonly Dictionary<ServerModeEnum, int> _Modes = new Dictionary<ServerModeEnum, int>();
        private static Dictionary<string, long> _DurableKeysByType = new Dictionary<string, long>(StringComparer.Ordinal);

        private static readonly Counter<long> _Operations = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.datatype.operations", "{operation}", "Data-type commands, by family, command, and status.");
        private static readonly Histogram<double> _Duration = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.datatype.operation.duration", "s", "Duration of data-type commands, by family, command, and status.", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Counter<long> _Transactions = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.resp.transactions", "{transaction}", "Transactions (MULTI/EXEC and /transaction), by outcome.");
        private static readonly Counter<long> _PubSubMessages = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.resp.pubsub.messages", "{message}", "Pub/sub messages published, by kind (channel, pattern, shard).");
        private static readonly UpDownCounter<long> _PubSubSubscribers = PepperXTelemetry.Meter.CreateUpDownCounter<long>(
            "pepperx.resp.pubsub.subscribers", "{subscriber}", "Pub/sub subscriptions on this node, by kind.");
        private static readonly UpDownCounter<long> _BlockedClients = PepperXTelemetry.Meter.CreateUpDownCounter<long>(
            "pepperx.resp.blocked_clients", "{client}", "Clients blocked in BLPOP, BRPOP, BZPOPMIN, XREAD BLOCK, and the like.");

        #endregion

        #region Constructors-and-Factories

        static DataTypeTelemetry()
        {
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.keyspace.keys", ObserveKeys, "{key}", "Keys by value type (both modes).");
            PepperXTelemetry.Meter.CreateObservableCounter<long>("pepperx.snapshot.writes", ObserveSnapshotWrites, "{snapshot}", "Snapshot attempts of structured values (Durable), by outcome.");
            PepperXTelemetry.Meter.CreateObservableGauge<double>("pepperx.snapshot.lag_seconds", ObserveSnapshotLag, "s", "Age of the oldest structured value still waiting for its snapshot (Durable).");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.snapshot.dirty", ObserveSnapshotDirty, "{value}", "Structured values changed since their last snapshot and not yet written (Durable).");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.server.mode", ObserveMode, "{node}", "Always 1, tagged pepperx.mode (Durable or Memory), for dashboards.");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a completed data-type command. Allocation-free: the tag values are cached strings.
        /// </summary>
        /// <param name="family">Command family.</param>
        /// <param name="command">Lower-case command name.</param>
        /// <param name="seconds">Elapsed seconds.</param>
        /// <param name="ok">False when the command failed or replied an error.</param>
        public static void RecordOperation(DataTypeFamilyEnum family, string command, double seconds, bool ok)
        {
            if (!_Operations.Enabled && !_Duration.Enabled) return;
            TagList tags = new TagList
            {
                { TagFamily, FamilyName(family) },
                { TagCommand, command },
                { TagStatus, ok ? "ok" : "error" }
            };
            _Duration.Record(seconds, tags);
            _Operations.Add(1, tags);
        }

        /// <summary>
        /// Whether anything collects the operation instruments (lets a caller skip the timestamp).
        /// </summary>
        /// <returns>True when enabled.</returns>
        public static bool OperationsEnabled()
        {
            return _Operations.Enabled || _Duration.Enabled;
        }

        /// <summary>
        /// Count a transaction by outcome (one of the <c>Outcome*</c> constants).
        /// </summary>
        /// <param name="outcome">Outcome.</param>
        public static void RecordTransaction(string outcome)
        {
            _Transactions.Add(1, new TagList { { TagOutcome, outcome ?? OutcomeError } });
        }

        /// <summary>
        /// Count a published pub/sub message (M12 calls this from <c>PUBLISH</c> and <c>SPUBLISH</c>).
        /// </summary>
        /// <param name="kind">channel, pattern, or shard.</param>
        public static void RecordPubSubMessage(string kind)
        {
            _PubSubMessages.Add(1, new TagList { { TagPubSubKind, kind ?? "channel" } });
        }

        /// <summary>
        /// Track a pub/sub subscription opening (+1) or closing (-1).
        /// </summary>
        /// <param name="kind">channel, pattern, or shard.</param>
        /// <param name="delta">Change.</param>
        public static void PubSubSubscribersChanged(string kind, long delta)
        {
            if (delta != 0) _PubSubSubscribers.Add(delta, new TagList { { TagPubSubKind, kind ?? "channel" } });
        }

        /// <summary>
        /// Track a client entering (+1) or leaving (-1) a blocking command.
        /// </summary>
        /// <param name="delta">Change.</param>
        public static void BlockedClientsChanged(long delta)
        {
            if (delta != 0) _BlockedClients.Add(delta);
        }

        /// <summary>
        /// Report a snapshot writer's counters until <see cref="UnregisterSnapshotWriter"/>.
        /// </summary>
        /// <param name="writer">Writer.</param>
        public static void RegisterSnapshotWriter(StructuredSnapshotWriter writer)
        {
            if (writer == null) return;
            lock (_Sync)
            {
                if (!_Writers.Contains(writer)) _Writers.Add(writer);
            }
        }

        /// <summary>
        /// Stop reporting a snapshot writer.
        /// </summary>
        /// <param name="writer">Writer.</param>
        public static void UnregisterSnapshotWriter(StructuredSnapshotWriter writer)
        {
            if (writer == null) return;
            lock (_Sync)
            {
                _Writers.Remove(writer);
            }
        }

        /// <summary>
        /// Report a running server's mode on <c>pepperx.server.mode</c> (call <see cref="ServerStopped"/> on stop).
        /// </summary>
        /// <param name="mode">Mode.</param>
        public static void ServerStarted(ServerModeEnum mode)
        {
            lock (_Sync)
            {
                int count;
                _Modes.TryGetValue(mode, out count);
                _Modes[mode] = count + 1;
            }
        }

        /// <summary>
        /// Stop reporting a server's mode.
        /// </summary>
        /// <param name="mode">Mode.</param>
        public static void ServerStopped(ServerModeEnum mode)
        {
            lock (_Sync)
            {
                int count;
                if (!_Modes.TryGetValue(mode, out count)) return;
                if (count <= 1) _Modes.Remove(mode);
                else _Modes[mode] = count - 1;
            }
        }

        /// <summary>
        /// Publish the Durable key counts by type (the telemetry refresher and the statistics route set them).
        /// </summary>
        /// <param name="keysByType">Type name to key count.</param>
        public static void SetDurableKeysByType(Dictionary<string, long>? keysByType)
        {
            Dictionary<string, long> copy = keysByType == null ? new Dictionary<string, long>(StringComparer.Ordinal) : new Dictionary<string, long>(keysByType, StringComparer.Ordinal);
            Interlocked.Exchange(ref _DurableKeysByType, copy);
        }

        /// <summary>
        /// The lower-case attribute value of a family, from a cached table.
        /// </summary>
        /// <param name="family">Family.</param>
        /// <returns>For example <c>sortedset</c>.</returns>
        public static string FamilyName(DataTypeFamilyEnum family)
        {
            int index = (int)family;
            return index >= 0 && index < _FamilyNames.Length ? _FamilyNames[index] : family.ToString().ToLowerInvariant();
        }

        /// <summary>
        /// Start a Durable transaction span, or null when nothing listens.
        /// </summary>
        /// <param name="exec">True for MULTI/EXEC (<c>datatype.exec</c>), false for one command.</param>
        /// <param name="lockCount">Advisory locks the transaction takes.</param>
        /// <returns>The activity, or null.</returns>
        public static Activity? StartDurableTransaction(bool exec, int lockCount)
        {
            Activity? activity = PepperXTelemetry.StartActivity(exec ? ExecSpanName : TransactionSpanName);
            if (activity == null) return null;
            activity.SetTag("db.system", "postgresql");
            activity.SetTag("pepperx.locks", lockCount);
            return activity;
        }

        /// <summary>
        /// Record a snapshot pass that wrote something as a span over its run.
        /// </summary>
        /// <param name="startUtc">When the pass started.</param>
        /// <param name="elapsed">How long it ran.</param>
        /// <param name="written">Snapshots written.</param>
        /// <param name="pending">Values still dirty afterwards.</param>
        public static void RecordSnapshotPass(DateTime startUtc, TimeSpan elapsed, int written, int pending)
        {
            if (written <= 0) return;
            if (!PepperXTelemetry.ActivitySource.HasListeners()) return;
            Activity? activity = PepperXTelemetry.ActivitySource.StartActivity(SnapshotPassSpanName, ActivityKind.Internal, default(ActivityContext), null, null, new DateTimeOffset(startUtc, TimeSpan.Zero));
            if (activity == null) return;
            activity.SetTag("pepperx.snapshots_written", written);
            activity.SetTag("pepperx.snapshots_pending", pending);
            activity.SetEndTime(startUtc + elapsed);
            activity.Dispose();
        }

        #endregion

        #region Private-Methods

        private static string[] BuildFamilyNames()
        {
            Array values = Enum.GetValues(typeof(DataTypeFamilyEnum));
            int max = 0;
            foreach (object v in values) max = Math.Max(max, (int)v);
            string[] names = new string[max + 1];
            foreach (object v in values) names[(int)v] = v.ToString()!.ToLowerInvariant();
            return names;
        }

        private static List<StructuredSnapshotWriter> Writers()
        {
            lock (_Sync)
            {
                return new List<StructuredSnapshotWriter>(_Writers);
            }
        }

        private static IEnumerable<Measurement<long>> ObserveKeys()
        {
            Dictionary<string, long> totals = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, long> pair in Volatile.Read(ref _DurableKeysByType))
            {
                long current;
                totals.TryGetValue(pair.Key, out current);
                totals[pair.Key] = current + pair.Value;
            }

            try
            {
                foreach (KeyValuePair<string, long> pair in MemoryTelemetry.KeysByType())
                {
                    long current;
                    totals.TryGetValue(pair.Key, out current);
                    totals[pair.Key] = current + pair.Value;
                }
            }
            catch (Exception)
            {
                // A gauge callback runs on the collection thread and must never throw.
            }

            List<Measurement<long>> list = new List<Measurement<long>>();
            foreach (KeyValuePair<string, long> pair in totals)
            {
                list.Add(new Measurement<long>(pair.Value, new KeyValuePair<string, object?>(TagValueType, pair.Key)));
            }
            return list;
        }

        private static IEnumerable<Measurement<long>> ObserveSnapshotWrites()
        {
            List<Measurement<long>> list = new List<Measurement<long>>();
            List<StructuredSnapshotWriter> writers = Writers();
            if (writers.Count == 0) return list;
            long written = 0;
            long skipped = 0;
            long superseded = 0;
            long failed = 0;
            foreach (StructuredSnapshotWriter w in writers)
            {
                written += w.SnapshotsWritten;
                skipped += w.SnapshotsSkipped;
                superseded += w.SnapshotsSuperseded;
                failed += w.SnapshotsFailed;
            }
            list.Add(new Measurement<long>(written, new KeyValuePair<string, object?>(TagOutcome, "written")));
            list.Add(new Measurement<long>(skipped, new KeyValuePair<string, object?>(TagOutcome, "skipped")));
            list.Add(new Measurement<long>(superseded, new KeyValuePair<string, object?>(TagOutcome, "superseded")));
            list.Add(new Measurement<long>(failed, new KeyValuePair<string, object?>(TagOutcome, "failed")));
            return list;
        }

        private static IEnumerable<Measurement<double>> ObserveSnapshotLag()
        {
            List<Measurement<double>> list = new List<Measurement<double>>();
            List<StructuredSnapshotWriter> writers = Writers();
            if (writers.Count == 0) return list;
            double max = 0;
            foreach (StructuredSnapshotWriter w in writers) max = Math.Max(max, w.SnapshotLag.TotalSeconds);
            list.Add(new Measurement<double>(max));
            return list;
        }

        private static IEnumerable<Measurement<long>> ObserveSnapshotDirty()
        {
            List<Measurement<long>> list = new List<Measurement<long>>();
            List<StructuredSnapshotWriter> writers = Writers();
            if (writers.Count == 0) return list;
            long total = 0;
            foreach (StructuredSnapshotWriter w in writers) total += w.PendingCount;
            list.Add(new Measurement<long>(total));
            return list;
        }

        private static IEnumerable<Measurement<long>> ObserveMode()
        {
            List<Measurement<long>> list = new List<Measurement<long>>();
            lock (_Sync)
            {
                foreach (KeyValuePair<ServerModeEnum, int> pair in _Modes)
                {
                    list.Add(new Measurement<long>(1, new KeyValuePair<string, object?>(TagMode, pair.Key.ToString())));
                }
            }
            return list;
        }

        #endregion
    }
}
