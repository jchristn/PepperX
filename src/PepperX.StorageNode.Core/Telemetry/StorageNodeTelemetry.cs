namespace PepperX.StorageNode.Core.Telemetry
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Services;

    /// <summary>
    /// Instruments of a storage node. They cost next to nothing while nobody listens. Thread-safe.
    /// </summary>
    public static class StorageNodeTelemetry
    {
        private static readonly InstrumentAdvice<double> _Seconds = new InstrumentAdvice<double>
        {
            HistogramBucketBoundaries = new double[] { 0.0001, 0.00025, 0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60 }
        };
        private static readonly ConcurrentDictionary<StorageNodeService, bool> _Services = new ConcurrentDictionary<StorageNodeService, bool>();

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
        public static readonly Histogram<double> RequestDuration = Meter.CreateHistogram<double>("pepperx.storage_node.request.duration", "s", "Duration of requests", tags: null, advice: _Seconds);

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

        /// <summary>
        /// Bytes of shards sent to readers.
        /// </summary>
        public static readonly Counter<long> BytesRead = Meter.CreateCounter<long>("pepperx.storage_node.bytes.read", "By", "Bytes of shards sent to readers");

        /// <summary>
        /// How long the disk took to make a file or a directory durable.
        /// </summary>
        public static readonly Histogram<double> FlushDuration = Meter.CreateHistogram<double>("pepperx.storage_node.flush.duration", "s", "Time to make a shard durable on its disk", tags: null, advice: _Seconds);

        static StorageNodeTelemetry()
        {
            Meter.CreateObservableGauge<long>("pepperx.storage_node.volume.total.bytes", () => Volumes(volume => volume.TotalBytes), "By", "Size of a volume");
            Meter.CreateObservableGauge<long>("pepperx.storage_node.volume.free.bytes", () => Volumes(volume => volume.FreeBytes), "By", "Free bytes of a volume");
            Meter.CreateObservableGauge<long>("pepperx.storage_node.volume.shards", () => Volumes(volume => volume.ShardCount), "{shard}", "Shards on a volume");
            Meter.CreateObservableGauge<long>("pepperx.storage_node.volume.errors", () => Volumes(volume => volume.ErrorCount), "{error}", "Errors of a volume since the storage node started");
            Meter.CreateObservableGauge<long>("pepperx.storage_node.volume.healthy", () => Volumes(volume => volume.Health == VolumeHealthEnum.Healthy ? 1 : 0), null, "1 while a volume can be written to");
        }

        /// <summary>
        /// Report the volumes of a storage node until it is removed.
        /// </summary>
        /// <param name="service">Storage node.</param>
        internal static void Add(StorageNodeService service)
        {
            _Services[service] = true;
        }

        /// <summary>
        /// Report the volumes of a storage node no longer.
        /// </summary>
        /// <param name="service">Storage node.</param>
        internal static void Remove(StorageNodeService service)
        {
            _Services.TryRemove(service, out _);
        }

        private static IEnumerable<Measurement<long>> Volumes(Func<VolumeStatus, long> read)
        {
            foreach (StorageNodeService service in _Services.Keys)
            {
                foreach (VolumeStatus volume in service.GetStatus().Volumes)
                    yield return new Measurement<long>(read(volume), new KeyValuePair<string, object?>("storage_node", service.StorageNodeId), new KeyValuePair<string, object?>("volume", volume.Id), new KeyValuePair<string, object?>("path", volume.Path));
            }
        }
    }
}
