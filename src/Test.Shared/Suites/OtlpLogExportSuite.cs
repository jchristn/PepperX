namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Settings;
    using PepperX.Server.Services;
    using SyslogLogging;
    using Touchstone.Core;

    /// <summary>
    /// Verifies that lines written through PepperX's <see cref="LoggingModule"/> reach an OTLP collector when
    /// telemetry is on: the right severity, service.name, and the active trace/span ids. The receiver is an
    /// in-process OTLP/HTTP endpoint, so the real OpenTelemetry exporter is exercised end to end.
    /// </summary>
    public static class OtlpLogExportSuite
    {
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Build the OTLP log export suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "OtlpLogExport",
                displayName: "OTLP log export",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("OtlpLogExport", "SeverityAndCorrelation", "LoggingModule lines are exported with mapped severity, service.name, and trace context", async ct =>
                    {
                        string token = Guid.NewGuid().ToString("N");
                        using (OtlpHttpLogReceiver receiver = new OtlpHttpLogReceiver())
                        using (LoggingModule logging = QuietLogging(Severity.Debug))
                        {
                            string traceId;
                            string spanId;
                            TelemetryModule telemetry = TelemetryModule.Start(Settings(receiver.Endpoint, logs: true), "test-node", logging);
                            try
                            {
                                Check.True(telemetry.IsEnabled, "telemetry pipeline started");

                                logging.Debug("[OtlpLogTest] debug " + token);
                                logging.Info("[OtlpLogTest] info " + token);
                                logging.Warn("[OtlpLogTest] warn " + token);
                                logging.Error("[OtlpLogTest] error " + token);
                                logging.Alert("[OtlpLogTest] alert " + token);

                                using (Activity activity = new Activity("otlp-log-test"))
                                {
                                    activity.SetIdFormat(ActivityIdFormat.W3C);
                                    activity.Start();
                                    traceId = activity.TraceId.ToHexString();
                                    spanId = activity.SpanId.ToHexString();
                                    logging.Info("[OtlpLogTest] in-span " + token);
                                }
                            }
                            finally
                            {
                                telemetry.Dispose();
                            }

                            await receiver.WaitForAsync(r => r.Body.Contains("in-span " + token, StringComparison.Ordinal), _Wait, ct);

                            ReceivedLogRecord debug = Find(receiver, "debug " + token);
                            ReceivedLogRecord info = Find(receiver, "info " + token);
                            ReceivedLogRecord warn = Find(receiver, "warn " + token);
                            ReceivedLogRecord error = Find(receiver, "error " + token);
                            ReceivedLogRecord alert = Find(receiver, "alert " + token);
                            ReceivedLogRecord inSpan = Find(receiver, "in-span " + token);

                            Check.Equal(5, debug.SeverityNumber, "Debug maps to OTLP DEBUG");
                            Check.Equal(9, info.SeverityNumber, "Info maps to OTLP INFO");
                            Check.Equal(13, warn.SeverityNumber, "Warn maps to OTLP WARN");
                            Check.Equal(17, error.SeverityNumber, "Error maps to OTLP ERROR");
                            Check.Equal(21, alert.SeverityNumber, "Alert maps to OTLP FATAL");
                            Check.Equal("Alert", Attr(alert, "pepperx.log.severity"), "original severity preserved");
                            Check.Equal("Debug", debug.SeverityText, "Debug severity text");
                            Check.Equal("Information", info.SeverityText, "Info severity text");
                            Check.Equal("Warning", warn.SeverityText, "Warn severity text");
                            Check.Equal("Error", error.SeverityText, "Error severity text");
                            Check.Equal("Critical", alert.SeverityText, "Alert severity text");
                            Check.Equal("OtlpLogTest", Attr(info, "pepperx.log.component"), "component parsed from header");
                            Check.Equal("[OtlpLogTest] info " + token, info.Body, "body is the logged line");

                            string serviceName;
                            info.Resource.TryGetValue("service.name", out serviceName!);
                            Check.Equal("PepperX", serviceName, "service.name resource attribute");
                            string instance;
                            info.Resource.TryGetValue("service.instance.id", out instance!);
                            Check.Equal("test-node", instance, "service.instance.id resource attribute");

                            Check.Equal(traceId, inSpan.TraceId, "trace id of the active span");
                            Check.Equal(spanId, inSpan.SpanId, "span id of the active span");
                            Check.Equal(String.Empty, info.TraceId, "no trace id outside a span");
                        }
                    }),

                    new TestCaseDescriptor("OtlpLogExport", "MinimumSeverity", "Lines below the configured minimum severity are not exported", async ct =>
                    {
                        string token = Guid.NewGuid().ToString("N");
                        using (OtlpHttpLogReceiver receiver = new OtlpHttpLogReceiver())
                        using (LoggingModule logging = QuietLogging(Severity.Warn))
                        {
                            TelemetryModule telemetry = TelemetryModule.Start(Settings(receiver.Endpoint, logs: true), "test-node", logging);
                            try
                            {
                                logging.Info("[OtlpLogTest] below " + token);
                                logging.Warn("[OtlpLogTest] at " + token);
                            }
                            finally
                            {
                                telemetry.Dispose();
                            }

                            Check.True(await receiver.WaitForAsync(r => r.Body.Contains("at " + token, StringComparison.Ordinal), _Wait, ct), "Warn line exported");
                            Check.False(receiver.Records.Any(r => r.Body.Contains("below " + token, StringComparison.Ordinal)), "Info line not exported under a Warn minimum");
                        }
                    }),

                    new TestCaseDescriptor("OtlpLogExport", "LogsDisabled", "No log records are exported when the logs pillar is off", async ct =>
                    {
                        string token = Guid.NewGuid().ToString("N");
                        using (OtlpHttpLogReceiver receiver = new OtlpHttpLogReceiver())
                        using (LoggingModule logging = QuietLogging(Severity.Debug))
                        {
                            TelemetryModule telemetry = TelemetryModule.Start(Settings(receiver.Endpoint, logs: false), "test-node", logging);
                            try
                            {
                                logging.Warn("[OtlpLogTest] disabled " + token);
                            }
                            finally
                            {
                                telemetry.Dispose();
                            }

                            await Task.Delay(500, ct);
                            Check.False(receiver.Records.Any(r => r.Body.Contains(token, StringComparison.Ordinal)), "nothing exported with Logs=false");
                        }
                    })
                });
        }

        private static TelemetrySettings Settings(string endpoint, bool logs)
        {
            // Metrics and traces off so the receiver only ever sees log exports.
            return new TelemetrySettings
            {
                Enabled = true,
                OtlpEndpoint = endpoint,
                OtlpProtocol = "http",
                Metrics = false,
                Traces = false,
                Logs = logs,
                IncludeRuntimeMetrics = false,
                IncludeProcessMetrics = false
            };
        }

        private static LoggingModule QuietLogging(Severity minimum)
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = minimum;
            return logging;
        }

        private static ReceivedLogRecord Find(OtlpHttpLogReceiver receiver, string fragment)
        {
            ReceivedLogRecord? record = receiver.Records.FirstOrDefault(r => r.Body.Contains(fragment, StringComparison.Ordinal));
            if (record == null)
            {
                throw new Exception("Assertion failed: no OTLP log record containing '" + fragment + "' (received " +
                    receiver.Records.Count + " records on paths [" + String.Join(", ", receiver.Paths.Distinct()) + "])");
            }
            return record;
        }

        private static string Attr(ReceivedLogRecord record, string key)
        {
            string? value;
            return record.Attributes.TryGetValue(key, out value) ? value : String.Empty;
        }
    }
}
