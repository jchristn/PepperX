namespace PepperX.StorageNode.Core.Settings
{
    /// <summary>
    /// Export of metrics, traces, and logs.
    /// </summary>
    public class StorageNodeTelemetrySettings
    {
        /// <summary>
        /// Whether to export.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// OTLP endpoint of the collector.
        /// </summary>
        public string OtlpEndpoint { get; set; } = "http://127.0.0.1:4317";

        /// <summary>
        /// grpc or http/protobuf.
        /// </summary>
        public string OtlpProtocol { get; set; } = "grpc";
    }
}
