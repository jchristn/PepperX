namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// OpenTelemetry export (<c>TELEMETRY_REQUIREMENTS.md</c>).
    /// </summary>
    public class WardenTelemetrySettings
    {
        /// <summary>
        /// Whether metrics are exported. Default false.
        /// </summary>
        public bool EnableMetrics { get; set; } = false;

        /// <summary>
        /// Whether traces are exported. Default false.
        /// </summary>
        public bool EnableTracing { get; set; } = false;

        /// <summary>
        /// Whether logs are exported. Default false.
        /// </summary>
        public bool EnableLogs { get; set; } = false;

        /// <summary>
        /// OTLP endpoint, for example <c>http://127.0.0.1:4317</c>. Null disables export.
        /// </summary>
        public string? OtlpEndpoint { get; set; } = null;

        /// <summary>
        /// OTLP protocol: <c>grpc</c> or <c>http/protobuf</c>. Default <c>grpc</c>.
        /// </summary>
        /// <exception cref="ArgumentException">The value is not <c>grpc</c> or <c>http/protobuf</c>.</exception>
        public string OtlpProtocol
        {
            get
            {
                return _OtlpProtocol;
            }
            set
            {
                if (!String.Equals(value, "grpc", StringComparison.OrdinalIgnoreCase) && !String.Equals(value, "http/protobuf", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("OtlpProtocol must be grpc or http/protobuf.", nameof(OtlpProtocol));
                }

                _OtlpProtocol = value.ToLowerInvariant();
            }
        }

        private string _OtlpProtocol = "grpc";
    }
}
