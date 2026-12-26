namespace PepperX.Warden.Server.Services
{
    using System;
    using PepperX.Warden.Core;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.Settings;
    using Radiant;
    using SyslogLogging;

    /// <summary>
    /// Exports Warden's metrics, traces, and logs over OTLP (W6.6, <c>TELEMETRY_REQUIREMENTS.md</c>): subscribes to the
    /// <c>PepperX.Warden</c> meter and activity source and to Watson's, forwards every line the logging module writes
    /// (at or above <c>Logging.MinimumSeverity</c>) to Radiant's logs pipeline through a <see cref="WardenOtlpLogBridge"/>
    /// when <c>EnableLogs</c> is true, and stamps <c>service=warden</c> on every signal as a resource attribute. Inert
    /// when no OTLP endpoint is set or all three signals are off. A pipeline that fails to start is logged and skipped:
    /// telemetry never stops Warden. Not thread-safe; create one per process.
    /// </summary>
    public sealed class WardenTelemetryExporter : IDisposable
    {
        /// <summary>
        /// Resource attribute stamped on every signal.
        /// </summary>
        public const string ServiceAttribute = "service=warden";

        /// <summary>
        /// Whether a pipeline is running.
        /// </summary>
        public bool IsEnabled
        {
            get
            {
                return _Host != null && _Host.IsEnabled;
            }
        }

        /// <summary>
        /// Whether log lines are being forwarded to the OTLP logs pipeline (<c>EnableLogs</c> with an endpoint).
        /// </summary>
        public bool LogsEnabled
        {
            get
            {
                return _LogBridge != null;
            }
        }

        private const string _Header = "[WardenTelemetryExporter] ";
        private const string _ResourceVariable = "OTEL_RESOURCE_ATTRIBUTES";
        private static readonly object _ResourceLock = new object();
        private readonly RadiantHost? _Host;
        private readonly WardenOtlpLogBridge? _LogBridge;

        private WardenTelemetryExporter(RadiantHost? host, WardenOtlpLogBridge? logBridge)
        {
            _Host = host;
            _LogBridge = logBridge;
        }

        /// <summary>
        /// Start export from settings. Always returns an exporter; it is inert when export is off or failed to start.
        /// </summary>
        /// <param name="settings">Telemetry settings.</param>
        /// <param name="serviceInstanceId">Instance ID stamped as <c>service.instance.id</c>, or null.</param>
        /// <param name="logging">Logging module.</param>
        /// <returns>The exporter. Never null.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public static WardenTelemetryExporter Start(WardenTelemetrySettings settings, string? serviceInstanceId, LoggingModule logging)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(logging);
            if (String.IsNullOrWhiteSpace(settings.OtlpEndpoint) || (!settings.EnableMetrics && !settings.EnableTracing && !settings.EnableLogs))
            {
                logging.Debug(_Header + "OTLP export off; instruments stay inert until a collector subscribes");
                return new WardenTelemetryExporter(null, null);
            }

            // Radiant builds its resource from the environment detector, which reads OTEL_RESOURCE_ATTRIBUTES while the
            // providers are built, and has no setting for extra attributes. Append service=warden for that window.
            lock (_ResourceLock)
            {
                string? previous = Environment.GetEnvironmentVariable(_ResourceVariable);
                Environment.SetEnvironmentVariable(_ResourceVariable, String.IsNullOrWhiteSpace(previous) ? ServiceAttribute : previous + "," + ServiceAttribute);
                try
                {
                    RadiantSettings radiant = new RadiantSettings(Constants.ProductName);
                    radiant.ServiceInstanceId = String.IsNullOrWhiteSpace(serviceInstanceId) ? null : serviceInstanceId;
                    radiant.DiagnosticCallback = message => WardenOtlpLogBridge.Suppressed(() => logging.Debug("[Radiant] " + message));
                    radiant.Otlp.Enable = true;
                    radiant.Otlp.Endpoint = settings.OtlpEndpoint;
                    radiant.Otlp.Protocol = String.Equals(settings.OtlpProtocol, "http/protobuf", StringComparison.OrdinalIgnoreCase) ? OtlpProtocolEnum.HttpProtobuf : OtlpProtocolEnum.Grpc;
                    radiant.Metrics.Enable = settings.EnableMetrics;
                    radiant.Traces.Enable = settings.EnableTracing;
                    radiant.Logs.Enable = settings.EnableLogs;
                    radiant.Sources.AddMeter(WardenTelemetry.SourceName);
                    radiant.Sources.AddActivitySource(WardenTelemetry.SourceName);
                    radiant.Sources.AddMeter("Watson");
                    radiant.Sources.AddActivitySource("Watson");
                    radiant.Sources.AddMeter(OpenNFS.Telemetry.OpenNfsTelemetryNames.ServerMeterName);
                    radiant.Sources.AddActivitySource(OpenNFS.Telemetry.OpenNfsTelemetryNames.ServerActivitySourceName);
                    radiant.Sources.AddMeter(OpenCIFS.Protocol.OpenCifsTelemetryNames.ServerMeterName);
                    radiant.Sources.AddActivitySource(OpenCIFS.Protocol.OpenCifsTelemetryNames.ServerActivitySourceName);
                    RadiantHost host = RadiantHost.Start(radiant);

                    // Attach before the first line below, so the startup line itself is exported.
                    WardenOtlpLogBridge? bridge = null;
                    if (settings.EnableLogs && host.LoggerFactory != null) bridge = new WardenOtlpLogBridge(logging, host.CreateLogger(Constants.ProductName));
                    logging.Info(_Header + "exporting OTLP (" + settings.OtlpProtocol + ") to " + settings.OtlpEndpoint + ": metrics " + settings.EnableMetrics + ", traces " + settings.EnableTracing + ", logs " + (bridge != null));
                    return new WardenTelemetryExporter(host, bridge);
                }
                catch (Exception ex)
                {
                    logging.Warn(_Header + "telemetry export did not start; continuing without it: " + ex.GetType().Name + ": " + ex.Message);
                    return new WardenTelemetryExporter(null, null);
                }
                finally
                {
                    Environment.SetEnvironmentVariable(_ResourceVariable, previous);
                }
            }
        }

        /// <summary>
        /// Flush and stop the pipeline.
        /// </summary>
        public void Dispose()
        {
            try
            {
                _LogBridge?.Dispose();
            }
            catch (Exception)
            {
            }

            try
            {
                _Host?.ForceFlush(2000);
                _Host?.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }
}
