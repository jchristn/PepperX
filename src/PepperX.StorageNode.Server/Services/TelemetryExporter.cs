namespace PepperX.StorageNode.Server.Services
{
    using System;
    using Microsoft.Extensions.Logging;
    using PepperX.StorageNode.Core.Settings;
    using PepperX.StorageNode.Core.Telemetry;
    using Radiant;
    using SyslogLogging;

    /// <summary>
    /// Exports the metrics, traces, and log lines of a storage node over OTLP. A collector that is down never stops the storage node.
    /// </summary>
    internal sealed class TelemetryExporter : IDisposable
    {
        private const string _ResourceVariable = "OTEL_RESOURCE_ATTRIBUTES";

        [ThreadStatic]
        private static bool _IsDiagnostic;

        private readonly LoggingModule _Logging;
        private RadiantHost? _Host = null;
        private ILogger? _Logger = null;

        private TelemetryExporter(LoggingModule logging)
        {
            _Logging = logging;
        }

        internal static TelemetryExporter Start(StorageNodeTelemetrySettings settings, string storageNodeId, LoggingModule logging)
        {
            TelemetryExporter exporter = new TelemetryExporter(logging);
            if (!settings.Enabled) return exporter;

            // The exporter has no setting for further resource attributes and reads them from the environment as it is built.
            string? before = Environment.GetEnvironmentVariable(_ResourceVariable);
            string attributes = "pepperx.node.role=StorageNode,pepperx.node.id=" + storageNodeId;
            Environment.SetEnvironmentVariable(_ResourceVariable, String.IsNullOrWhiteSpace(before) ? attributes : before + "," + attributes);
            try
            {
                RadiantSettings radiant = new RadiantSettings(StorageNodeTelemetry.SourceName);
                radiant.ServiceInstanceId = storageNodeId;
                radiant.DiagnosticCallback = exporter.LogDiagnostic;
                radiant.Otlp.Enable = true;
                radiant.Otlp.Endpoint = settings.OtlpEndpoint;
                radiant.Otlp.Protocol = settings.OtlpProtocol.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? OtlpProtocolEnum.HttpProtobuf : OtlpProtocolEnum.Grpc;
                radiant.Metrics.Enable = true;
                radiant.Metrics.IncludeRuntime = true;
                radiant.Metrics.IncludeProcess = true;
                radiant.Traces.Enable = true;
                radiant.Logs.Enable = true;
                exporter._Host = RadiantHost.Start(radiant);
                if (exporter._Host.LoggerFactory != null)
                {
                    exporter._Logger = exporter._Host.CreateLogger(StorageNodeTelemetry.SourceName);
                    logging.MessageLogged += exporter.Forward;
                }
                logging.Info("[Telemetry] exporting OTLP (" + settings.OtlpProtocol + ") to " + settings.OtlpEndpoint);
            }
            catch (Exception e)
            {
                logging.Warn("[Telemetry] could not start, continuing without it: " + e.Message);
            }
            finally
            {
                Environment.SetEnvironmentVariable(_ResourceVariable, before);
            }
            return exporter;
        }

        public void Dispose()
        {
            _Logging.MessageLogged -= Forward;
            try
            {
                _Host?.Dispose();
            }
            catch (Exception e)
            {
                _Logging.Debug("[Telemetry] stopping raised " + e.GetType().Name);
            }
        }

        private void LogDiagnostic(string message)
        {
            // Not forwarded: an exporter that fails would be given its own failure to send.
            _IsDiagnostic = true;
            _Logging.Debug("[Telemetry] " + message);
            _IsDiagnostic = false;
        }

        private void Forward(LogEntry entry)
        {
            if (_IsDiagnostic || entry == null) return;
            LogLevel level = entry.Severity switch
            {
                Severity.Debug => LogLevel.Debug,
                Severity.Info => LogLevel.Information,
                Severity.Warn => LogLevel.Warning,
                Severity.Error => LogLevel.Error,
                _ => LogLevel.Critical
            };
            _Logger!.Log(level, default(EventId), entry.Message ?? String.Empty, entry.Exception, (text, _) => text);
        }
    }
}
