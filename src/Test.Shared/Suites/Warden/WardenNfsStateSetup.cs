namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Net.Http;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.Settings;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// Two Wardens with NFS and SMB in front of a cluster whose nodes serve both too, with a tenant whose container <c>open</c>
    /// holds the file <c>k</c>.
    /// </summary>
    public sealed class WardenNfsStateSetup : IAsyncDisposable
    {
        /// <summary>
        /// The nodes' lease and grace period, in seconds.
        /// </summary>
        public const int LeaseSeconds = 15;

        /// <summary>
        /// Warden and what it runs on.
        /// </summary>
        public WardenNfsFixture Fixture { get; private set; } = null!;

        /// <summary>
        /// Tenant.
        /// </summary>
        public Tenant Tenant { get; private set; } = null!;

        /// <summary>
        /// A credential that administers the tenant.
        /// </summary>
        public CredentialSecret Admin { get; private set; } = null!;

        /// <summary>
        /// A credential that may edit objects.
        /// </summary>
        public CredentialSecret Editor { get; private set; } = null!;

        /// <summary>
        /// The administrator's certificate.
        /// </summary>
        public X509Certificate2 AdminCertificate { get; private set; } = null!;

        /// <summary>
        /// The editor's certificate.
        /// </summary>
        public X509Certificate2 EditorCertificate { get; private set; } = null!;

        /// <summary>
        /// The handle of <c>k</c>, which is good at both Wardens.
        /// </summary>
        public byte[] Handle { get; private set; } = Array.Empty<byte>();

        /// <summary>
        /// What the nodes call the container.
        /// </summary>
        public string BackendName { get; private set; } = String.Empty;

        /// <summary>
        /// Settings of the first Warden's NFS server, whose ports a restarted one takes again.
        /// </summary>
        private NfsListenerSettings? _Reuse = null;

        /// <summary>
        /// Start.
        /// </summary>
        /// <param name="nodes">Nodes.</param>
        /// <param name="second">Whether to start the second Warden.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The setup.</returns>
        public static async Task<WardenNfsStateSetup> StartAsync(int nodes, bool second, CancellationToken token)
        {
            WardenNfsStateSetup setup = new WardenNfsStateSetup();
            setup.Fixture = await WardenNfsFixture.StartAsync(nfs =>
            {
                if (setup._Reuse == null) return;
                nfs.Port = setup._Reuse.Port;
                nfs.MountPort = setup._Reuse.MountPort;
                nfs.LockManagerPort = setup._Reuse.LockManagerPort;
            }, token, o =>
            {
                // A Memory node keeps its state itself: both Wardens front the one node.
                bool durable = TestTarget.Current == TestTargetEnum.Durable;
                o.NodeCount = durable ? nodes : 1;
                o.Cluster = durable;
                o.Websockets = false;
                Action<WardenSettings>? inner = o.Configure;
                o.Configure = s =>
                {
                    inner?.Invoke(s);
                    s.DataPlane.Smb.Enabled = true;
                    s.DataPlane.Smb.Hostname = WardenNfsFixture.Host;
                    s.DataPlane.Smb.Port = WardenTestPorts.Free();
                };
                o.ConfigureNode = s =>
                {
                    s.Files.LockLeaseSeconds = LeaseSeconds;
                    NfsNodeSuite.EnableNfs(s);
                    s.Nfs.GracePeriodSeconds = LeaseSeconds;
                    s.Smb.Enabled = true;
                    s.Smb.Hostname = WardenNfsFixture.Host;
                    s.Smb.Port = WardenTestPorts.Free();
                };
            }).ConfigureAwait(false);
            try
            {
                WardenHarness h = setup.Fixture.Harness;
                setup.Tenant = await h.TenantAsync("nfs-a", token).ConfigureAwait(false);
                setup.Admin = await h.CredentialAsync(setup.Tenant.Id, "admin@nfs-a.example", BuiltInRoles.TenantAdmin, null, token).ConfigureAwait(false);
                setup.Editor = await h.CredentialAsync(setup.Tenant.Id, "ed@nfs-a.example", BuiltInRoles.Editor, null, token).ConfigureAwait(false);
                await setup.OfferAsync(setup.Tenant, setup.Admin, token).ConfigureAwait(false);
                setup.AdminCertificate = (await setup.Fixture.RegisterAsync(setup.Admin.Credential, "admin", token).ConfigureAwait(false)).Key;
                setup.EditorCertificate = (await setup.Fixture.RegisterAsync(setup.Editor.Credential, "editor", token).ConfigureAwait(false)).Key;
                if (second) await h.StartReplicaAsync(token).ConfigureAwait(false);
                await using (NfsTestMount mount = await setup.MountAsync(0, setup.AdminCertificate, token).ConfigureAwait(false))
                {
                    setup.Handle = (await mount.HandleAsync("k", token).ConfigureAwait(false)).Handle!;
                }

                setup.BackendName = (await h.Server.Database!.Containers.ReadByNameAsync(setup.Tenant.Id, "open", token).ConfigureAwait(false))!.BackendName;
                return setup;
            }
            catch
            {
                await setup.Fixture.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Give a tenant the container <c>open</c> with the file <c>k</c>, over NFS and SMB.
        /// </summary>
        /// <param name="tenant">Tenant.</param>
        /// <param name="admin">Its administrator.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task OfferAsync(Tenant tenant, CredentialSecret admin, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(tenant);
            WardenHarness h = Fixture.Harness;
            WardenRestReply created = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", WardenHarness.Headers(admin), "{\"Name\":\"open\"}", token).ConfigureAwait(false);
            Check.Equal(201, created.Status, "create: " + created);
            WardenRestReply written = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/open/object?key=k", WardenHarness.Headers(admin), new StringContent("0123456789", Encoding.UTF8, "text/plain"), token).ConfigureAwait(false);
            Check.True(written.Status < 300, "write: " + written);
            TenantFileProtocolsRequest request = new TenantFileProtocolsRequest
            {
                Nfs = new NfsTenantSettingsRequest { Enabled = true, Tls = FileAuthModeEnum.Allowed, Kerberos = FileAuthModeEnum.Off },
                Smb = new SmbTenantSettingsRequest { Enabled = true, AccessKey = true, Password = false, Encryption = PepperX.Warden.Core.Enums.SmbEncryptionEnum.Off }
            };
            await h.Server.FileProtocols!.UpdateAsync(tenant.Id, request, token).ConfigureAwait(false);
        }

        /// <summary>
        /// A Warden.
        /// </summary>
        /// <param name="index">Index, in the order they were started.</param>
        /// <returns>The Warden.</returns>
        public WardenServer Warden(int index)
        {
            return Fixture.Harness.Servers[index];
        }

        /// <summary>
        /// Mount the container through a Warden.
        /// </summary>
        /// <param name="index">Warden.</param>
        /// <param name="certificate">Certificate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mount.</returns>
        public Task<NfsTestMount> MountAsync(int index, X509Certificate2 certificate, CancellationToken token)
        {
            return NfsTestMount.MountAsync(WardenNfsFixture.Host, Warden(index).Nfs!.Port, Warden(index).Nfs!.MountPort, "/open", 0, 0, WardenNfsFixture.Tls(certificate), token);
        }

        /// <summary>
        /// Connect to a Warden's lock manager.
        /// </summary>
        /// <param name="index">Warden.</param>
        /// <param name="certificate">Certificate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock client.</returns>
        public Task<NfsLockClient> LocksAsync(int index, X509Certificate2 certificate, CancellationToken token)
        {
            return NfsLockClient.ConnectAsync(WardenNfsFixture.Host, Warden(index).Nfs!.LockManagerPort, WardenNfsFixture.Tls(certificate), token);
        }

        /// <summary>
        /// Connect to the container over SMB through a Warden.
        /// </summary>
        /// <param name="index">Warden.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client.</returns>
        public Task<SmbTestClient> SmbAsync(int index, CancellationToken token)
        {
            return SmbTestClient.ConnectAsync(Warden(index).Smb!.Port, "open", Editor.Credential.AccessKey, Editor.SecretKey, token);
        }

        /// <summary>
        /// Start a Warden on the NFS ports of the first one, as the same server after a restart.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Its index.</returns>
        public async Task<int> RestartFirstAsync(CancellationToken token)
        {
            _Reuse = Fixture.Harness.Settings.DataPlane.Nfs;
            try
            {
                await Fixture.Harness.StartReplicaAsync(token).ConfigureAwait(false);
            }
            finally
            {
                _Reuse = null;
            }

            return Fixture.Harness.Servers.Count - 1;
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return Fixture.DisposeAsync();
        }
    }
}
