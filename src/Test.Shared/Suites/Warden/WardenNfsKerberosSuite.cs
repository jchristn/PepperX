namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Security.Cryptography.X509Certificates;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Rpc.Security.Kerberos;
    using OpenNFS.Rpc.Security.RpcSecGss;
    using OpenNFS.Server;
    using PepperX.Core.Enums;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using Test.Shared.FileProtocols;
    using Touchstone.Core;

    /// <summary>
    /// Kerberos sign-in to Warden over NFS (archive/FILE_PROTOCOLS_PLAN.md FP9.2a) with tickets made in the test. Tickets of an MIT KDC and the
    /// Linux kernel's client are in tests/files/warden-nfs.
    /// </summary>
    public static class WardenNfsKerberosSuite
    {
        private const string _SuiteId = "WardenNfsKerberos";
        private const string _Service = "nfs/warden.example";
        private const uint _AccessDenied = 13;
        private const uint _Stale = 70;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden NFS with Kerberos (FP9.2a)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "SignIn", "A ticket for a principal that maps to a user mounts and reads as that user, with every AES type and with krb5, krb5i, and krb5p; the user's roles decide", SignInAsync),
                    new TestCaseDescriptor(_SuiteId, "Refused", "An unmapped principal, a disabled user, an expired ticket, a ticket made with another key, for another service, or of an unknown realm, and a tenant without the method are refused, and each is audited with its reason", RefusedAsync),
                    new TestCaseDescriptor(_SuiteId, "Tenants", "Two tenants map the same principal name: each ticket opens its own tenant's containers only, and a tenant that holds a realm's keytab cannot make a ticket that names another tenant's user", TenantsAsync),
                    new TestCaseDescriptor(_SuiteId, "ServiceRealm", "What was cached for a principal is not used for the same principal in another realm's ticket, whatever the names contain", ServiceRealmAsync),
                    new TestCaseDescriptor(_SuiteId, "EveryCall", "In a context that is open already: krb5 and krb5i are refused when the tenant asks for krb5p, and disabling the user, removing the mapping, disabling the realm, removing its keytab, and turning the method or NFS off end the access", EveryCallAsync),
                    new TestCaseDescriptor(_SuiteId, "Both", "A tenant that requires Kerberos and a certificate takes a ticket only inside TLS with a certificate registered in the same tenant; one that requires Kerberos takes no certificate alone", BothAsync),
                    new TestCaseDescriptor(_SuiteId, "Replay", "A recorded sign-in sent again is refused and audited, and a recorded call sent again is not answered", ReplayAsync),
                    new TestCaseDescriptor(_SuiteId, "SystemOff", "Without Kerberos in files.allowedNfsMethods no ticket is accepted", SystemOffAsync)
                });
        }

        private static async Task SignInAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant tenant = await TenantAsync(f, "krb-a", "alpha", ct).ConfigureAwait(false);
                User ada = await f.Harness.UserAsync(tenant.Id, "ada@alpha.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await f.Harness.UserAsync(tenant.Id, "vera@alpha.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                foreach (KerberosEncryptionType type in new[] { KerberosEncryptionType.Aes256CtsHmacSha196, KerberosEncryptionType.Aes128CtsHmacSha196, KerberosEncryptionType.Aes256CtsHmacSha384192, KerberosEncryptionType.Aes128CtsHmacSha256128 })
                {
                    NfsKerberosRealm each = new NfsKerberosRealm("R" + (int)type + ".EXAMPLE", _Service, type);
                    await MapAsync(f, tenant.Id, await RealmAsync(f, tenant.Id, each, null, ct).ConfigureAwait(false), "ada", ada.Id, ct).ConfigureAwait(false);
                    await using (Mounted m = await MountAsync(f, each.Issue("ada"), ct).ConfigureAwait(false)) Check.Equal("alpha", await m.TextAsync(RpcSecGssService.Privacy, ct).ConfigureAwait(false), type + " reads");
                }

                NfsKerberosRealm realm = new NfsKerberosRealm("ALPHA.EXAMPLE", _Service);
                await RealmAsync(f, tenant.Id, realm, "alpha.example", ct).ConfigureAwait(false);
                await using (Mounted m = await MountAsync(f, realm.Issue("ada"), ct).ConfigureAwait(false))
                {
                    foreach (RpcSecGssService service in new[] { RpcSecGssService.None, RpcSecGssService.Integrity, RpcSecGssService.Privacy })
                    {
                        Check.Equal(0u, await m.Nfs.WriteAsync(m.File, "by " + service, service, ct).ConfigureAwait(false), "an editor writes with " + service);
                        Check.Equal("by " + service, (await m.TextAsync(service, ct).ConfigureAwait(false)).Substring(0, 3 + service.ToString().Length), "and reads with " + service);
                    }
                }

                await using (Mounted m = await MountAsync(f, realm.Issue("vera"), ct).ConfigureAwait(false))
                {
                    Check.True((await m.TextAsync(RpcSecGssService.Integrity, ct).ConfigureAwait(false)).StartsWith("by", StringComparison.Ordinal), "a viewer reads");
                    Check.Equal(_AccessDenied, await m.Nfs.WriteAsync(m.File, "x", RpcSecGssService.Integrity, ct).ConfigureAwait(false), "and does not write");
                }
            }
        }

        private static async Task RefusedAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant tenant = await TenantAsync(f, "krb-a", "alpha", ct).ConfigureAwait(false);
                User ada = await f.Harness.UserAsync(tenant.Id, "ada@alpha.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                User gone = await f.Harness.UserAsync(tenant.Id, "gone@alpha.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await ManageAsync(f, HttpMethod.Put, "/v1.0/tenants/" + tenant.Id + "/users/" + gone.Id, "{\"active\":false}", 200, ct).ConfigureAwait(false);
                NfsKerberosRealm realm = new NfsKerberosRealm("ALPHA.EXAMPLE", _Service);
                string id = await RealmAsync(f, tenant.Id, realm, null, ct).ConfigureAwait(false);
                await MapAsync(f, tenant.Id, id, "ada", ada.Id, ct).ConfigureAwait(false);
                await MapAsync(f, tenant.Id, id, "gone", gone.Id, ct).ConfigureAwait(false);
                await using (Mounted m = await MountAsync(f, realm.Issue("ada"), ct).ConfigureAwait(false)) await m.TextAsync(RpcSecGssService.None, ct).ConfigureAwait(false);

                await RefusedAsync(f, realm.Issue("nobody"), tenant.Id, "maps to no user", RpcSecGssMajorStatus.Failure, ct).ConfigureAwait(false);
                await RefusedAsync(f, realm.Issue("gone"), tenant.Id, "maps to a disabled user", RpcSecGssMajorStatus.Failure, ct).ConfigureAwait(false);
                await RefusedAsync(f, realm.Issue("ada", null, TimeSpan.FromHours(1)), null, "expired", RpcSecGssMajorStatus.CredentialsExpired, ct).ConfigureAwait(false);
                await RefusedAsync(f, new NfsKerberosRealm("ALPHA.EXAMPLE", _Service).Issue("ada"), null, "does not decrypt", RpcSecGssMajorStatus.BadSignature, ct).ConfigureAwait(false);
                await RefusedAsync(f, new NfsKerberosRealm("ALPHA.EXAMPLE", "cifs/warden.example").Issue("ada"), null, "not for an nfs/ service", RpcSecGssMajorStatus.NoCredentials, ct).ConfigureAwait(false);
                await RefusedAsync(f, new NfsKerberosRealm("ALPHA.EXAMPLE", "nfs/other.example").Issue("ada"), tenant.Id, "has no key of nfs/other.example", RpcSecGssMajorStatus.NoCredentials, ct).ConfigureAwait(false);
                await RefusedAsync(f, new NfsKerberosRealm("BETA.EXAMPLE", _Service).Issue("ada"), null, "BETA.EXAMPLE is not registered", RpcSecGssMajorStatus.NoCredentials, ct).ConfigureAwait(false);
                await PolicyAsync(f, tenant.Id, true, "allowed", "off", "krb5", ct).ConfigureAwait(false);
                await RefusedAsync(f, realm.Issue("ada"), tenant.Id, "does not accept Kerberos", RpcSecGssMajorStatus.NoCredentials, ct).ConfigureAwait(false);
                await PolicyAsync(f, tenant.Id, false, "allowed", "allowed", "krb5", ct).ConfigureAwait(false);
                await RefusedAsync(f, realm.Issue("ada"), tenant.Id, "does not offer NFS", RpcSecGssMajorStatus.NoCredentials, ct).ConfigureAwait(false);
            }
        }

        private static async Task TenantsAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant a = await TenantAsync(f, "krb-a", "alpha", ct).ConfigureAwait(false);
                Tenant b = await TenantAsync(f, "krb-b", "beta", ct).ConfigureAwait(false);
                User adaA = await f.Harness.UserAsync(a.Id, "ada@alpha.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                User adaB = await f.Harness.UserAsync(b.Id, "ada@beta.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                NfsKerberosRealm alpha = new NfsKerberosRealm("ALPHA.EXAMPLE", _Service);
                NfsKerberosRealm beta = new NfsKerberosRealm("BETA.EXAMPLE", _Service);
                NfsKerberosRealm trusted = new NfsKerberosRealm("SUB.ALPHA.EXAMPLE", _Service);
                await MapAsync(f, a.Id, await RealmAsync(f, a.Id, alpha, null, ct).ConfigureAwait(false), "ada", adaA.Id, ct).ConfigureAwait(false);
                await MapAsync(f, b.Id, await RealmAsync(f, b.Id, beta, null, ct).ConfigureAwait(false), "ada", adaB.Id, ct).ConfigureAwait(false);
                await RealmAsync(f, a.Id, trusted, null, ct).ConfigureAwait(false);

                await using (Mounted ma = await MountAsync(f, alpha.Issue("ada"), ct).ConfigureAwait(false))
                await using (Mounted mb = await MountAsync(f, beta.Issue("ada"), ct).ConfigureAwait(false))
                {
                    for (int i = 0; i < 2; i++)
                    {
                        Check.Equal("alpha", await ma.TextAsync(RpcSecGssService.Integrity, ct).ConfigureAwait(false), "alpha's ada");
                        Check.Equal("beta", await mb.TextAsync(RpcSecGssService.Integrity, ct).ConfigureAwait(false), "beta's ada, by the same name");
                    }

                    Check.Equal(_Stale, (await mb.Nfs.ReadAsync(ma.File, RpcSecGssService.Integrity, ct).ConfigureAwait(false)).Status, "another tenant's handle is stale");
                    Check.Equal(_Stale, await mb.Nfs.WriteAsync(ma.File, "x", RpcSecGssService.Integrity, ct).ConfigureAwait(false), "and is not written");
                }

                // Each holds its own keytab, and with it can name anyone and any realm.
                await RefusedAsync(f, beta.Issue("ada", "ALPHA.EXAMPLE"), b.Id, "names a client of realm ALPHA.EXAMPLE", RpcSecGssMajorStatus.Failure, ct).ConfigureAwait(false);
                await RefusedAsync(f, alpha.Issue("ada", "BETA.EXAMPLE"), a.Id, "names a client of realm BETA.EXAMPLE", RpcSecGssMajorStatus.Failure, ct).ConfigureAwait(false);
                await RefusedAsync(f, beta.Issue("ada", "ALPHA.EXAMPLE", null, "ALPHA.EXAMPLE"), null, "does not decrypt", RpcSecGssMajorStatus.BadSignature, ct).ConfigureAwait(false);
                await using (Mounted m = await MountAsync(f, trusted.Issue("ada", "ALPHA.EXAMPLE"), ct).ConfigureAwait(false)) Check.Equal("alpha", await m.TextAsync(RpcSecGssService.None, ct).ConfigureAwait(false), "a realm of the same tenant may name a client of its other realm");
            }
        }

        private static async Task ServiceRealmAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant a = await TenantAsync(f, "krb-a", "alpha", ct).ConfigureAwait(false);
                Tenant b = await TenantAsync(f, "krb-b", "beta", ct).ConfigureAwait(false);
                User ada = await f.Harness.UserAsync(a.Id, "ada@alpha.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                User mallory = await f.Harness.UserAsync(b.Id, "mallory@beta.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await MapAsync(f, a.Id, await RealmAsync(f, a.Id, new NfsKerberosRealm("ALPHA.EXAMPLE", _Service), null, ct).ConfigureAwait(false), "ada", ada.Id, ct).ConfigureAwait(false);
                await MapAsync(f, b.Id, await RealmAsync(f, b.Id, new NfsKerberosRealm("BETA.EXAMPLE", _Service), null, ct).ConfigureAwait(false), "mallory", mallory.Id, ct).ConfigureAwait(false);
                WardenNfsAuthenticator auth = f.Harness.Server.Nfs!.Authenticator;

                for (int i = 0; i < 2; i++)
                {
                    Check.Equal(a.Id, (await auth.AuthenticateAsync(Caller("ada", "ALPHA.EXAMPLE", "ALPHA.EXAMPLE"), ct).ConfigureAwait(false)).TenantId, "ada's own ticket");
                    foreach (NfsCallerContext forged in new[]
                    {
                        Caller("ada", "ALPHA.EXAMPLE", "BETA.EXAMPLE"),
                        Caller("ada@ALPHA.EXAMPLE", "BETA.EXAMPLE", "BETA.EXAMPLE"),
                        Caller("mallory", "BETA.EXAMPLE", "ALPHA.EXAMPLE"),
                        Caller("ada", "ALPHA.EXAMPLE", String.Empty),
                        Caller("ada", "ALPHA.EXAMPLE", null)
                    })
                    {
                        await Check.ThrowsAsync<UnauthorizedAccessException>(() => auth.AuthenticateAsync(forged, ct), forged.GssPrincipal + " with a ticket for " + (forged.GssServicePrincipal ?? "nothing")).ConfigureAwait(false);
                    }

                    Check.Equal(b.Id, (await auth.AuthenticateAsync(Caller("mallory", "BETA.EXAMPLE", "BETA.EXAMPLE"), ct).ConfigureAwait(false)).TenantId, "the other tenant's own ticket");
                }
            }
        }

        private static async Task EveryCallAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant tenant = await TenantAsync(f, "krb-a", "alpha", ct).ConfigureAwait(false);
                User ada = await f.Harness.UserAsync(tenant.Id, "ada@alpha.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                NfsKerberosRealm realm = new NfsKerberosRealm("ALPHA.EXAMPLE", _Service);
                string id = await RealmAsync(f, tenant.Id, realm, null, ct).ConfigureAwait(false);
                string map = await MapAsync(f, tenant.Id, id, "ada", ada.Id, ct).ConfigureAwait(false);
                string path = "/v1.0/tenants/" + tenant.Id + "/kerberos-realms/" + id;
                string user = "/v1.0/tenants/" + tenant.Id + "/users/" + ada.Id;
                await using (Mounted m = await MountAsync(f, realm.Issue("ada"), ct).ConfigureAwait(false))
                {
                    Check.Equal("alpha", await m.TextAsync(RpcSecGssService.None, ct).ConfigureAwait(false), "krb5 while it is enough");
                    await PolicyAsync(f, tenant.Id, true, "allowed", "allowed", "krb5p", ct).ConfigureAwait(false);
                    await BecomesAsync(m, RpcSecGssService.None, _AccessDenied, "krb5 when only krb5p is allowed", ct).ConfigureAwait(false);
                    await BecomesAsync(m, RpcSecGssService.Integrity, _AccessDenied, "krb5i when only krb5p is allowed", ct).ConfigureAwait(false);
                    Check.Equal("alpha", await m.TextAsync(RpcSecGssService.Privacy, ct).ConfigureAwait(false), "krb5p in the same context");
                    Check.Equal(_AccessDenied, await m.Nfs.WriteAsync(m.File, "x", RpcSecGssService.Integrity, ct).ConfigureAwait(false), "nor written with krb5i");
                    await using (NfsKerberosClient mount = await NfsKerberosClient.ConnectAsync(f.MountPort, ct).ConfigureAwait(false))
                    {
                        Check.Equal(RpcSecGssMajorStatus.Complete, await mount.SignInAsync(realm.Issue("ada"), true, ct).ConfigureAwait(false), "the ticket is good");
                        Check.True((await mount.MountAsync("/open", RpcSecGssService.Integrity, ct).ConfigureAwait(false)).Status != 0, "nor mounted with krb5i");
                        Check.Equal(0u, (await mount.MountAsync("/open", RpcSecGssService.Privacy, ct).ConfigureAwait(false)).Status, "and mounted with krb5p");
                    }

                    await EndsAsync(m, "disabling the user", () => ManageAsync(f, HttpMethod.Put, user, "{\"active\":false}", 200, ct), () => ManageAsync(f, HttpMethod.Put, user, "{\"active\":true}", 200, ct), ct).ConfigureAwait(false);
                    await EndsAsync(m, "removing the mapping", () => ManageAsync(f, HttpMethod.Delete, path + "/principals/" + map, null, 204, ct), () => MapAsync(f, tenant.Id, id, "ada", ada.Id, ct), ct).ConfigureAwait(false);
                    await EndsAsync(m, "disabling the realm", () => ManageAsync(f, HttpMethod.Put, path, "{\"active\":false}", 200, ct), () => ManageAsync(f, HttpMethod.Put, path, "{\"active\":true}", 200, ct), ct).ConfigureAwait(false);
                    await EndsAsync(m, "removing the keytab", () => ManageAsync(f, HttpMethod.Delete, path + "/keytab", null, 204, ct), () => KeytabAsync(f, path, realm, ct), ct).ConfigureAwait(false);
                    await EndsAsync(m, "turning Kerberos off", () => PolicyAsync(f, tenant.Id, true, "allowed", "off", "krb5p", ct), () => PolicyAsync(f, tenant.Id, true, "allowed", "allowed", "krb5p", ct), ct).ConfigureAwait(false);
                    await EndsAsync(m, "requiring a certificate too", () => PolicyAsync(f, tenant.Id, true, "required", "required", "krb5p", ct), () => PolicyAsync(f, tenant.Id, true, "off", "required", "krb5p", ct), ct).ConfigureAwait(false);
                    await EndsAsync(m, "turning NFS off", () => PolicyAsync(f, tenant.Id, false, "off", "required", "krb5p", ct), () => PolicyAsync(f, tenant.Id, true, "off", "required", "krb5p", ct), ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task BothAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant a = await TenantAsync(f, "krb-a", "alpha", ct).ConfigureAwait(false);
                Tenant b = await TenantAsync(f, "krb-b", "beta", ct).ConfigureAwait(false);
                User ada = await f.Harness.UserAsync(a.Id, "ada@alpha.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await MapAsync(f, a.Id, await RealmAsync(f, a.Id, new NfsKerberosRealm("ALPHA.EXAMPLE", _Service), null, ct).ConfigureAwait(false), "ada", ada.Id, ct).ConfigureAwait(false);
                X509Certificate2 own = (await f.RegisterAsync((await f.Harness.CredentialAsync(a.Id, "host@krb-a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false)).Credential, "own", ct).ConfigureAwait(false)).Key;
                X509Certificate2 foreign = (await f.RegisterAsync((await f.Harness.CredentialAsync(b.Id, "host@krb-b.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false)).Credential, "foreign", ct).ConfigureAwait(false)).Key;
                WardenNfsAuthenticator auth = f.Harness.Server.Nfs!.Authenticator;
                Task Refused(NfsCallerContext caller, string what)
                {
                    return Check.ThrowsAsync<UnauthorizedAccessException>(() => auth.AuthenticateAsync(caller, ct), what);
                }

                await PolicyAsync(f, a.Id, true, "required", "required", "krb5", ct).ConfigureAwait(false);
                auth.Clear();
                await Refused(Caller("ada", "ALPHA.EXAMPLE", "ALPHA.EXAMPLE"), "a ticket without TLS").ConfigureAwait(false);
                await Refused(Caller("ada", "ALPHA.EXAMPLE", "ALPHA.EXAMPLE", foreign), "a ticket with another tenant's certificate").ConfigureAwait(false);
                await Refused(Caller("ada", "ALPHA.EXAMPLE", "ALPHA.EXAMPLE", f.NewCertificate("stranger")), "a ticket with a certificate that is not registered").ConfigureAwait(false);
                await Refused(Caller(null, null, null, own), "a certificate without a ticket").ConfigureAwait(false);
                WardenNfsPrincipal both = await auth.AuthenticateAsync(Caller("ada", "ALPHA.EXAMPLE", "ALPHA.EXAMPLE", own), ct).ConfigureAwait(false);
                Check.Equal(ada.Id, both.Authentication.PrincipalId, "both: the user of the ticket, not the certificate's credential");

                await PolicyAsync(f, a.Id, true, "allowed", "required", "krb5", ct).ConfigureAwait(false);
                auth.Clear();
                await Refused(Caller(null, null, null, own), "a certificate where Kerberos is required").ConfigureAwait(false);
                Check.Equal(ada.Id, (await auth.AuthenticateAsync(Caller("ada", "ALPHA.EXAMPLE", "ALPHA.EXAMPLE"), ct).ConfigureAwait(false)).Authentication.PrincipalId, "a ticket alone");
            }
        }

        private static async Task ReplayAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct).ConfigureAwait(false))
            {
                Tenant tenant = await TenantAsync(f, "krb-a", "alpha", ct).ConfigureAwait(false);
                User ada = await f.Harness.UserAsync(tenant.Id, "ada@alpha.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                NfsKerberosRealm realm = new NfsKerberosRealm("ALPHA.EXAMPLE", _Service);
                await MapAsync(f, tenant.Id, await RealmAsync(f, tenant.Id, realm, null, ct).ConfigureAwait(false), "ada", ada.Id, ct).ConfigureAwait(false);
                await using (Mounted m = await MountAsync(f, realm.Issue("ada"), ct).ConfigureAwait(false))
                await using (NfsKerberosClient thief = await NfsKerberosClient.ConnectAsync(f.Port, ct).ConfigureAwait(false))
                {
                    await thief.SendAsync(m.SignIn, ct).ConfigureAwait(false);
                    Check.Equal(RpcSecGssMajorStatus.Failure | RpcSecGssMajorStatus.DuplicateToken, await thief.SignedInAsync(ct).ConfigureAwait(false), "the same ticket and authenticator again");
                    Check.NotNull(await AuditedAsync(f, null, "already used", ct).ConfigureAwait(false), "and it is audited");

                    Check.Equal(0u, await m.Nfs.WriteAsync(m.File, "first", RpcSecGssService.None, ct).ConfigureAwait(false), "a write");
                    byte[] write = m.Nfs.LastSent;
                    Check.Equal(0u, await m.Nfs.WriteAsync(m.File, "again", RpcSecGssService.None, ct).ConfigureAwait(false), "a later one");
                    await thief.SendAsync(write, ct).ConfigureAwait(false);
                    Check.False(await thief.AnsweredAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false), "the first write sent again is not answered");
                    Check.Equal("again", await m.TextAsync(RpcSecGssService.None, ct).ConfigureAwait(false), "nor done");
                }
            }
        }

        private static async Task SystemOffAsync(CancellationToken ct)
        {
            await using (WardenNfsFixture f = await WardenNfsFixture.StartAsync(null, ct, o =>
            {
                Action<PepperX.Warden.Server.Settings.WardenSettings>? before = o.Configure;
                o.Configure = s =>
                {
                    before?.Invoke(s);
                    s.Files.AllowedNfsMethods = new List<NfsAuthMethodEnum> { NfsAuthMethodEnum.Tls };
                };
            }).ConfigureAwait(false))
            {
                Tenant tenant = await f.Harness.TenantAsync("krb-a", ct).ConfigureAwait(false);
                await ManageAsync(f, HttpMethod.Put, "/v1.0/tenants/" + tenant.Id + "/file-protocols", "{\"nfs\":{\"enabled\":true,\"tls\":\"allowed\",\"kerberos\":\"allowed\"}}", 400, ct).ConfigureAwait(false);
                await PolicyAsync(f, tenant.Id, true, "allowed", "off", "krb5", ct).ConfigureAwait(false);
                NfsKerberosRealm realm = new NfsKerberosRealm("ALPHA.EXAMPLE", _Service);
                await RealmAsync(f, tenant.Id, realm, null, ct).ConfigureAwait(false);
                await RefusedAsync(f, realm.Issue("ada"), tenant.Id, "does not accept Kerberos", RpcSecGssMajorStatus.NoCredentials, ct).ConfigureAwait(false);
            }
        }

        // A tenant with NFS on for certificates and Kerberos, and a container "open" with an object "k".
        private static async Task<Tenant> TenantAsync(WardenNfsFixture f, string name, string text, CancellationToken ct)
        {
            Tenant tenant = await f.Harness.TenantAsync(name, ct).ConfigureAwait(false);
            CredentialSecret admin = await f.Harness.CredentialAsync(tenant.Id, "admin@" + name + ".example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
            WardenRestReply created = await f.Harness.RestAsync(HttpMethod.Put, "/v1.0/containers", WardenHarness.Headers(admin), "{\"Name\":\"open\"}", ct).ConfigureAwait(false);
            Check.Equal(201, created.Status, "create the container: " + created);
            WardenRestReply written = await f.Harness.HttpAsync(HttpMethod.Put, f.Harness.RestUrl + "/v1.0/containers/open/object?key=k", WardenHarness.Headers(admin), new ByteArrayContent(Encoding.UTF8.GetBytes(text)), ct).ConfigureAwait(false);
            Check.Equal(201, written.Status, "write the object: " + written);
            await PolicyAsync(f, tenant.Id, true, "allowed", "allowed", "krb5", ct).ConfigureAwait(false);
            return tenant;
        }

        private static Task PolicyAsync(WardenNfsFixture f, string tenantId, bool enabled, string tls, string kerberos, string flavor, CancellationToken ct)
        {
            return ManageAsync(f, HttpMethod.Put, "/v1.0/tenants/" + tenantId + "/file-protocols", JsonSerializer.Serialize(new { nfs = new { enabled = enabled, tls = tls, kerberos = kerberos, kerberosMinimumFlavor = flavor } }), 200, ct);
        }

        private static async Task<string> RealmAsync(WardenNfsFixture f, string tenantId, NfsKerberosRealm realm, string? domain, CancellationToken ct)
        {
            string path = "/v1.0/tenants/" + tenantId + "/kerberos-realms";
            string body = domain == null
                ? JsonSerializer.Serialize(new { realm = realm.Name })
                : JsonSerializer.Serialize(new { realm = realm.Name, mappingRule = "nameAtDomain", mappingDomain = domain });
            WardenRestReply created = await ManageAsync(f, HttpMethod.Put, path, body, 201, ct).ConfigureAwait(false);
            string id = JsonDocument.Parse(created.Body).RootElement.GetProperty("id").GetString()!;
            await KeytabAsync(f, path + "/" + id, realm, ct).ConfigureAwait(false);
            return id;
        }

        private static Task KeytabAsync(WardenNfsFixture f, string path, NfsKerberosRealm realm, CancellationToken ct)
        {
            return ManageAsync(f, HttpMethod.Put, path + "/keytab", JsonSerializer.Serialize(new { keytabBase64 = Convert.ToBase64String(realm.Keytab) }), 200, ct);
        }

        private static async Task<string> MapAsync(WardenNfsFixture f, string tenantId, string realmId, string principal, string userId, CancellationToken ct)
        {
            WardenRestReply mapped = await ManageAsync(f, HttpMethod.Put, "/v1.0/tenants/" + tenantId + "/kerberos-realms/" + realmId + "/principals", JsonSerializer.Serialize(new { principal = principal, userId = userId }), 201, ct).ConfigureAwait(false);
            return JsonDocument.Parse(mapped.Body).RootElement.GetProperty("id").GetString()!;
        }

        private static async Task<WardenRestReply> ManageAsync(WardenNfsFixture f, HttpMethod method, string path, string? json, int status, CancellationToken ct)
        {
            string admin = await f.Harness.AdminTokenAsync(ct).ConfigureAwait(false);
            WardenRestReply reply = await f.Harness.HttpAsync(method, f.Harness.ManagementUrl + path, WardenHarness.Bearer(admin, null), json != null ? new StringContent(json, Encoding.UTF8, "application/json") : null, ct).ConfigureAwait(false);
            Check.Equal(status, reply.Status, method + " " + path + ": " + reply);
            return reply;
        }

        private static NfsCallerContext Caller(string? client, string? clientRealm, string? serviceRealm, X509Certificate2? certificate = null)
        {
            return new NfsCallerContext(
                certificate != null ? NfsTransportKind.Tls : NfsTransportKind.Tcp,
                new IPEndPoint(IPAddress.Loopback, 1000),
                new IPEndPoint(IPAddress.Loopback, 2049),
                client != null ? NfsAuthFlavor.RpcSecGss : NfsAuthFlavor.None,
                3,
                0,
                gssPrincipal: client != null ? client + "@" + clientRealm : null,
                gssService: client != null ? NfsGssServiceLevel.Privacy : null,
                clientCertificate: certificate)
            {
                GssPrincipalName = client,
                GssRealm = clientRealm,
                GssServicePrincipal = serviceRealm != null ? _Service + "@" + serviceRealm : null
            };
        }

        private static async Task<Mounted> MountAsync(WardenNfsFixture f, NfsKerberosTicket ticket, CancellationToken ct)
        {
            byte[] root;
            await using (NfsKerberosClient mount = await NfsKerberosClient.ConnectAsync(f.MountPort, ct).ConfigureAwait(false))
            {
                Check.Equal(RpcSecGssMajorStatus.Complete, await mount.SignInAsync(ticket, true, ct).ConfigureAwait(false), "sign in to MOUNT");
                (uint status, root) = await mount.MountAsync("/open", RpcSecGssService.Privacy, ct).ConfigureAwait(false);
                Check.Equal(0u, status, "mount");
            }

            NfsKerberosClient nfs = await NfsKerberosClient.ConnectAsync(f.Port, ct).ConfigureAwait(false);
            Check.Equal(RpcSecGssMajorStatus.Complete, await nfs.SignInAsync(ticket, false, ct).ConfigureAwait(false), "sign in to NFS");
            byte[] signIn = nfs.LastSent;
            (uint found, byte[] file) = await nfs.LookupAsync(root, "k", RpcSecGssService.Privacy, ct).ConfigureAwait(false);
            Check.Equal(0u, found, "look up");
            return new Mounted(nfs, file, signIn);
        }

        private static async Task RefusedAsync(WardenNfsFixture f, NfsKerberosTicket ticket, string? tenantId, string reason, RpcSecGssMajorStatus status, CancellationToken ct)
        {
            await using (NfsKerberosClient mount = await NfsKerberosClient.ConnectAsync(f.MountPort, ct).ConfigureAwait(false))
                Check.Equal(status, await mount.SignInAsync(ticket, true, ct).ConfigureAwait(false), reason);
            Check.NotNull(await AuditedAsync(f, tenantId, reason, ct).ConfigureAwait(false), "audited: " + reason);
        }

        private static async Task<AuditRecord?> AuditedAsync(WardenNfsFixture f, string? tenantId, string contains, CancellationToken ct)
        {
            AuditRecord? found = null;
            await TestWait.UntilAsync(async () =>
            {
                EnumerationResult<AuditRecord> page = await f.Harness.Server.Database!.AuditRecords.EnumerateAsync(new AuditFilter { TenantId = tenantId, EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.AuthFailure } }, new EnumerationQuery { MaxResults = 1000 }, ct).ConfigureAwait(false);
                foreach (AuditRecord record in page.Objects)
                {
                    if (record.Protocol == ProtocolEnum.Nfs && (record.DenialReason + " " + record.StatusDescription + " " + record.Details).Contains(contains, StringComparison.OrdinalIgnoreCase)) found = record;
                }

                return found != null;
            }, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            return found;
        }

        private static Task BecomesAsync(Mounted m, RpcSecGssService service, uint status, string what, CancellationToken ct)
        {
            return WardenNfsFixture.EventuallyAsync(async () => (await m.Nfs.ReadAsync(m.File, service, ct).ConfigureAwait(false)).Status == status, what, ct);
        }

        private static async Task EndsAsync(Mounted m, string what, Func<Task> change, Func<Task> undo, CancellationToken ct)
        {
            await change().ConfigureAwait(false);
            await BecomesAsync(m, RpcSecGssService.Privacy, _AccessDenied, what + " ends the access", ct).ConfigureAwait(false);
            await undo().ConfigureAwait(false);
            await BecomesAsync(m, RpcSecGssService.Privacy, 0, "undone after " + what, ct).ConfigureAwait(false);
        }

        // A signed-in connection to the NFS port, the handle of the object "k", and the sign-in as it went over the network.
        private sealed record Mounted(NfsKerberosClient Nfs, byte[] File, byte[] SignIn) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                return Nfs.DisposeAsync();
            }

            public async Task<string> TextAsync(RpcSecGssService service, CancellationToken token)
            {
                (uint status, string text) = await Nfs.ReadAsync(File, service, token).ConfigureAwait(false);
                Check.Equal(0u, status, "read");
                return text;
            }
        }
    }
}
