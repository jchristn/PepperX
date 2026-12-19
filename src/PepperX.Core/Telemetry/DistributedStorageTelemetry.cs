namespace PepperX.Core.Telemetry
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Metrics of storage that is spread over storage nodes: where the time of a write goes, reads that needed another
    /// shard, repair, and whether data is safe. The storage nodes report their own disks on the <c>PepperX.StorageNode</c> meter.
    /// </summary>
    public static class DistributedStorageTelemetry
    {
        #region Private-Members

        private const string _Stage = "pepperx.stage";
        private const string _Reason = "pepperx.reason";
        private const string _Scheme = "pepperx.scheme";
        private const string _Kind = "pepperx.kind";
        private const string _Outcome = "pepperx.outcome";
        private const string _State = "pepperx.state";
        private const string _Zone = "pepperx.zone";

        private static readonly Histogram<double> _WriteStages = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.storage.write.stage.duration", "s", "Where the time of a distributed write goes, by stage (plan, encode, shards, finish).", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Counter<long> _Writes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.storage.writes", "{extent}", "Distributed writes, by scheme and outcome (full, degraded, refused).");
        private static readonly Counter<long> _WriteRetries = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.storage.write.retries", "{shard}", "Shards that were sent to another storage node, because the first one failed.");
        private static readonly Counter<long> _ReadFailovers = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.storage.read.failovers", "{shard}", "Shards that could not be read, so that another was, by reason (corrupt, missing, unavailable).");
        private static readonly Counter<long> _Hedges = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.storage.read.hedges", "{read}", "Reads that asked a second storage node because the first was slow, by outcome (first, second).");
        private static readonly Histogram<double> _Decodes = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.storage.read.decode.duration", "s", "Time to rebuild the missing chunks of one stripe for a reader.", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Counter<long> _Jobs = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.storage.jobs", "{job}", "Storage jobs that ended, by kind and outcome.");
        private static readonly Histogram<double> _JobExtents = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.storage.job.extent.duration", "s", "Time that a storage job spent on one extent, by kind and outcome.", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Counter<long> _JobBytes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.storage.job.bytes", "By", "Bytes of shards that storage jobs wrote.");
        private static StorageHealth? _Health = null;
        private static List<StorageZoneCapacity> _Zones = new List<StorageZoneCapacity>();

        #endregion

        #region Constructors-and-Factories

        static DistributedStorageTelemetry()
        {
            Meter meter = PepperXTelemetry.Meter;
            meter.CreateObservableGauge<long>("pepperx.storage.extents", () => Extents(false), "{extent}", "Extents of the cluster, by how safe they are (protected, degraded, at_risk, unavailable). Every controller reports the same number.");
            meter.CreateObservableGauge<long>("pepperx.storage.extent.bytes", () => Extents(true), "By", "Bytes of the extents that miss a shard, by how safe they are (degraded, at_risk, unavailable).");
            meter.CreateObservableGauge<long>("pepperx.storage.nodes", Nodes, "{node}", "Storage nodes of the cluster, by state (healthy, suspect, down, draining).");
            meter.CreateObservableGauge<long>("pepperx.storage.repair.extents", () => Of(health => health.Repair.ExtentsRemaining), "{extent}", "Extents that wait for repair.");
            meter.CreateObservableGauge<long>("pepperx.storage.repair.bytes", () => Of(health => health.Repair.BytesRemaining), "By", "Bytes that wait for repair.");
            meter.CreateObservableGauge<long>("pepperx.storage.repair.paused", () => Of(health => health.Repair.PausedReason != null || health.Repair.BlockedReason != null ? 1 : 0), null, "1 while repair cannot go on.");
            meter.CreateObservableGauge<long>("pepperx.storage.shards.corrupt", () => Of(health => health.Extents.CorruptShards), "{shard}", "Damaged shards that are not repaired yet.");
            meter.CreateObservableGauge<long>("pepperx.storage.shards.deleting", () => Of(health => health.Extents.PendingShardDeletes), "{shard}", "Shards whose files are still to be deleted.");
            meter.CreateObservableGauge<long>("pepperx.storage.orphan.files", () => Of(health => health.OrphanShards), "{file}", "Files on storage nodes that no database row names (reported, never deleted by itself).");
            meter.CreateObservableGauge<long>("pepperx.storage.orphan.bytes", () => Of(health => health.OrphanBytes), "By", "Bytes of files that no database row names.");
            meter.CreateObservableGauge<long>("pepperx.storage.zone.total.bytes", () => Zones(zone => zone.TotalBytes), "By", "Raw capacity of the volumes of a zone.");
            meter.CreateObservableGauge<long>("pepperx.storage.zone.free.bytes", () => Zones(zone => zone.FreeBytes), "By", "Raw free bytes of the volumes of a zone.");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record how long one stage of a write took.
        /// </summary>
        /// <param name="stage">Stage.</param>
        /// <param name="seconds">Seconds.</param>
        public static void RecordWriteStage(string stage, double seconds)
        {
            _WriteStages.Record(seconds, new KeyValuePair<string, object?>(_Stage, stage));
        }

        /// <summary>
        /// Count a write.
        /// </summary>
        /// <param name="scheme">Scheme.</param>
        /// <param name="outcome">full, degraded, or refused.</param>
        public static void CountWrite(string scheme, string outcome)
        {
            _Writes.Add(1, new TagList { { _Scheme, scheme }, { _Outcome, outcome } });
        }

        /// <summary>
        /// Count a shard that went to another storage node than planned.
        /// </summary>
        public static void CountWriteRetry()
        {
            _WriteRetries.Add(1);
        }

        /// <summary>
        /// Count a shard that could not be read.
        /// </summary>
        /// <param name="reason">corrupt, missing, or unavailable.</param>
        public static void CountReadFailover(string reason)
        {
            _ReadFailovers.Add(1, new KeyValuePair<string, object?>(_Reason, reason));
        }

        /// <summary>
        /// Count a read that asked a second storage node.
        /// </summary>
        /// <param name="secondWon">Whether the second one was faster.</param>
        public static void CountHedge(bool secondWon)
        {
            _Hedges.Add(1, new KeyValuePair<string, object?>(_Outcome, secondWon ? "second" : "first"));
        }

        /// <summary>
        /// Record how long it took to rebuild a stripe for a reader.
        /// </summary>
        /// <param name="seconds">Seconds.</param>
        public static void RecordDecode(double seconds)
        {
            _Decodes.Record(seconds);
        }

        /// <summary>
        /// Count a job that ended.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="state">How it ended.</param>
        public static void CountJob(StorageJobKindEnum kind, StorageJobStateEnum state)
        {
            _Jobs.Add(1, new TagList { { _Kind, kind.ToString() }, { _Outcome, state.ToString() } });
        }

        /// <summary>
        /// Record how long a job worked on one extent.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="seconds">Seconds.</param>
        /// <param name="isOk">Whether it succeeded.</param>
        public static void RecordJobExtent(StorageJobKindEnum kind, double seconds, bool isOk)
        {
            _JobExtents.Record(seconds, new TagList { { _Kind, kind.ToString() }, { _Outcome, isOk ? "ok" : "error" } });
        }

        /// <summary>
        /// Count bytes that jobs wrote.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        public static void CountJobBytes(long bytes)
        {
            if (bytes > 0) _JobBytes.Add(bytes);
        }

        /// <summary>
        /// Set what the gauges show.
        /// </summary>
        /// <param name="health">Health.</param>
        /// <param name="zones">Capacity of each zone.</param>
        public static void SetHealth(StorageHealth health, List<StorageZoneCapacity> zones)
        {
            _Health = health;
            _Zones = zones;
        }

        #endregion

        #region Private-Methods

        private static IEnumerable<Measurement<long>> Extents(bool isBytes)
        {
            StorageHealthExtents? extents = _Health?.Extents;
            if (extents == null) yield break;
            if (!isBytes) yield return State(extents.FullyProtected, "protected");
            yield return State(isBytes ? extents.DegradedBytes : extents.Degraded, "degraded");
            yield return State(isBytes ? extents.AtRiskBytes : extents.AtRisk, "at_risk");
            yield return State(isBytes ? extents.UnavailableBytes : extents.Unavailable, "unavailable");
        }

        private static IEnumerable<Measurement<long>> Nodes()
        {
            StorageHealthNodes? nodes = _Health?.StorageNodes;
            if (nodes == null) yield break;
            yield return State(nodes.Healthy, "healthy");
            yield return State(nodes.Suspect, "suspect");
            yield return State(nodes.Down, "down");
            yield return State(nodes.Draining, "draining");
        }

        private static IEnumerable<Measurement<long>> Of(Func<StorageHealth, long> read)
        {
            StorageHealth? health = _Health;
            if (health != null) yield return new Measurement<long>(read(health));
        }

        private static IEnumerable<Measurement<long>> Zones(Func<StorageZoneCapacity, long> read)
        {
            foreach (StorageZoneCapacity zone in _Zones) yield return new Measurement<long>(read(zone), new KeyValuePair<string, object?>(_Zone, zone.Zone));
        }

        private static Measurement<long> State(long value, string state)
        {
            return new Measurement<long>(value, new KeyValuePair<string, object?>(_State, state));
        }

        #endregion
    }
}
