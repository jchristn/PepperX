namespace PepperX.StorageNode.Core.Telemetry
{
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Instruments of a storage node. They cost next to nothing while nobody listens. Thread-safe.
    /// </summary>
    public static class StorageNodeTelemetry
    {
        /// <summary>
        /// Name of the meter and of the activity source.
        /// </summary>
        public const string SourceName = "PepperX.StorageNode";

        /// <summary>
        /// Meter.
        /// </summary>
        public static readonly Meter Meter = new Meter(SourceName);

        /// <summary>
        /// Activity source.
        /// </summary>
        public static readonly ActivitySource ActivitySource = new ActivitySource(SourceName);

        /// <summary>
        /// Requests served, by route and status.
        /// </summary>
        public static readonly Counter<long> Requests = Meter.CreateCounter<long>("pepperx.storage_node.requests", "{request}", "Requests served");

        /// <summary>
        /// Duration of requests, by route.
        /// </summary>
        public static readonly Histogram<double> RequestDuration = Meter.CreateHistogram<double>("pepperx.storage_node.request.duration", "ms", "Duration of requests");

        /// <summary>
        /// Requests refused for their signature.
        /// </summary>
        public static readonly Counter<long> RefusedSignatures = Meter.CreateCounter<long>("pepperx.storage_node.signatures.refused", "{request}", "Requests refused for their signature");

        /// <summary>
        /// Shards written.
        /// </summary>
        public static readonly Counter<long> ShardsWritten = Meter.CreateCounter<long>("pepperx.storage_node.shards.written", "{shard}", "Shards written");

        /// <summary>
        /// Bytes of shard files written.
        /// </summary>
        public static readonly Counter<long> BytesWritten = Meter.CreateCounter<long>("pepperx.storage_node.bytes.written", "By", "Bytes of shard files written");

        /// <summary>
        /// Shards deleted.
        /// </summary>
        public static readonly Counter<long> ShardsDeleted = Meter.CreateCounter<long>("pepperx.storage_node.shards.deleted", "{shard}", "Shards deleted");

        /// <summary>
        /// Bytes read by scrubs.
        /// </summary>
        public static readonly Counter<long> BytesScrubbed = Meter.CreateCounter<long>("pepperx.storage_node.bytes.scrubbed", "By", "Bytes read by scrubs");

        /// <summary>
        /// Shards found damaged or gone, by kind.
        /// </summary>
        public static readonly Counter<long> Findings = Meter.CreateCounter<long>("pepperx.storage_node.findings", "{shard}", "Shards found damaged or gone");
    }
}
