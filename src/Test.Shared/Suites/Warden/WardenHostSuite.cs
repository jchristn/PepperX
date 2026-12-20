namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;
    using Touchstone.Core;

    /// <summary>
    /// W1.7 and W1.8 end to end: a Warden instance serves liveness and readiness on its management port, follows
    /// its node's health, answers unknown routes with the error body, and drains on shutdown.
    /// </summary>
    public static class WardenHostSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "WardenHost",
                displayName: "Warden host",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenHost", "HealthReadyAndDrain", "Health, readiness with and without a node, 404 body, and draining", async _ =>
                    {
                        using (FakeNode node = new FakeNode())
                        using (HttpClient http = new HttpClient())
                        {
                            WardenSettings settings = NewSettings(node.Port);
                            LoggingModule logging = new LoggingModule();
                            logging.Settings.EnableConsole = false;
                            string baseUrl = "http://127.0.0.1:" + settings.Management.Port;

                            using (CancellationTokenSource cts = new CancellationTokenSource())
                            using (WardenServer server = new WardenServer(settings, logging))
                            {
                                TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                                server.Started += (s, e) => started.TrySetResult(true);
                                Task run = server.RunAsync(cts.Token);
                                // A server that still runs would disturb the measurements of other cases.
                                try
                                {
                                    await Task.WhenAny(started.Task, Task.Delay(10000)).ConfigureAwait(false);
                                    Check.True(started.Task.IsCompleted, "server started");

                                    using (HttpResponseMessage health = await http.GetAsync(baseUrl + "/v1.0/api/health").ConfigureAwait(false))
                                    {
                                        Check.Equal(200, (int)health.StatusCode, "health status");
                                        string body = await health.Content.ReadAsStringAsync().ConfigureAwait(false);
                                        Check.True(body.Contains("\"status\":\"Healthy\""), "health body camelCase");
                                    }

                                    using (HttpResponseMessage ready = await http.GetAsync(baseUrl + "/v1.0/api/ready").ConfigureAwait(false))
                                    {
                                        Check.Equal(200, (int)ready.StatusCode, "ready with node");
                                        string body = await ready.Content.ReadAsStringAsync().ConfigureAwait(false);
                                        Check.True(body.Contains("\"name\":\"database\"") && body.Contains("schema version " + server.Database!.SchemaVersion), "database check reported: " + body);
                                    }

                                    Check.NotNull(server.Database, "database opened");

                                    using (HttpResponseMessage missing = await http.GetAsync(baseUrl + "/v1.0/nothing").ConfigureAwait(false))
                                    {
                                        Check.Equal(404, (int)missing.StatusCode, "unknown route");
                                        string body = await missing.Content.ReadAsStringAsync().ConfigureAwait(false);
                                        Check.True(body.Contains("\"error\":\"NotFound\""), "error body");
                                    }

                                    node.Dispose();
                                    using (HttpResponseMessage notReady = await http.GetAsync(baseUrl + "/v1.0/api/ready").ConfigureAwait(false))
                                    {
                                        Check.Equal(503, (int)notReady.StatusCode, "not ready without node");
                                    }

                                    cts.Cancel();
                                    await Task.Delay(300).ConfigureAwait(false);
                                    using (HttpResponseMessage draining = await http.GetAsync(baseUrl + "/v1.0/api/ready").ConfigureAwait(false))
                                    {
                                        Check.Equal(503, (int)draining.StatusCode, "draining is not ready");
                                        string body = await draining.Content.ReadAsStringAsync().ConfigureAwait(false);
                                        Check.True(body.Contains("\"draining\":true"), "draining reported");
                                    }

                                    await Task.WhenAny(run, Task.Delay(10000)).ConfigureAwait(false);
                                    Check.True(run.IsCompleted, "server stopped after the grace period");
                                }
                                finally
                                {
                                    cts.Cancel();
                                    await Task.WhenAny(run, Task.Delay(10000)).ConfigureAwait(false);
                                }
                            }
                        }
                    }),
                    new TestCaseDescriptor("WardenHost", "BusyManagementPort", "A busy management port is logged and exits 1; disposing the never-started server does not throw", async _ =>
                    {
                        using (FakeNode node = new FakeNode())
                        {
                            WardenSettings settings = NewSettings(node.Port);
                            settings.Management.Hostname = "127.0.0.1";
                            TcpListener squatter = new TcpListener(IPAddress.Loopback, settings.Management.Port);
                            squatter.Start();
                            try
                            {
                                LoggingModule logging = new LoggingModule();
                                logging.Settings.EnableConsole = false;
                                using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                                {
                                    int code = await Bootstrapper.RunServerAsync(settings, logging, null, cts.Token).ConfigureAwait(false);
                                    Check.Equal(1, code, "a busy management port exits 1");
                                }

                                WardenServer server = new WardenServer(settings, logging);
                                bool threw = false;
                                try
                                {
                                    await server.RunAsync(CancellationToken.None).ConfigureAwait(false);
                                }
                                catch (Exception)
                                {
                                    threw = true;
                                }

                                Check.True(threw, "RunAsync fails on a busy port");
                                server.Dispose();
                            }
                            finally
                            {
                                squatter.Stop();
                            }
                        }
                    }),
                    new TestCaseDescriptor("WardenHost", "ConfigurationWarnings", "Each settings warning and each warning handed in by the bootstrapper is audited as ConfigurationWarning at start", async _ =>
                    {
                        using (FakeNode node = new FakeNode())
                        {
                            WardenSettings settings = NewSettings(node.Port);
                            settings.Security.AllowSecretsWithoutTls = true;
                            settings.Auth.AdminApiKeys = new List<string> { "admin-key-for-tests" };
                            LoggingModule logging = new LoggingModule();
                            logging.Settings.EnableConsole = false;
                            using (CancellationTokenSource cts = new CancellationTokenSource())
                            using (WardenServer server = new WardenServer(settings, logging))
                            {
                                server.StartupWarnings.Add("Security.AllowInsecureDefaultKeys is true: do not use this configuration in production.");
                                TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                                server.Started += (s, e) => started.TrySetResult(true);
                                Task run = server.RunAsync(cts.Token);
                                try
                                {
                                    await Task.WhenAny(started.Task, run, Task.Delay(10000)).ConfigureAwait(false);
                                    Check.True(started.Task.IsCompleted, "server started");

                                    AuditFilter filter = new AuditFilter();
                                    filter.EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.ConfigurationWarning };
                                    EnumerationResult<AuditRecord> page = await server.Audit!.EnumerateSystemAsync(filter, null).ConfigureAwait(false);
                                    List<string> descriptions = page.Objects.ConvertAll(r => r.StatusDescription ?? String.Empty);
                                    string all = String.Join(" | ", descriptions);
                                    Check.Equal(3, page.Objects.Count, "three warnings audited: " + all);
                                    Check.True(descriptions.Contains("Security.AllowInsecureDefaultKeys is true: do not use this configuration in production."), "bootstrapper warning audited: " + all);
                                    Check.True(descriptions.Exists(d => d.StartsWith("Security.AllowSecretsWithoutTls is true", StringComparison.Ordinal)), "secrets without TLS audited: " + all);
                                    Check.True(descriptions.Exists(d => d.StartsWith("Auth.AdminApiKeys is set", StringComparison.Ordinal)), "API keys without TLS audited: " + all);
                                    foreach (AuditRecord record in page.Objects) Check.True(record.TenantId == null, "platform record");

                                    cts.Cancel();
                                    await Task.WhenAny(run, Task.Delay(20000)).ConfigureAwait(false);
                                }
                                finally
                                {
                                    cts.Cancel();
                                    await Task.WhenAny(run, Task.Delay(10000)).ConfigureAwait(false);
                                }
                            }
                        }
                    })
                });
        }

        private static WardenSettings NewSettings(int nodePort)
        {
            WardenSettings settings = new WardenSettings();
            settings.Management.Port = WardenTestPorts.Free();
            settings.Backend.NodeHostname = "127.0.0.1";
            settings.Backend.RestPort = nodePort;
            settings.Backend.HealthCheckTimeoutMs = 500;
            settings.Shutdown.ReadinessGraceMs = 1000;
            settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
            settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
            settings.Logging.FileLogging = false;
            settings.SharedState.Enabled = false;
            settings.DataPlane.Rest.Enabled = false;
            settings.DataPlane.S3.Enabled = false;
            settings.DataPlane.Websockets.Enabled = false;
            settings.DataPlane.McpHttp.Enabled = false;
            settings.DataPlane.McpTcp.Enabled = false;
            settings.DataPlane.Resp.Enabled = false;
            settings.Database.Filename = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "warden-test", "host-" + Guid.NewGuid().ToString("N") + ".db");
            return settings;
        }
    }
}
