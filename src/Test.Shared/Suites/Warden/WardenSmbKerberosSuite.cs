namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Client;
    using OpenCIFS.Protocol;
    using OpenCIFS.Security;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// Kerberos sign-in to Warden's SMB listener (archive/FILE_PROTOCOLS_PLAN.md FP10.2b), with tickets the tests make themselves
    /// (<see cref="TestKerberosRealm"/>), the ones no KDC would give included. Tickets of a real MIT KDC are used by
    /// <see cref="WardenSmbClientsSuite"/>.
    /// </summary>
    public static class WardenSmbKerberosSuite
    {
        private const string _SuiteId = "WardenSmbKerberos";
        private const string _Service = "cifs/warden.example";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden SMB with Kerberos (FP10.2b)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "SignIn", "A ticket for a principal that maps to a user signs in as that user, with every AES type, by explicit mapping and by rule, encrypted or SMB 2.1 signed; the user's roles decide; it signs in again; NTLM keeps working beside it", SignInAsync),
                    new TestCaseDescriptor(_SuiteId, "Refused", "An unmapped principal, a disabled user, an expired ticket, a ticket made with another key, for another service, or of an unknown realm, and a tenant without the method are refused, and each is audited with its reason", RefusedAsync),
                    new TestCaseDescriptor(_SuiteId, "Tenants", "A tenant that holds a realm's keytab cannot make a ticket that names another tenant's user; a session does not sign in again as another tenant's", TenantsAsync),
                    new TestCaseDescriptor(_SuiteId, "Revoked", "Disabling the user, removing the mapping, disabling the realm, removing its keytab, and turning the method off end open sessions; a new keytab does not", RevokedAsync),
                    new TestCaseDescriptor(_SuiteId, "Replay", "A recorded sign-in sent again on another connection is refused", ReplayAsync),
                    new TestCaseDescriptor(_SuiteId, "SystemOff", "Without Kerberos in files.allowedSmbMethods the listener does not accept tickets, and access keys still sign in", SystemOffAsync)
                });
        }

        private static async Task SignInAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                (Tenant tenant, CredentialSecret admin) = await TenantAsync(f, "krb-a", ct).ConfigureAwait(false);
                User ada = await f.Harness.UserAsync(tenant.Id, "ada@alpha.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                User vera = await f.Harness.UserAsync(tenant.Id, "vera@alpha.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                foreach (KerberosEncryptionType type in new[] { KerberosEncryptionType.Aes256CtsHmacSha196, KerberosEncryptionType.Aes128CtsHmacSha196, KerberosEncryptionType.Aes256CtsHmacSha384192, KerberosEncryptionType.Aes128CtsHmacSha256128 })
                {
                    TestKerberosRealm each = new TestKerberosRealm("R" + (int)type + ".EXAMPLE", _Service, type);
                    string id = await RealmAsync(f, tenant.Id, each, null, ct).ConfigureAwait(false);
                    await MapAsync(f, tenant.Id, id, "ada", ada.Id, ct).ConfigureAwait(false);
                    await using (SmbTestClient c = await ConnectAsync(f, each.Credential("ada"), ct).ConfigureAwait(false)) Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), type + " reads");
                }

                TestKerberosRealm realm = new TestKerberosRealm("ALPHA.EXAMPLE", _Service);
                await RealmAsync(f, tenant.Id, realm, "alpha.example", ct).ConfigureAwait(false);
                await using (SmbTestClient c = await ConnectAsync(f, realm.Credential("ada"), ct).ConfigureAwait(false))
                {
                    Check.True(c.Connection.Session.IsSessionEncryptionRequired, "the session is encrypted");
                    await c.WriteAtAsync("by-ada.txt", 0, Encoding.UTF8.GetBytes("ada"), ct).ConfigureAwait(false);
                    await c.Connection.ReauthenticateAsync(realm.Credential("ada"), ct).ConfigureAwait(false);
                    Check.Equal("ada", await TextAsync(c, "by-ada.txt", ct).ConfigureAwait(false), "it reads after it signed in again");
                }

                Check.Equal("ada", (await f.GetAsync(admin, "open", "by-ada.txt", ct).ConfigureAwait(false)).Body, "the write shows over REST");
                await using (SmbTestClient c = await ConnectAsync(f, realm.Credential("ada"), ct, SmbDialect.Smb21).ConfigureAwait(false)) Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "SMB 2.1, signed");
                await using (SmbTestClient c = await ConnectAsync(f, realm.Credential("vera"), ct).ConfigureAwait(false))
                {
                    Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "a viewer reads");
                    await WardenSmbFixture.RefusedAsync(() => c.WriteAtAsync("k", 0, Encoding.UTF8.GetBytes("x"), ct), NtStatus.AccessDenied, "and does not write").ConfigureAwait(false);
                }

                await using (SmbTestClient c = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false)) Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "an access key beside it");
            }
        }

        private static async Task RefusedAsync(CancellationToken ct)
        {
            // The failures come from one address: more of them than the default limit allows.
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(s => s.Auth.LoginRateLimitAttempts = 1000, ct).ConfigureAwait(false))
            {
                (Tenant tenant, _) = await TenantAsync(f, "krb-a", ct).ConfigureAwait(false);
                User ada = await f.Harness.UserAsync(tenant.Id, "ada@alpha.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                User gone = await f.Harness.UserAsync(tenant.Id, "gone@alpha.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await f.ManageAsync(HttpMethod.Put, "/v1.0/tenants/" + tenant.Id + "/users/" + gone.Id, "{\"active\":false}", 200, ct).ConfigureAwait(false);
                TestKerberosRealm realm = new TestKerberosRealm("ALPHA.EXAMPLE", _Service);
                string id = await RealmAsync(f, tenant.Id, realm, null, ct).ConfigureAwait(false);
                await MapAsync(f, tenant.Id, id, "ada", ada.Id, ct).ConfigureAwait(false);
                await MapAsync(f, tenant.Id, id, "gone", gone.Id, ct).ConfigureAwait(false);
                await using (SmbTestClient c = await ConnectAsync(f, realm.Credential("ada"), ct).ConfigureAwait(false)) await TextAsync(c, "k", ct).ConfigureAwait(false);

                await RefusedAsync(f, realm.Credential("nobody"), tenant.Id, "maps to no user", ct).ConfigureAwait(false);
                await RefusedAsync(f, realm.Credential("gone"), tenant.Id, "user", ct).ConfigureAwait(false);
                await RefusedAsync(f, realm.Credential("ada", null, TimeSpan.FromHours(1)), null, "expired", ct).ConfigureAwait(false);
                await RefusedAsync(f, new TestKerberosRealm("ALPHA.EXAMPLE", _Service).Credential("ada"), null, "decrypt", ct).ConfigureAwait(false);
                await RefusedAsync(f, new TestKerberosRealm("ALPHA.EXAMPLE", "nfs/warden.example").Credential("ada"), null, "not for a cifs/ service", ct, NtStatus.SecNoCredentials).ConfigureAwait(false);
                await RefusedAsync(f, new TestKerberosRealm("ALPHA.EXAMPLE", "cifs/other.example").Credential("ada"), tenant.Id, "has no key of cifs/other.example", ct, NtStatus.SecNoCredentials).ConfigureAwait(false);
                await RefusedAsync(f, new TestKerberosRealm("BETA.EXAMPLE", _Service).Credential("ada"), null, "BETA.EXAMPLE is not registered", ct, NtStatus.SecNoCredentials).ConfigureAwait(false);
                await PolicyAsync(f, tenant.Id, false, ct).ConfigureAwait(false);
                await RefusedAsync(f, realm.Credential("ada"), tenant.Id, "does not accept Kerberos", ct, NtStatus.SecNoCredentials).ConfigureAwait(false);
            }
        }

        private static async Task TenantsAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                (Tenant a, _) = await TenantAsync(f, "krb-a", ct).ConfigureAwait(false);
                (Tenant b, _) = await TenantAsync(f, "krb-b", ct).ConfigureAwait(false);
                User ada = await f.Harness.UserAsync(a.Id, "ada@alpha.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                User bob = await f.Harness.UserAsync(b.Id, "bob@beta.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                TestKerberosRealm alpha = new TestKerberosRealm("ALPHA.EXAMPLE", _Service);
                TestKerberosRealm beta = new TestKerberosRealm("BETA.EXAMPLE", _Service);
                TestKerberosRealm trusted = new TestKerberosRealm("SUB.ALPHA.EXAMPLE", _Service);
                await MapAsync(f, a.Id, await RealmAsync(f, a.Id, alpha, null, ct).ConfigureAwait(false), "ada", ada.Id, ct).ConfigureAwait(false);
                await MapAsync(f, b.Id, await RealmAsync(f, b.Id, beta, null, ct).ConfigureAwait(false), "bob", bob.Id, ct).ConfigureAwait(false);
                await RealmAsync(f, a.Id, trusted, null, ct).ConfigureAwait(false);

                await using (SmbTestClient c = await ConnectAsync(f, beta.Credential("bob"), ct).ConfigureAwait(false)) await TextAsync(c, "k", ct).ConfigureAwait(false);
                await RefusedAsync(f, beta.Credential("ada", "ALPHA.EXAMPLE"), b.Id, "names a client of realm ALPHA.EXAMPLE", ct).ConfigureAwait(false);
                await using (SmbTestClient c = await ConnectAsync(f, trusted.Credential("ada", "ALPHA.EXAMPLE"), ct).ConfigureAwait(false)) Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "a realm of the same tenant may name a client of its other realm");

                await using (SmbTestClient c = await ConnectAsync(f, alpha.Credential("ada"), ct).ConfigureAwait(false))
                {
                    await Check.ThrowsAsync<OpenCifsClientException>(() => c.Connection.ReauthenticateAsync(beta.Credential("bob"), ct), "a session signs in again as another tenant's").ConfigureAwait(false);
                    Check.NotNull(await f.AuditedAsync(b.Id, AuditEventTypeEnum.AuthFailure, "belongs to another tenant", ct).ConfigureAwait(false), "and that is audited");
                }
            }
        }

        private static async Task RevokedAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                (Tenant tenant, _) = await TenantAsync(f, "krb-a", ct).ConfigureAwait(false);
                User ada = await f.Harness.UserAsync(tenant.Id, "ada@alpha.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                TestKerberosRealm realm = new TestKerberosRealm("ALPHA.EXAMPLE", _Service);
                string id = await RealmAsync(f, tenant.Id, realm, null, ct).ConfigureAwait(false);
                string map = await MapAsync(f, tenant.Id, id, "ada", ada.Id, ct).ConfigureAwait(false);
                string path = "/v1.0/tenants/" + tenant.Id + "/kerberos-realms/" + id;

                // One client watches the rotation: its ticket was made with the old key, which only a new sign-in needs.
                await using (SmbTestClient c = await ConnectAsync(f, realm.Credential("ada"), ct).ConfigureAwait(false))
                {
                    TestKerberosRealm rotated = new TestKerberosRealm("ALPHA.EXAMPLE", _Service);
                    await KeytabAsync(f, path, rotated, ct).ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                    Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "a new keytab leaves the session");
                    realm = rotated;
                }

                await EndsAsync(f, realm, "disabling the user", () => f.ManageAsync(HttpMethod.Put, "/v1.0/tenants/" + tenant.Id + "/users/" + ada.Id, "{\"active\":false}", 200, ct), ct).ConfigureAwait(false);
                await f.ManageAsync(HttpMethod.Put, "/v1.0/tenants/" + tenant.Id + "/users/" + ada.Id, "{\"active\":true}", 200, ct).ConfigureAwait(false);
                await EndsAsync(f, realm, "removing the mapping", () => f.ManageAsync(HttpMethod.Delete, path + "/principals/" + map, null, 204, ct), ct).ConfigureAwait(false);
                await MapAsync(f, tenant.Id, id, "ada", ada.Id, ct).ConfigureAwait(false);
                await EndsAsync(f, realm, "disabling the realm", () => f.ManageAsync(HttpMethod.Put, path, "{\"active\":false}", 200, ct), ct).ConfigureAwait(false);
                await f.ManageAsync(HttpMethod.Put, path, "{\"active\":true}", 200, ct).ConfigureAwait(false);
                await EndsAsync(f, realm, "removing the keytab", () => f.ManageAsync(HttpMethod.Delete, path + "/keytab", null, 204, ct), ct).ConfigureAwait(false);
                await KeytabAsync(f, path, realm, ct).ConfigureAwait(false);
                await EndsAsync(f, realm, "turning Kerberos off", () => PolicyAsync(f, tenant.Id, false, ct), ct).ConfigureAwait(false);
            }
        }

        private static async Task ReplayAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                (Tenant tenant, _) = await TenantAsync(f, "krb-a", ct).ConfigureAwait(false);
                User ada = await f.Harness.UserAsync(tenant.Id, "ada@alpha.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                TestKerberosRealm realm = new TestKerberosRealm("ALPHA.EXAMPLE", _Service);
                await MapAsync(f, tenant.Id, await RealmAsync(f, tenant.Id, realm, null, ct).ConfigureAwait(false), "ada", ada.Id, ct).ConfigureAwait(false);

                // Between the client and Warden: keep the two messages up to the sign-in, NEGOTIATE and SESSION_SETUP.
                List<byte[]> recorded = new List<byte[]>();
                TcpListener middle = new TcpListener(IPAddress.Loopback, 0);
                middle.Start();
                try
                {
                    Task<SmbTestClient> connecting = SmbTestClient.ConnectAsync(((IPEndPoint)middle.LocalEndpoint).Port, "open", realm.Credential("ada"), false, ct);
                    using (TcpClient client = await middle.AcceptTcpClientAsync(ct).ConfigureAwait(false))
                    using (TcpClient server = new TcpClient())
                    {
                        await server.ConnectAsync(IPAddress.Loopback, f.Port, ct).ConfigureAwait(false);
                        for (int i = 0; i < 2; i++)
                        {
                            byte[] message = await FrameAsync(client.GetStream(), ct).ConfigureAwait(false);
                            recorded.Add(message);
                            await server.GetStream().WriteAsync(message, ct).ConfigureAwait(false);
                            await client.GetStream().WriteAsync(await FrameAsync(server.GetStream(), ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                        }

                        Task up = client.GetStream().CopyToAsync(server.GetStream(), ct);
                        Task down = server.GetStream().CopyToAsync(client.GetStream(), ct);
                        await using (SmbTestClient c = await connecting.ConfigureAwait(false)) Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "the recorded client signed in");
                        await Task.WhenAny(up, down).ConfigureAwait(false);
                    }
                }
                finally
                {
                    middle.Stop();
                }

                using (TcpClient thief = new TcpClient())
                {
                    await thief.ConnectAsync(IPAddress.Loopback, f.Port, ct).ConfigureAwait(false);
                    byte[] answer = Array.Empty<byte>();
                    foreach (byte[] message in recorded)
                    {
                        await thief.GetStream().WriteAsync(message, ct).ConfigureAwait(false);
                        answer = await FrameAsync(thief.GetStream(), ct).ConfigureAwait(false);
                    }

                    // The status is at offset 8 of the SMB2 header, after the 4 bytes of the frame.
                    Check.Equal((uint)NtStatus.LogonFailure, BinaryPrimitives.ReadUInt32LittleEndian(answer.AsSpan(12)), "the same ticket and authenticator again");
                }

                Check.NotNull(await f.AuditedAsync(null, AuditEventTypeEnum.AuthFailure, "already used", ct).ConfigureAwait(false), "and it is audited");
            }
        }

        private static async Task SystemOffAsync(CancellationToken ct)
        {
            await using (WardenSmbFixture f = await WardenSmbFixture.StartAsync(s => s.Files.AllowedSmbMethods = new List<SmbAuthMethodEnum> { SmbAuthMethodEnum.AccessKey }, ct).ConfigureAwait(false))
            {
                Tenant tenant = await f.Harness.TenantAsync("krb-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await f.Harness.CredentialAsync(tenant.Id, "admin@krb-a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
                await f.PutAsync(admin, "open", "k", "v", ct).ConfigureAwait(false);
                WardenRestReply refused = await f.ManageAsync(HttpMethod.Put, "/v1.0/tenants/" + tenant.Id + "/file-protocols", "{\"smb\":{\"enabled\":true,\"accessKey\":true,\"kerberos\":true}}", 400, ct).ConfigureAwait(false);
                Check.True(refused.Body.Contains("Kerberos", StringComparison.OrdinalIgnoreCase), "the refusal names Kerberos: " + refused);
                await f.SmbAsync(tenant.Id, true, true, false, SmbEncryptionEnum.Required, ct).ConfigureAwait(false);
                TestKerberosRealm realm = new TestKerberosRealm("ALPHA.EXAMPLE", _Service);
                await RealmAsync(f, tenant.Id, realm, null, ct).ConfigureAwait(false);
                await Check.ThrowsAsync<OpenCifsClientException>(async () => await (await ConnectAsync(f, realm.Credential("ada"), ct).ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false), "a ticket").ConfigureAwait(false);
                await using (SmbTestClient c = await f.ConnectAsync(admin, "open", ct).ConfigureAwait(false)) Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "an access key");
            }
        }

        // A tenant with SMB on for access keys and Kerberos, and a container "open" with an object "k".
        private static async Task<(Tenant Tenant, CredentialSecret Admin)> TenantAsync(WardenSmbFixture f, string name, CancellationToken ct)
        {
            Tenant tenant = await f.Harness.TenantAsync(name, ct).ConfigureAwait(false);
            CredentialSecret admin = await f.Harness.CredentialAsync(tenant.Id, "admin@" + name + ".example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
            await f.ContainerAsync(admin, "open", ct).ConfigureAwait(false);
            await f.PutAsync(admin, "open", "k", "v", ct).ConfigureAwait(false);
            await PolicyAsync(f, tenant.Id, true, ct).ConfigureAwait(false);
            return (tenant, admin);
        }

        private static Task PolicyAsync(WardenSmbFixture f, string tenantId, bool kerberos, CancellationToken ct)
        {
            return f.ManageAsync(HttpMethod.Put, "/v1.0/tenants/" + tenantId + "/file-protocols", "{\"smb\":{\"enabled\":true,\"accessKey\":true,\"kerberos\":" + (kerberos ? "true" : "false") + ",\"encryption\":\"required\"}}", 200, ct);
        }

        private static async Task<string> RealmAsync(WardenSmbFixture f, string tenantId, TestKerberosRealm realm, string? domain, CancellationToken ct)
        {
            string path = "/v1.0/tenants/" + tenantId + "/kerberos-realms";
            string body = domain == null
                ? JsonSerializer.Serialize(new { realm = realm.Name })
                : JsonSerializer.Serialize(new { realm = realm.Name, mappingRule = "nameAtDomain", mappingDomain = domain });
            WardenRestReply created = await f.ManageAsync(HttpMethod.Put, path, body, 201, ct).ConfigureAwait(false);
            string id = JsonDocument.Parse(created.Body).RootElement.GetProperty("id").GetString()!;
            await KeytabAsync(f, path + "/" + id, realm, ct).ConfigureAwait(false);
            return id;
        }

        private static Task KeytabAsync(WardenSmbFixture f, string path, TestKerberosRealm realm, CancellationToken ct)
        {
            return f.ManageAsync(HttpMethod.Put, path + "/keytab", JsonSerializer.Serialize(new { keytabBase64 = Convert.ToBase64String(realm.Keytab) }), 200, ct);
        }

        private static async Task<string> MapAsync(WardenSmbFixture f, string tenantId, string realmId, string principal, string userId, CancellationToken ct)
        {
            WardenRestReply mapped = await f.ManageAsync(HttpMethod.Put, "/v1.0/tenants/" + tenantId + "/kerberos-realms/" + realmId + "/principals", JsonSerializer.Serialize(new { principal = principal, userId = userId }), 201, ct).ConfigureAwait(false);
            return JsonDocument.Parse(mapped.Body).RootElement.GetProperty("id").GetString()!;
        }

        private static Task<SmbTestClient> ConnectAsync(WardenSmbFixture f, OpenCifsClientCredential credential, CancellationToken ct, SmbDialect dialect = SmbDialect.Smb311)
        {
            return SmbTestClient.ConnectAsync(f.Port, "open", credential, false, ct, dialect);
        }

        private static async Task RefusedAsync(WardenSmbFixture f, OpenCifsClientCredential credential, string? tenantId, string reason, CancellationToken ct, NtStatus status = NtStatus.LogonFailure)
        {
            await WardenSmbFixture.RefusedAsync(() => ConnectAsync(f, credential, ct), status, reason).ConfigureAwait(false);
            AuditRecord? record = await f.AuditedAsync(tenantId, AuditEventTypeEnum.AuthFailure, reason, ct).ConfigureAwait(false);
            Check.NotNull(record, "audited: " + reason);
            Check.Equal("127.0.0.1", record!.SourceIp, "with the client's address: " + reason);
        }

        private static async Task EndsAsync(WardenSmbFixture f, TestKerberosRealm realm, string what, Func<Task> change, CancellationToken ct)
        {
            await using (SmbTestClient c = await ConnectAsync(f, realm.Credential("ada"), ct).ConfigureAwait(false))
            {
                Check.Equal("v", await TextAsync(c, "k", ct).ConfigureAwait(false), "before " + what);
                await change().ConfigureAwait(false);
                await WardenSmbFixture.BecomesRefusedAsync(() => TextAsync(c, "k", ct), NtStatus.AccessDenied, what + " ends the session", ct).ConfigureAwait(false);
            }
        }

        // One message with its 4-byte length (direct TCP).
        private static async Task<byte[]> FrameAsync(Stream stream, CancellationToken ct)
        {
            byte[] head = new byte[4];
            await stream.ReadExactlyAsync(head, ct).ConfigureAwait(false);
            byte[] frame = new byte[4 + (BinaryPrimitives.ReadInt32BigEndian(head) & 0xFFFFFF)];
            head.CopyTo(frame, 0);
            await stream.ReadExactlyAsync(frame.AsMemory(4), ct).ConfigureAwait(false);
            return frame;
        }

        private static async Task<string> TextAsync(SmbTestClient client, string path, CancellationToken ct)
        {
            return Encoding.UTF8.GetString(await client.Share.Files.ReadAllBytesAsync(path, ct).ConfigureAwait(false));
        }
    }
}
