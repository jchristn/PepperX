namespace PepperX.Warden.Server.Services
{
    using System;
    using PepperX.Warden.Core;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.Settings;
    using Radiant;
    using SyslogLogging;

    /// <summary>
    /// Exports Warden's metrics and traces over OTLP (W6.6, <c>TELEMETRY_REQUIREMENTS.md</c>): subscribes to the
    /// <c>PepperX.Warden</c> meter and activity source and to Watson's, and stamps <c>service=warden</c> on every signal
    /// as a resource attribute. Inert when no OTLP endpoint is set or both signals are off. A pipeline that fails to
    /// start is logged and skipped: telemetry never stops Warden. Log export is not wired yet. Not thread-safe; create
    /// one per process.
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

        private const string _Header = "[WardenTelemetryExporter] ";
        private const string _ResourceVariable = "OTEL_RESOURCE_ATTRIBUTES";
        private static readonly object _ResourceLock = new object();
        private readonly RadiantHost? _Host;

        private WardenTelemetryExporter(RadiantHost? host)
        {
            _Host = host;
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
            if (String.IsNullOrWhiteSpace(settings.OtlpEndpoint) || (!settings.EnableMetrics && !settings.EnableTracing))
            {
                logging.Debug(_Header + "OTLP export off; instruments stay inert until a collector subscribes");
                return new WardenTelemetryExporter(null);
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
                    radiant.DiagnosticCallback = message => logging.Debug("[Radiant] " + message);
                    radiant.Otlp.Enable = true;
                    radiant.Otlp.Endpoint = settings.OtlpEndpoint;
                    radiant.Otlp.Protocol = String.Equals(settings.OtlpProtocol, "http/protobuf", StringComparison.OrdinalIgnoreCase) ? OtlpProtocolEnum.HttpProtobuf : OtlpProtocolEnum.Grpc;
                    radiant.Metrics.Enable = settings.EnableMetrics;
                    radiant.Traces.Enable = settings.EnableTracing;
                    radiant.Logs.Enable = false;
                    radiant.Sources.AddMeter(WardenTelemetry.SourceName);
                    radiant.Sources.AddActivitySource(WardenTelemetry.SourceName);
                    radiant.Sources.AddMeter("Watson");
                    radiant.Sources.AddActivitySource("Watson");
                    RadiantHost host = RadiantHost.Start(radiant);
                    logging.Info(_Header + "exporting OTLP (" + settings.OtlpProtocol + ") to " + settings.OtlpEndpoint + ": metrics " + settings.EnableMetrics + ", traces " + settings.EnableTracing);
                    return new WardenTelemetryExporter(host);
                }
                catch (Exception ex)
                {
                    logging.Warn(_Header + "telemetry export did not start; continuing without it: " + ex.GetType().Name + ": " + ex.Message);
                    return new WardenTelemetryExporter(null);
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
                _Host?.ForceFlush(2000);
                _Host?.Dispose();
            }
            catch (Exception)
            {
            }
        }
    }
}
