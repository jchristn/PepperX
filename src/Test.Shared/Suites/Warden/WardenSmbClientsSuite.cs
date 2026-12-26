namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Smb;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// FP10: Samba's <c>smbclient</c> and the Linux kernel client (<c>mount.cifs</c>) through Warden. Runs only inside the
    /// privileged container that <c>tests/files/warden-smb/run.sh</c> starts (it sets
    /// <c>PX_WARDEN_SMB_CLIENTS_SCRIPT</c>): starts Warden with SMB on port 445 in front of an in-process node, creates
    /// a tenant that requires encryption, one that prefers it, and one without it, and runs the script, which signs in with access keys and an
    /// SMB password and checks files, locks, roles, and tenant isolation. The case then checks the audit records and reads
    /// the kernel's write over REST.
    /// </summary>
    public static class WardenSmbClientsSuite
    {
        #region Public-Members

        /// <summary>
        /// Environment variable naming the script to run (set by the harness container).
        /// </summary>
        public const string ScriptVariable = "PX_WARDEN_SMB_CLIENTS_SCRIPT";

        /// <summary>
        /// Environment variable naming the directory for the results.
        /// </summary>
        public const string DirectoryVariable = "PX_WARDEN_SMB_CLIENTS_DIR";

        /// <summary>
        /// Environment variable naming the directory with the keytabs of the harness's KDC (<c>start-kdc.sh</c>).
        /// </summary>
        public const string KdcVariable = "PX_WARDEN_SMB_CLIENTS_KDC";

        #endregion

        #region Private-Members

        private const string _SuiteId = "WardenSmbClients";
        private const int _SmbPort = 445;
        private static readonly TimeSpan _ScriptTimeout = TimeSpan.FromMinutes(15);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = String.IsNullOrEmpty(Environment.GetEnvironmentVariable(ScriptVariable))
                ? "runs inside the SMB client container: tests/files/warden-smb/run.sh"
                : null;
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden SMB with smbclient and mount.cifs (FP10)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Linux", "smbclient and the Linux kernel client open a tenant's container through Warden with SMB 2.0.2 to 3.1.1, by access key, by SMB password, and by Kerberos ticket (smbclient), and are refused (and audited) where the role, the tenant, or the encryption policy does not allow", LinuxAsync, null, skip)
                });
        }

        #endregion

        #region Private-Methods

        private static async Task LinuxAsync(CancellationToken ct)
        {
            string script = Environment.GetEnvironmentVariable(ScriptVariable)!;
            string directory = Environment.GetEnvironmentVariable(DirectoryVariable) ?? Path.Combine(Path.GetTempPath(), "px-warden-smb-clients");
            Directory.CreateDirectory(directory);

            // Credentials stay inside the container: the results directory is the host's.
            string secrets = Path.Combine(Path.GetTempPath(), "px-warden-smb-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(secrets);
            try
            {
                await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(s =>
                {
                    s.DataPlane.Smb.Hostname = "0.0.0.0";
                    s.DataPlane.Smb.Port = _SmbPort;
                }, ct).ConfigureAwait(false))
                {
                    WardenHarness h = f.Harness;
                    Tenant a = await h.TenantAsync("clients-a", ct).ConfigureAwait(false);
                    Tenant b = await h.TenantAsync("clients-b", ct).ConfigureAwait(false);
                    Tenant plain = await h.TenantAsync("clients-plain", ct).ConfigureAwait(false);
                    CredentialSecret adminA = await h.CredentialAsync(a.Id, "admin@clients-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                    CredentialSecret adminB = await h.CredentialAsync(b.Id, "admin@clients-b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                    CredentialSecret adminPlain = await h.CredentialAsync(plain.Id, "admin@clients-plain.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                    CredentialSecret editor = await h.CredentialAsync(a.Id, "editor@clients-a.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                    CredentialSecret viewer = await h.CredentialAsync(a.Id, "viewer@clients-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                    await f.ContainerAsync(adminA, "shop", ct).ConfigureAwait(false);
                    await f.ContainerAsync(adminB, "vault", ct).ConfigureAwait(false);
                    await f.ContainerAsync(adminPlain, "open", ct).ConfigureAwait(false);
                    await f.PutAsync(adminA, "shop", "readme.txt", "read me", ct).ConfigureAwait(false);
                    await f.PutAsync(adminA, "shop", "old/note.txt", "old note", ct).ConfigureAwait(false);
                    WardenRestReply taken = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/shop/snapshots", WardenHarness.Headers(adminA), "{\"Name\":\"before\"}", ct).ConfigureAwait(false);
                    Check.Equal(201, taken.Status, "take a snapshot: " + taken);
                    string version = SmbPreviousVersions.TokenOf(JsonDocument.Parse(taken.Body).RootElement.GetProperty("AsOfUtc").GetDateTime().ToUniversalTime());
                    await f.PutAsync(adminA, "shop", "old/note.txt", "new note", ct).ConfigureAwait(false);
                    await f.SmbAsync(a.Id, true, true, true, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                    await f.SmbAsync(b.Id, true, true, false, SmbEncryptionEnum.Preferred, ct).ConfigureAwait(false);
                    await f.SmbAsync(plain.Id, true, true, false, SmbEncryptionEnum.Off, ct).ConfigureAwait(false);
                    string kdc = Environment.GetEnvironmentVariable(KdcVariable) ?? throw new InvalidOperationException(KdcVariable + " is not set");
                    await RealmAsync(f, a.Id, "A.PX.TEST", Path.Combine(kdc, "a.keytab"), "alice", editor.Credential.UserId, ct).ConfigureAwait(false);
                    await RealmAsync(f, b.Id, "B.PX.TEST", Path.Combine(kdc, "b.keytab"), "bob", adminB.Credential.UserId, ct).ConfigureAwait(false);
                    string password = Guid.NewGuid().ToString("N");
                    await f.ManageAsync(HttpMethod.Put, "/v1.0/tenants/" + a.Id + "/users/" + editor.Credential.UserId + "/smb-password", JsonSerializer.Serialize(new Dictionary<string, string> { ["password"] = password }), 200, ct).ConfigureAwait(false);

                    await WriteIdentityAsync(secrets, "editor", editor.Credential.AccessKey, editor.SecretKey, ct).ConfigureAwait(false);
                    await WriteIdentityAsync(secrets, "person", editor.Credential.UserId, password, ct).ConfigureAwait(false);
                    await WriteIdentityAsync(secrets, "viewer", viewer.Credential.AccessKey, viewer.SecretKey, ct).ConfigureAwait(false);
                    await WriteIdentityAsync(secrets, "keeper", adminA.Credential.AccessKey, adminA.SecretKey, ct).ConfigureAwait(false);
                    await WriteIdentityAsync(secrets, "other", adminB.Credential.AccessKey, adminB.SecretKey, ct).ConfigureAwait(false);
                    await WriteIdentityAsync(secrets, "plain", adminPlain.Credential.AccessKey, adminPlain.SecretKey, ct).ConfigureAwait(false);
                    await WriteIdentityAsync(secrets, "wrong", editor.Credential.AccessKey, "not the secret key", ct).ConfigureAwait(false);

                    long viewerFailures = await h.FailuresAsync(viewer.Credential.Id, ct).ConfigureAwait(false);
                    int exit = await RunScriptAsync(script, directory, secrets, version, ct).ConfigureAwait(false);
                    Check.Equal(0, exit, "every client check passed (see " + Path.Combine(directory, "checks.txt") + ")");

                    Check.NotNull(await f.AuditedAsync(a.Id, AuditEventTypeEnum.AuthFailure, "maps to no user", ct).ConfigureAwait(false), "the principal without a user is audited");
                    Check.NotNull(await f.AuditedAsync(a.Id, AuditEventTypeEnum.AuthFailure, "has no key of cifs/other-a.px.test", ct).ConfigureAwait(false), "and the ticket for the other host");
                    await h.ExpectAuditedAsync(viewer.Credential.Id, viewerFailures, "the viewer's write", ct).ConfigureAwait(false);
                    WardenRestReply proof = await f.GetAsync(adminA, "shop", "proof/kernel.txt", ct).ConfigureAwait(false);
                    Check.Equal(200, proof.Status, "REST reads the kernel's write: " + proof);
                    Check.Equal("written by the Linux kernel client\n", proof.Body, "the same bytes");
                }
            }
            finally
            {
                Directory.Delete(secrets, true);
            }
        }

        // Register a realm with the KDC's keytab, map one principal, and turn Kerberos on for the tenant.
        private static async Task RealmAsync(WardenSmbFixture f, string tenantId, string realm, string keytab, string principal, string userId, CancellationToken ct)
        {
            string tenant = "/v1.0/tenants/" + tenantId;
            WardenRestReply created = await f.ManageAsync(HttpMethod.Put, tenant + "/kerberos-realms", JsonSerializer.Serialize(new { realm = realm }), 201, ct).ConfigureAwait(false);
            string path = tenant + "/kerberos-realms/" + JsonDocument.Parse(created.Body).RootElement.GetProperty("id").GetString();
            await f.ManageAsync(HttpMethod.Put, path + "/keytab", JsonSerializer.Serialize(new { keytabBase64 = Convert.ToBase64String(await File.ReadAllBytesAsync(keytab, ct).ConfigureAwait(false)) }), 200, ct).ConfigureAwait(false);
            await f.ManageAsync(HttpMethod.Put, path + "/principals", JsonSerializer.Serialize(new { principal = principal, userId = userId }), 201, ct).ConfigureAwait(false);
            await f.ManageAsync(HttpMethod.Put, tenant + "/file-protocols", "{\"smb\":{\"kerberos\":true}}", 200, ct).ConfigureAwait(false);
        }

        private static async Task WriteIdentityAsync(string directory, string name, string user, string password, CancellationToken ct)
        {
            string path = Path.Combine(directory, name);
            await File.WriteAllTextAsync(path, "username=" + user + "\npassword=" + password + "\n", ct).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        private static async Task<int> RunScriptAsync(string script, string directory, string secrets, string version, CancellationToken ct)
        {
            ProcessStartInfo start = new ProcessStartInfo("/bin/sh");
            start.ArgumentList.Add(script);
            start.Environment["PX_DIR"] = directory;
            start.Environment["PX_SECRETS"] = secrets;
            start.Environment["PX_VERSION"] = version;
            start.Environment["PX_SMB_PORT"] = _SmbPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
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
