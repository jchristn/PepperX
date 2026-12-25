namespace PepperX.Server.Services
{
    using System;
    using PepperX.Core;
    using PepperX.Core.Enums;
    using PepperX.Core.Settings;
    using PepperX.StorageNode.Core.Telemetry;
    using Radiant;
    using S3ServerLibrary;
    using SyslogLogging;
    using Voltaic.Core;

    /// <summary>
    /// Owns the process telemetry pipeline. Translates <see cref="TelemetrySettings"/> into a
    /// <see cref="RadiantSettings"/> and starts a single <see cref="RadiantHost"/>, which subscribes to the
    /// PepperX meter/activity source (by service name), to Npgsql's built-in instrumentation, and to the
    /// S3Server and Voltaic protocol libraries' instrumentation, then exports
    /// metrics, traces, and logs over OTLP to a collector.
    /// <para>
    /// Logs: Radiant exports only records written to its own <c>ILoggerFactory</c>, while PepperX writes every
    /// line through SyslogLogging's <see cref="LoggingModule"/>. An <see cref="OtlpLogBridge"/> forwards each
    /// line the module emits (at or above its minimum severity) into that factory, with the active trace and
    /// span ids, so the logs pillar actually carries PepperX's log output.
    /// </para>
    /// <para>
    /// Emit never depends on this type: <see cref="PepperX.Core.Telemetry.PepperXTelemetry"/> records through
    /// the .NET base class library and stays a no-op until this host subscribes. Failure to start the pipeline
    /// (for example a collector that is down or a scrape-port conflict) is logged and swallowed; telemetry is
    /// observability, not a hard dependency of the data plane.
    /// </para>
    /// </summary>
    public sealed class TelemetryModule : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Whether a live pipeline is running. False when telemetry is disabled or failed to start.
        /// </summary>
        public bool IsEnabled
        {
            get
            {
                return _Host != null && _Host.IsEnabled;
            }
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[TelemetryModule] ";
        private readonly LoggingModule _Logging;
        /// <summary>
        /// Resource attribute carrying the storage mode (Durable or Memory).
        /// </summary>
        public const string ModeAttribute = "pepperx.mode";

        private const string ResourceAttributesVariable = "OTEL_RESOURCE_ATTRIBUTES";
        private static readonly object _ResourceLock = new object();
        private readonly RadiantHost? _Host;
        private readonly OtlpLogBridge? _LogBridge;

        #endregion

        #region Constructors-and-Factories

        private TelemetryModule(LoggingModule logging, RadiantHost? host, OtlpLogBridge? logBridge)
        {
            _Logging = logging;
            _Host = host;
            _LogBridge = logBridge;
        }

        /// <summary>
        /// Build and start the telemetry pipeline from settings. Always returns a module; when telemetry is
        /// disabled or the pipeline fails to start, the module is inert and emit stays a no-op.
        /// </summary>
        /// <param name="settings">Telemetry settings.</param>
        /// <param name="serviceInstanceId">Stable per-instance identifier (the node id) stamped as service.instance.id.</param>
        /// <param name="logging">Logging module.</param>
        /// <returns>A telemetry module.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public static TelemetryModule Start(TelemetrySettings settings, string serviceInstanceId, LoggingModule logging)
        {
            return Start(settings, serviceInstanceId, logging, null);
        }

        /// <summary>
        /// Start telemetry with the node's storage mode stamped on every signal as the resource attribute
        /// <c>pepperx.mode</c> (M15-02), so one collector can tell Durable and Memory nodes apart.
        /// </summary>
        /// <param name="settings">Telemetry settings.</param>
        /// <param name="serviceInstanceId">Stable per-instance identifier (the node id) stamped as service.instance.id.</param>
        /// <param name="logging">Logging module.</param>
        /// <param name="mode">Storage mode, or null to omit the attribute.</param>
        /// <returns>A telemetry module.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public static TelemetryModule Start(TelemetrySettings settings, string serviceInstanceId, LoggingModule logging, ServerModeEnum? mode)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (logging == null) throw new ArgumentNullException(nameof(logging));

            if (!settings.Enabled)
            {
                logging.Debug("[TelemetryModule] telemetry disabled; instruments are inert");
                return new TelemetryModule(logging, null, null);
            }

            // Radiant builds its resource from ResourceBuilder.CreateDefault(), whose environment detector reads
            // OTEL_RESOURCE_ATTRIBUTES when each signal's provider is built (some lazily, on the first logger), and it
            // has no setting of its own for extra attributes. Append pepperx.mode while the pipeline is built and its
            // first line is logged, then restore the variable.
            lock (_ResourceLock)
            {
                string? previous = Environment.GetEnvironmentVariable(ResourceAttributesVariable);
                if (mode.HasValue)
                {
                    string attribute = ModeAttribute + "=" + mode.Value.ToString() + ",pepperx.node.role=Controller,pepperx.node.id=" + serviceInstanceId;
                    Environment.SetEnvironmentVariable(ResourceAttributesVariable, String.IsNullOrWhiteSpace(previous) ? attribute : previous + "," + attribute);
                }

                try
                {
                    try
                    {
                        RadiantSettings radiant = BuildRadiantSettings(settings, serviceInstanceId, logging);
                        RadiantHost host = RadiantHost.Start(radiant);

                        // Attach before the first line below so the startup line itself is exported.
                        OtlpLogBridge? bridge = null;
                        if (settings.Logs && host.LoggerFactory != null)
                        {
                            bridge = new OtlpLogBridge(logging, host.CreateLogger(Constants.ProductName));
                        }

                        logging.Info("[TelemetryModule] telemetry started; exporting OTLP (" + settings.OtlpProtocol +
                            ") to " + settings.OtlpEndpoint +
                            (settings.PrometheusEnabled ? ", Prometheus scrape on :" + settings.PrometheusPort : String.Empty));

                        return new TelemetryModule(logging, host, bridge);
                    }
                    catch (Exception e)
                    {
                        logging.Warn("[TelemetryModule] failed to start telemetry pipeline; continuing without it: " + e.Message);
                        return new TelemetryModule(logging, null, null);
                    }
                }
                finally
                {
                    if (mode.HasValue) Environment.SetEnvironmentVariable(ResourceAttributesVariable, previous);
                }
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Flush pending metrics and traces to the exporter. No-op when telemetry is not running. Log records are
        /// exported on the batch processor's schedule and flushed by <see cref="Dispose"/>.
        /// </summary>
        /// <param name="timeoutMs">Flush timeout in milliseconds.</param>
        public void ForceFlush(int timeoutMs = 5000)
        {
            try { _Host?.ForceFlush(timeoutMs); }
            catch (Exception e) { _Logging.Debug(_Header + "flush raised " + e.GetType().Name); }
        }

        /// <summary>
        /// Flush and dispose the telemetry pipeline.
        /// </summary>
        public void Dispose()
        {
            try { _LogBridge?.Dispose(); }
            catch (Exception e) { _Logging.Debug(_Header + "log bridge dispose raised " + e.GetType().Name); }

            try { _Host?.Dispose(); }
            catch (Exception e) { _Logging.Debug(_Header + "dispose raised " + e.GetType().Name); }
        }

        #endregion

        #region Private-Methods


        private static RadiantSettings BuildRadiantSettings(TelemetrySettings settings, string serviceInstanceId, LoggingModule logging)
        {
            RadiantSettings radiant = new RadiantSettings(Constants.ProductName);
            radiant.ServiceInstanceId = String.IsNullOrWhiteSpace(serviceInstanceId) ? null : serviceInstanceId;
            // Diagnostics about the pipeline itself are not forwarded into it: an exporter failure would
            // otherwise enqueue a log record that the failing exporter then tries to send.
            radiant.DiagnosticCallback = message => OtlpLogBridge.Suppressed(() => logging.Debug("[Radiant] " + message));

            radiant.Otlp.Enable = true;
            radiant.Otlp.Endpoint = settings.OtlpEndpoint;
            radiant.Otlp.Protocol = ParseProtocol(settings.OtlpProtocol);

            radiant.Metrics.Enable = settings.Metrics;
            radiant.Metrics.IncludeRuntime = settings.IncludeRuntimeMetrics;
            radiant.Metrics.IncludeProcess = settings.IncludeProcessMetrics;
            radiant.Metrics.ExportIntervalMs = settings.ExportIntervalMs;

            radiant.Traces.Enable = settings.Traces;
            radiant.Traces.SamplingRatio = settings.SamplingRatio;

            radiant.Logs.Enable = settings.Logs;

            radiant.Prometheus.Enable = settings.PrometheusEnabled;
            radiant.Prometheus.Port = settings.PrometheusPort;

            // PepperX's own meter/activity source are named after the service and picked up automatically.
            // Npgsql ships built-in OpenTelemetry instrumentation under the "Npgsql" name; subscribe to it so
            // database command spans and connection metrics are collected with zero per-call code.
            radiant.Sources.AddMeter("Npgsql");
            radiant.Sources.AddActivitySource("Npgsql");

            // The protocol libraries carry their own BCL instrumentation (S3Server 8.1, Voltaic 2.2), a no-op
            // until subscribed. Their spans nest under PepperX's request spans, so a trace shows time spent in
            // signature validation or MCP validation and execution. The RESP listener is RedisRespServer's; its
            // meter and per-message span are not subscribed, as PepperX's command layer reports every RESP command
            // on the PepperX meter and activity source.
            radiant.Sources.AddMeter(S3ServerTelemetryNames.DefaultSourceName);
            radiant.Sources.AddActivitySource(S3ServerTelemetryNames.DefaultSourceName);
            radiant.Sources.AddMeter(VoltaicTelemetryNames.MeterName);
            radiant.Sources.AddActivitySource(VoltaicTelemetryNames.ActivitySourceName);

            // OpenNFS (FP7) reports per-procedure counts, durations, and spans under its own name; PepperX adds its NFS
            // operations to request analytics itself.
            radiant.Sources.AddMeter(OpenNFS.Telemetry.OpenNfsTelemetryNames.ServerMeterName);
            radiant.Sources.AddActivitySource(OpenNFS.Telemetry.OpenNfsTelemetryNames.ServerActivitySourceName);
            // SMB (FP8): OpenCIFS reports connections, sessions, commands, and storage calls on its own meter and spans.
            radiant.Sources.AddMeter(OpenCIFS.Protocol.OpenCifsTelemetryNames.ServerMeterName);
            radiant.Sources.AddActivitySource(OpenCIFS.Protocol.OpenCifsTelemetryNames.ServerActivitySourceName);

            // A controller that runs its storage node itself reports the disks of that storage node too.
            radiant.Sources.AddMeter(StorageNodeTelemetry.SourceName);
            radiant.Sources.AddActivitySource(StorageNodeTelemetry.SourceName);

            return radiant;
        }

        private static OtlpProtocolEnum ParseProtocol(string protocol)
        {
            if (String.Equals(protocol, "http", StringComparison.OrdinalIgnoreCase)
                || String.Equals(protocol, "httpprotobuf", StringComparison.OrdinalIgnoreCase)
                || String.Equals(protocol, "http/protobuf", StringComparison.OrdinalIgnoreCase))
            {
                return OtlpProtocolEnum.HttpProtobuf;
            }
            return OtlpProtocolEnum.Grpc;
        }

        #endregion
    }
}
