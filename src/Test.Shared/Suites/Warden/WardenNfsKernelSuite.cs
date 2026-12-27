namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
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
    using Touchstone.Core;

    /// <summary>
    /// FP9.6: the Linux kernel NFS client through Warden. Runs only inside the privileged container that
    /// <c>tests/files/warden-nfs/run.sh</c> starts (it sets <c>PX_WARDEN_NFS_KERNEL_SCRIPT</c>): starts Warden with NFS on
    /// the standard ports in front of an in-process node, creates two tenants with client certificates, and runs the
    /// script, which mounts NFSv3 (MOUNT and NLM), v4.0, v4.1, and v4.2 through an RPC-with-TLS relay per identity and
    /// checks files, locks, roles, and tenant isolation, and then with Kerberos tickets of an MIT KDC (FP9.2a). The case then checks the audit records and reads the kernel's
    /// write over REST.
    /// </summary>
    public static class WardenNfsKernelSuite
    {
        #region Public-Members

        /// <summary>
        /// Environment variable naming the script to run (set by the harness container).
        /// </summary>
        public const string ScriptVariable = "PX_WARDEN_NFS_KERNEL_SCRIPT";

        /// <summary>
        /// Environment variable naming the directory for the certificates and the results.
        /// </summary>
        public const string DirectoryVariable = "PX_WARDEN_NFS_KERNEL_DIR";

        /// <summary>
        /// Environment variable naming the directory with the keytabs of the harness's KDC (<c>start-kdc.sh</c>).
        /// </summary>
        public const string KdcVariable = "PX_WARDEN_NFS_KERNEL_KDC";

        #endregion

        #region Private-Members

        private const string _SuiteId = "WardenNfsKernel";
        private const int _NfsPort = 2049;
        private const int _MountPort = 20048;
        private const int _NlmPort = 32803;
        private static readonly TimeSpan _ScriptTimeout = TimeSpan.FromMinutes(20);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = String.IsNullOrEmpty(Environment.GetEnvironmentVariable(ScriptVariable))
                ? "runs inside the kernel client container: tests/files/warden-nfs/run.sh"
                : null;
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden NFS with the Linux kernel client (FP9.6)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Linux", "The Linux kernel client mounts v3 (MOUNT, NLM), v4.0, v4.1, and v4.2 through Warden with a client certificate and with Kerberos tickets, sees only its tenant's containers, and is refused (and audited) where its role or tenant does not allow", LinuxAsync, null, skip)
                });
        }

        #endregion

        #region Private-Methods

        private static async Task LinuxAsync(CancellationToken ct)
        {
            string script = Environment.GetEnvironmentVariable(ScriptVariable)!;
            string directory = Environment.GetEnvironmentVariable(DirectoryVariable) ?? Path.Combine(Path.GetTempPath(), "px-warden-nfs-kernel");
            Directory.CreateDirectory(directory);
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(n =>
            {
                n.Hostname = "0.0.0.0";
                n.Port = _NfsPort;
                n.MountPort = _MountPort;
                n.LockManagerPort = _NlmPort;
            }, ct).ConfigureAwait(false))
            {
                WardenHarness h = f.Harness;
                Tenant a = await h.TenantAsync("kernel-a", ct).ConfigureAwait(false);
                Tenant b = await h.TenantAsync("kernel-b", ct).ConfigureAwait(false);
                CredentialSecret adminA = await h.CredentialAsync(a.Id, "admin@kernel-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret adminB = await h.CredentialAsync(b.Id, "admin@kernel-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret editor = await h.CredentialAsync(a.Id, "editor@kernel-a.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@kernel-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                await RestAsync(h, adminA, HttpMethod.Put, "/v1.0/containers", "{\"Name\":\"shop\"}", 201, ct).ConfigureAwait(false);
                await RestAsync(h, adminA, HttpMethod.Put, "/v1.0/containers", "{\"Name\":\"plans\"}", 201, ct).ConfigureAwait(false);
                await RestAsync(h, adminB, HttpMethod.Put, "/v1.0/containers", "{\"Name\":\"vault\"}", 201, ct).ConfigureAwait(false);
                WardenRestReply put = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/shop/object?key=readme.txt", WardenHarness.Headers(adminA), new StringContent("read me", Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                Check.True(put.Status == 200 || put.Status == 201, "seed readme.txt: " + put);
                await NoteAsync(h, adminA, "old note", ct).ConfigureAwait(false);
                await RestAsync(h, adminA, HttpMethod.Post, "/v1.0/containers/shop/snapshots", "{\"Name\":\"before\"}", 201, ct).ConfigureAwait(false);
                await NoteAsync(h, adminA, "new note", ct).ConfigureAwait(false);
                await RestAsync(h, adminB, HttpMethod.Put, "/v1.0/containers/vault/object?key=v.txt", "v", 201, ct).ConfigureAwait(false);
                await f.NfsAsync(a.Id, true, FileAuthModeEnum.Allowed, FileAuthModeEnum.Allowed, ct).ConfigureAwait(false);
                TenantFileProtocolsRequest sealedOnly = new TenantFileProtocolsRequest
                {
                    Nfs = new NfsTenantSettingsRequest { Enabled = true, Tls = FileAuthModeEnum.Allowed, Kerberos = FileAuthModeEnum.Allowed, KerberosMinimumFlavor = KerberosFlavorEnum.Krb5p }
                };
                await h.Server.FileProtocols!.UpdateAsync(b.Id, sealedOnly, ct).ConfigureAwait(false);
                string kdc = Environment.GetEnvironmentVariable(KdcVariable) ?? throw new InvalidOperationException(KdcVariable + " is not set");
                Check.True(KeyMaterial.TryDecode(h.Settings.Auth.SecretEncryptionKey, out byte[]? secretKey), "the harness has a secret key");
                KerberosRealmService realms = new KerberosRealmService(h.Server.Database!, new SecretProtector(secretKey!));
                string realmA = await RealmAsync(realms, a.Id, "A.PX.TEST", Path.Combine(kdc, "a.keytab"), ct).ConfigureAwait(false);
                await realms.MapAsync(a.Id, realmA, new KerberosPrincipalMapRequest { Principal = "alice", UserId = editor.Credential.UserId }, ct).ConfigureAwait(false);
                await realms.MapAsync(a.Id, realmA, new KerberosPrincipalMapRequest { Principal = "vera", UserId = viewer.Credential.UserId }, ct).ConfigureAwait(false);
                await realms.MapAsync(b.Id, await RealmAsync(realms, b.Id, "B.PX.TEST", Path.Combine(kdc, "b.keytab"), ct).ConfigureAwait(false), new KerberosPrincipalMapRequest { Principal = "bob", UserId = adminB.Credential.UserId }, ct).ConfigureAwait(false);

                await WriteIdentityAsync(f, editor.Credential, "editor", directory, ct).ConfigureAwait(false);
                await WriteIdentityAsync(f, viewer.Credential, "viewer", directory, ct).ConfigureAwait(false);
                await WriteIdentityAsync(f, adminB.Credential, "other", directory, ct).ConfigureAwait(false);
                await WriteIdentityAsync(f, adminA.Credential, "keeper", directory, ct).ConfigureAwait(false);

                long viewerFailures = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                long anonymousFailures = await h.FailuresAsync(null, ct).ConfigureAwait(false);
                int exit = await RunScriptAsync(script, directory, ct).ConfigureAwait(false);
                Check.Equal(0, exit, "every kernel check passed (see " + Path.Combine(directory, "checks.txt") + ")");

                await h.ExpectAuditedAsync(viewer.Credential.Id, viewerFailures, "the viewer's kernel write", ct).ConfigureAwait(false);
                await h.ExpectAuditedAsync(null, anonymousFailures, "the cleartext AUTH_SYS mount", ct).ConfigureAwait(false);
                WardenRestReply proof = await h.RestAsync(HttpMethod.Get, "/v1.0/containers/shop/object?key=proof/kernel.txt", WardenHarness.Headers(adminA), null, ct).ConfigureAwait(false);
                Check.Equal(200, proof.Status, "REST reads the kernel's write: " + proof);
                Check.Equal("written by the Linux kernel client\n", proof.Body, "the same bytes");
            }
        }

        private static async Task NoteAsync(WardenHarness h, CredentialSecret who, string text, CancellationToken ct)
        {
            WardenRestReply put = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/shop/object?key=old/note.txt", WardenHarness.Headers(who), new StringContent(text, Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
            Check.True(put.Status == 200 || put.Status == 201, "write old/note.txt: " + put);
        }

        private static async Task<string> RealmAsync(KerberosRealmService realms, string tenantId, string name, string keytab, CancellationToken ct)
        {
            KerberosRealm realm = await realms.CreateAsync(tenantId, new KerberosRealmRequest { Realm = name }, ct).ConfigureAwait(false);
            await realms.UploadKeytabAsync(tenantId, realm.Id, new KerberosKeytabRequest { KeytabBase64 = Convert.ToBase64String(await File.ReadAllBytesAsync(keytab, ct).ConfigureAwait(false)) }, ct).ConfigureAwait(false);
            return realm.Id;
        }

        private static async Task WriteIdentityAsync(WardenNfsFixture f, Credential credential, string name, string directory, CancellationToken ct)
        {
            X509Certificate2 certificate = (await f.RegisterAsync(credential, name, ct).ConfigureAwait(false)).Key;
            WardenNfsCertificates.WriteClient(certificate, Path.Combine(directory, name + ".pem"), Path.Combine(directory, name + ".key"));
        }

        private static async Task RestAsync(WardenHarness h, CredentialSecret who, HttpMethod method, string path, string json, int expected, CancellationToken ct)
        {
            WardenRestReply reply = await h.RestAsync(method, path, WardenHarness.Headers(who), json, ct).ConfigureAwait(false);
            Check.Equal(expected, reply.Status, method + " " + path + ": " + reply);
        }

        private static async Task<int> RunScriptAsync(string script, string directory, CancellationToken ct)
        {
            ProcessStartInfo start = new ProcessStartInfo("/bin/sh");
            start.ArgumentList.Add(script);
            start.Environment["PX_DIR"] = directory;
            start.Environment["PX_NFS_PORT"] = _NfsPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
            start.Environment["PX_MOUNT_PORT"] = _MountPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
            start.Environment["PX_NLM_PORT"] = _NlmPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
            start.UseShellExecute = false;
            using (Process process = Process.Start(start) ?? throw new InvalidOperationException("cannot start " + script))
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(_ScriptTimeout);
                try
                {
                    await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    process.Kill(true);
                    throw;
                }

                return process.ExitCode;
            }
        }

        #endregion
    }
}
