namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Security;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Client;
    using OpenNFS.Rpc.Transport.Tls;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Settings;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// A Warden with its NFS data plane on (FP9) in front of one in-process node: a self-signed server certificate for
    /// RPC-with-TLS, every surface but REST off, and helpers to turn NFS on for a tenant, register client certificates on
    /// credentials, and mount through Warden with or without TLS.
    /// </summary>
    public sealed class WardenNfsFixture : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Address the NFS listeners are on.
        /// </summary>
        public const string Host = "127.0.0.1";

        /// <summary>
        /// The skip reason for cases that need RPC-with-TLS, or null where it runs. RFC 9289 needs TLS 1.3, which .NET does not
        /// offer to SslStream on macOS; tests/files/warden-nfs/run-suite-in-linux.sh runs the suite in a Linux container.
        /// </summary>
        public static string? TlsSkip => OperatingSystem.IsMacOS()
            ? "RPC-with-TLS needs TLS 1.3, which .NET on macOS does not offer; run tests/files/warden-nfs/run-suite-in-linux.sh"
            : null;

        /// <summary>
        /// The harness.
        /// </summary>
        public WardenHarness Harness { get; }

        /// <summary>
        /// NFS port (also MOUNT and NLM on one port when they are the same).
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// MOUNT port.
        /// </summary>
        public int MountPort { get; }

        #endregion

        #region Private-Members

        private static readonly TimeSpan _StartTimeout = TimeSpan.FromSeconds(30);
        private readonly string _Directory;
        private readonly List<X509Certificate2> _Certificates = new List<X509Certificate2>();

        #endregion

        #region Constructors-and-Factories

        private WardenNfsFixture(WardenHarness harness, string directory)
        {
            Harness = harness;
            _Directory = directory;
            Port = harness.Server.Nfs!.Port;
            MountPort = harness.Server.Nfs!.MountPort;
        }

        /// <summary>
        /// Start Warden with NFS on.
        /// </summary>
        /// <param name="configure">Further settings, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="harnessOptions">Last change to the harness, such as its nodes, or null.</param>
        /// <returns>The fixture.</returns>
        public static async Task<WardenNfsFixture> StartAsync(Action<NfsListenerSettings>? configure, CancellationToken token, Action<WardenHarnessOptions>? harnessOptions = null)
        {
            string directory = Path.Combine(Path.GetTempPath(), "px-warden-nfs-" + Guid.NewGuid().ToString("N"));
            WardenNfsCertificates.WriteServer(directory, out string certificate, out string key);
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = s =>
            {
                s.DataPlane.Nfs.Enabled = true;
                s.DataPlane.Nfs.Hostname = Host;
                s.DataPlane.Nfs.Port = WardenTestPorts.Free();
                s.DataPlane.Nfs.MountPort = WardenTestPorts.Free();
                s.DataPlane.Nfs.LockManagerPort = WardenTestPorts.Free();
                s.DataPlane.Nfs.RpcBindPort = 0;
                s.DataPlane.Nfs.PemCertificateFile = certificate;
                s.DataPlane.Nfs.PemPrivateKeyFile = key;
                configure?.Invoke(s.DataPlane.Nfs);
            };
            harnessOptions?.Invoke(options);
            WardenHarness harness = await WardenHarness.StartAsync(options, token).ConfigureAwait(false);
            try
            {
                bool started = await TestWait.UntilAsync(() => harness.Server.Nfs != null, token, _StartTimeout).ConfigureAwait(false);
                Check.True(started, "Warden's NFS listeners started");
                return new WardenNfsFixture(harness, directory);
            }
            catch
            {
                await harness.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Set a tenant's NFS settings.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="enabled">Whether the tenant offers NFS.</param>
        /// <param name="tls">Client certificate mode.</param>
        /// <param name="kerberos">Kerberos mode.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task NfsAsync(string tenantId, bool enabled, FileAuthModeEnum tls, FileAuthModeEnum kerberos, CancellationToken token)
        {
            TenantFileProtocolsRequest request = new TenantFileProtocolsRequest
            {
                Nfs = new NfsTenantSettingsRequest { Enabled = enabled, Tls = tls, Kerberos = kerberos }
            };
            await Harness.Server.FileProtocols!.UpdateAsync(tenantId, request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// A new client certificate registered on a credential.
        /// </summary>
        /// <param name="credential">Credential.</param>
        /// <param name="name">Certificate name and subject.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The certificate (owned by the fixture) and its registration.</returns>
        public async Task<KeyValuePair<X509Certificate2, ClientCertificate>> RegisterAsync(Credential credential, string name, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(credential);
            X509Certificate2 certificate = NewCertificate(name);
            ClientCertificateRequest request = new ClientCertificateRequest { Name = name, CertificatePem = certificate.ExportCertificatePem() };
            ClientCertificate registered = await new ClientCertificateService(Harness.Server.Database!).RegisterAsync(credential.TenantId, credential.Id, request, token).ConfigureAwait(false);
            return new KeyValuePair<X509Certificate2, ClientCertificate>(certificate, registered);
        }

        /// <summary>
        /// A client certificate no one registered.
        /// </summary>
        /// <param name="name">Subject.</param>
        /// <returns>The certificate (owned by the fixture).</returns>
        public X509Certificate2 NewCertificate(string name)
        {
            X509Certificate2 certificate = WardenNfsCertificates.NewClient(name);
            _Certificates.Add(certificate);
            return certificate;
        }

        /// <summary>
        /// Client TLS options presenting a certificate (or none), trusting the test server certificate.
        /// </summary>
        /// <param name="certificate">Client certificate, or null.</param>
        /// <returns>Options.</returns>
        public static RpcTlsClientOptions Tls(X509Certificate2? certificate)
        {
            RpcTlsClientOptions options = new RpcTlsClientOptions("localhost");
            options.ClientCertificate = certificate;
            options.ServerCertificateValidator = AcceptServer;
            return options;
        }

        /// <summary>
        /// Mount a container's export over TLS with a client certificate.
        /// </summary>
        /// <param name="exportPath">Export path, such as <c>/open</c>.</param>
        /// <param name="certificate">Client certificate, or null for TLS without one.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mount.</returns>
        public Task<NfsTestMount> MountAsync(string exportPath, X509Certificate2? certificate, CancellationToken token)
        {
            return NfsTestMount.MountAsync(Host, Port, MountPort, exportPath, 0, 0, Tls(certificate), token);
        }

        /// <summary>
        /// The MOUNT status of an export over TLS with a client certificate.
        /// </summary>
        /// <param name="exportPath">Export path.</param>
        /// <param name="certificate">Client certificate, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        public Task<OpenNfsMountV3Status> TryMountAsync(string exportPath, X509Certificate2? certificate, CancellationToken token)
        {
            return NfsTestMount.TryMountAsync(Host, Port, MountPort, exportPath, Tls(certificate), token);
        }

        /// <summary>
        /// Connect to Warden's NLM port over TLS with a client certificate.
        /// </summary>
        /// <param name="certificate">Client certificate, or null for TLS without one.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock client.</returns>
        public Task<NfsLockClient> LockClientAsync(X509Certificate2? certificate, CancellationToken token)
        {
            return NfsLockClient.ConnectAsync(Host, Harness.Server.Nfs!.LockManagerPort, Tls(certificate), token);
        }

        /// <summary>
        /// The exports listed over TLS with a client certificate.
        /// </summary>
        /// <param name="certificate">Client certificate, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Export paths.</returns>
        public Task<List<string>> ExportsAsync(X509Certificate2? certificate, CancellationToken token)
        {
            return NfsTestMount.ListExportsAsync(Host, Port, MountPort, Tls(certificate), token);
        }

        /// <summary>
        /// Wait until the authorization version a change bumped has reached this Warden's caches.
        /// </summary>
        /// <param name="condition">True once the change shows.</param>
        /// <param name="what">What is waited for.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public static async Task EventuallyAsync(Func<Task<bool>> condition, string what, CancellationToken token)
        {
            bool done = await TestWait.UntilAsync(condition, token, _StartTimeout).ConfigureAwait(false);
            Check.True(done, what);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await Harness.DisposeAsync().ConfigureAwait(false);
            foreach (X509Certificate2 certificate in _Certificates) certificate.Dispose();
            try
            {
                Directory.Delete(_Directory, true);
            }
            catch (IOException)
            {
            }
        }

        #endregion

        #region Private-Methods

        private static bool AcceptServer(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
        {
            return certificate != null;
        }

        #endregion
    }
}
