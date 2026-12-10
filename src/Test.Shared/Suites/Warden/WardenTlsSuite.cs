namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.Security;
    using PepperX.Warden.Server.Settings;
    using Touchstone.Core;

    /// <summary>
    /// Listener TLS: certificate settings (a PFX file and password, or PEM certificate and key files) for the management
    /// port and every data-plane listener, checked at startup with messages that name the setting, redacted passwords,
    /// and real TLS connections to the management port, the REST listener, and the RESP listener with self-signed
    /// certificates generated in the test.
    /// </summary>
    public static class WardenTlsSuite
    {
        private const string _SuiteId = "WardenTls";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden listener TLS",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Loader", "PFX and PEM certificates load; missing, conflicting, unreadable, keyless, and expired ones stop startup with the setting named", _ => LoaderAsync()),
                    new TestCaseDescriptor(_SuiteId, "Settings", "Every listener's certificate is loaded, handed to Switchboard, redacted, and a change is restart-required", _ => SettingsAsync()),
                    new TestCaseDescriptor(_SuiteId, "EndToEnd", "The management port (PFX), REST (PEM), and RESP (PFX) answer over TLS; secrets are accepted there without AllowSecretsWithoutTls", ct => EndToEndAsync(ct))
                });
        }

        private static Task LoaderAsync()
        {
            using (WardenTestCertificate cert = WardenTestCertificate.Current())
            {
                Check.True(ListenerCertificateLoader.Load("DataPlane.Rest", false, null, null, null, null) == null, "no TLS, nothing loaded");
                Check.True(ListenerCertificateLoader.Load("DataPlane.Rest", false, "/nope.pfx", null, null, null) == null, "no TLS, files ignored");

                using (X509Certificate2? pfx = ListenerCertificateLoader.Load("DataPlane.Rest", true, cert.PfxFile, cert.PfxPassword, null, null))
                {
                    Check.True(pfx != null && pfx.HasPrivateKey, "PFX loads with its key");
                    Check.Equal(cert.Certificate.Thumbprint, pfx!.Thumbprint, "PFX is the generated certificate");
                }

                using (X509Certificate2? pem = ListenerCertificateLoader.Load("DataPlane.Rest", true, null, null, cert.PemCertificateFile, cert.PemPrivateKeyFile))
                {
                    Check.True(pem != null && pem.HasPrivateKey, "PEM loads with its key");
                    Check.Equal(cert.Certificate.Thumbprint, pem!.Thumbprint, "PEM is the generated certificate");
                }

                ExpectError(() => ListenerCertificateLoader.Load("DataPlane.Resp", true, null, null, null, null), "DataPlane.Resp.Ssl is true but no certificate", "Ssl without a certificate");
                ExpectError(() => ListenerCertificateLoader.Load("Management", true, cert.PfxFile, cert.PfxPassword, cert.PemCertificateFile, cert.PemPrivateKeyFile), "both PfxCertificateFile and a PEM certificate", "PFX and PEM together");
                ExpectError(() => ListenerCertificateLoader.Load("DataPlane.McpTcp", true, null, null, cert.PemCertificateFile, null), "needs both PemCertificateFile and PemPrivateKeyFile", "PEM certificate without its key");
                ExpectError(() => ListenerCertificateLoader.Load("DataPlane.S3", true, Path.Combine(cert.Directory, "missing.pfx"), null, null, null), "DataPlane.S3.PfxCertificateFile", "missing PFX file");
                ExpectError(() => ListenerCertificateLoader.Load("DataPlane.Websockets", true, cert.PfxFile, "wrong password", null, null), "wrong PfxCertificatePassword", "wrong PFX password");
                ExpectError(() => ListenerCertificateLoader.Load("DataPlane.McpHttp", true, null, null, cert.PemCertificateFile, cert.PemCertificateFile), "could not be loaded", "a certificate file given as the key");

                string publicOnly = Path.Combine(cert.Directory, "public.pfx");
                File.WriteAllBytes(publicOnly, X509CertificateLoader.LoadCertificate(cert.Certificate.RawData).Export(X509ContentType.Pkcs12));
                ExpectError(() => ListenerCertificateLoader.Load("Management", true, publicOnly, null, null, null), "no certificate with a private key", "PFX without a private key");
            }

            using (WardenTestCertificate expired = new WardenTestCertificate(DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(-1)))
            {
                ExpectError(() => ListenerCertificateLoader.Load("DataPlane.Rest", true, expired.PfxFile, expired.PfxPassword, null, null), "the certificate expired", "expired certificate");
            }

            using (WardenTestCertificate future = new WardenTestCertificate(DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(2)))
            {
                ExpectError(() => ListenerCertificateLoader.Load("DataPlane.Rest", true, null, null, future.PemCertificateFile, future.PemPrivateKeyFile), "is not valid until", "certificate not yet valid");
            }

            return Task.CompletedTask;
        }

        private static Task SettingsAsync()
        {
            using (WardenTestCertificate cert = WardenTestCertificate.Current())
            {
                WardenSettings settings = new WardenSettings();
                settings.Management.Ssl = true;
                settings.Management.PfxCertificateFile = cert.PfxFile;
                settings.Management.PfxCertificatePassword = cert.PfxPassword;
                List<ListenerSettings> listeners = new List<ListenerSettings> { settings.DataPlane.Rest, settings.DataPlane.S3, settings.DataPlane.Websockets, settings.DataPlane.McpHttp, settings.DataPlane.McpTcp, settings.DataPlane.Resp };
                for (int i = 0; i < listeners.Count; i++)
                {
                    listeners[i].Ssl = true;
                    if (i % 2 == 0)
                    {
                        listeners[i].PfxCertificateFile = cert.PfxFile;
                        listeners[i].PfxCertificatePassword = cert.PfxPassword;
                    }
                    else
                    {
                        listeners[i].PemCertificateFile = cert.PemCertificateFile;
                        listeners[i].PemPrivateKeyFile = cert.PemPrivateKeyFile;
                    }
                }

                using (ListenerCertificates certificates = ListenerCertificates.Load(settings))
                {
                    Check.NotNull(certificates.Management, "management certificate");
                    string[] ids = new string[] { DataPlaneIds.RestListener, DataPlaneIds.S3Listener, DataPlaneIds.WebsocketListener, DataPlaneIds.McpHttpListener, DataPlaneIds.McpTcpListener, DataPlaneIds.RespListener };
                    foreach (string id in ids) Check.NotNull(certificates.Listener(id), id + " certificate");

                    Switchboard.Core.SwitchboardSettings sb = SwitchboardSettingsBuilder.Settings(settings, certificates);
                    Check.Equal(4, sb.Listeners.Http.Count, "four HTTP listeners");
                    foreach (Switchboard.Core.Settings.HttpListenerSettings http in sb.Listeners.Http)
                    {
                        Check.True(http.Ssl.Enable, http.Id + " TLS on");
                        Check.True(ReferenceEquals(certificates.Listener(http.Id!), http.Ssl.SslCertificate), http.Id + " serves its certificate");
                    }
                }

                settings.DataPlane.Resp.Enabled = false;
                settings.DataPlane.Resp.PfxCertificateFile = null;
                settings.DataPlane.Resp.PemCertificateFile = null;
                settings.DataPlane.Resp.PemPrivateKeyFile = null;
                using (ListenerCertificates certificates = ListenerCertificates.Load(settings))
                {
                    Check.True(certificates.Listener(DataPlaneIds.RespListener) == null, "a disabled listener needs no certificate");
                }

                settings.DataPlane.McpHttp.PemPrivateKeyFile = null;
                ExpectError(() => ListenerCertificates.Validate(settings), "DataPlane.McpHttp needs both", "validation names the listener");

                string json = SettingsRedactor.ToSafeJson(settings, false);
                Check.False(json.Contains(cert.PfxPassword, StringComparison.Ordinal), "PFX passwords are redacted: " + json);
                Check.True(json.Contains("\"pfxCertificateFile\"", StringComparison.Ordinal), "certificate paths are shown");

                WardenSettings next = new WardenSettings();
                next.DataPlane.Rest.PemCertificateFile = "/etc/warden/rest.crt";
                List<string> changes = SwitchboardHost.ListenerChanges(new WardenSettings(), next);
                Check.True(changes.Contains("DataPlane.Rest.PemCertificateFile"), "a certificate change needs a restart: " + String.Join(", ", changes));
            }

            return Task.CompletedTask;
        }

        private static async Task EndToEndAsync(CancellationToken ct)
        {
            using (WardenTestCertificate cert = WardenTestCertificate.Current())
            {
                WardenHarnessOptions options = new WardenHarnessOptions();
                options.NodeCount = 1;
                options.S3 = false;
                options.Websockets = false;
                options.McpHttp = false;
                options.McpTcp = false;
                options.Configure = s =>
                {
                    s.Security.AllowSecretsWithoutTls = false;
                    s.Management.Ssl = true;
                    s.Management.PfxCertificateFile = cert.PfxFile;
                    s.Management.PfxCertificatePassword = cert.PfxPassword;
                    s.DataPlane.Rest.Ssl = true;
                    s.DataPlane.Rest.PemCertificateFile = cert.PemCertificateFile;
                    s.DataPlane.Rest.PemPrivateKeyFile = cert.PemPrivateKeyFile;
                    s.DataPlane.Resp.Ssl = true;
                    s.DataPlane.Resp.PfxCertificateFile = cert.PfxFile;
                    s.DataPlane.Resp.PfxCertificatePassword = cert.PfxPassword;
                };

                await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
                using (HttpClient https = TrustingClient(cert.Certificate))
                {
                    string management = "https://127.0.0.1:" + h.Settings.Management.Port;
                    using (HttpResponseMessage health = await https.GetAsync(management + "/v1.0/api/health", ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)health.StatusCode, "management health over TLS");
                    }

                    await ExpectPlaintextRefusedAsync(h.Settings.Management.Port, ct).ConfigureAwait(false);

                    Tenant tenant = await h.TenantAsync("tls", ct).ConfigureAwait(false);
                    CredentialSecret secret = await h.CredentialAsync(tenant.Id, "tls@example.com", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "https://127.0.0.1:" + h.Settings.DataPlane.Rest.Port + "/v1.0/containers"))
                    {
                        foreach (KeyValuePair<string, string> header in WardenHarness.Headers(secret)) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        using (HttpResponseMessage response = await https.SendAsync(request, ct).ConfigureAwait(false))
                        {
                            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(200, (int)response.StatusCode, "REST over TLS with an access key and secret: " + body);
                        }
                    }

                    using (TcpClient tcp = new TcpClient())
                    {
                        await tcp.ConnectAsync("127.0.0.1", h.Settings.DataPlane.Resp.Port, ct).ConfigureAwait(false);
                        using (SslStream ssl = new SslStream(tcp.GetStream(), false, (sender, certificate, chain, errors) => certificate != null && certificate.GetCertHashString() == cert.Certificate.GetCertHashString()))
                        {
                            await ssl.AuthenticateAsClientAsync("127.0.0.1").ConfigureAwait(false);
                            string auth = await RespAsync(ssl, ct, "AUTH", secret.Credential.AccessKey, secret.SecretKey).ConfigureAwait(false);
                            Check.Equal("+OK", auth, "RESP AUTH with a secret over TLS");
                            string pong = await RespAsync(ssl, ct, "PING").ConfigureAwait(false);
                            Check.Equal("+PONG", pong, "RESP PING over TLS");
                        }
                    }
                }
            }
        }

        private static HttpClient TrustingClient(X509Certificate2 expected)
        {
            SocketsHttpHandler handler = new SocketsHttpHandler();
            string thumbprint = expected.GetCertHashString();
            handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) => certificate != null && certificate.GetCertHashString() == thumbprint;
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        }

        private static async Task ExpectPlaintextRefusedAsync(int port, CancellationToken ct)
        {
            using (HttpClient plain = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                bool refused;
                try
                {
                    using (HttpResponseMessage response = await plain.GetAsync("http://127.0.0.1:" + port + "/v1.0/api/health", ct).ConfigureAwait(false))
                    {
                        refused = false;
                    }
                }
                catch (HttpRequestException)
                {
                    refused = true;
                }
                catch (TaskCanceledException)
                {
                    refused = true;
                }

                Check.True(refused, "plain HTTP is not served on a TLS port");
            }
        }

        private static async Task<string> RespAsync(Stream stream, CancellationToken ct, params string[] args)
        {
            StringBuilder command = new StringBuilder();
            command.Append('*').Append(args.Length).Append("\r\n");
            foreach (string arg in args)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(arg);
                command.Append('$').Append(bytes.Length).Append("\r\n").Append(arg).Append("\r\n");
            }

            byte[] wire = Encoding.UTF8.GetBytes(command.ToString());
            await stream.WriteAsync(wire, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
            StringBuilder line = new StringBuilder();
            byte[] one = new byte[1];
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(15000);
                while (true)
                {
                    int read = await stream.ReadAsync(one, limit.Token).ConfigureAwait(false);
                    if (read == 0) throw new IOException("RESP connection closed after: " + line);
                    if (one[0] == '\n') break;
                    if (one[0] != '\r') line.Append((char)one[0]);
                }
            }

            return line.ToString();
        }

        private static void ExpectError(Action action, string fragment, string message)
        {
            try
            {
                action();
            }
            catch (WardenConfigurationException ex)
            {
                Check.True(ex.Message.Contains(fragment, StringComparison.Ordinal), message + ": expected '" + fragment + "' in: " + ex.Message);
                return;
            }

            throw new Exception("Assertion failed: " + message + ": no WardenConfigurationException");
        }
    }
}
