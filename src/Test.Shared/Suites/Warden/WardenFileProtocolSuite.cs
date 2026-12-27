namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using Touchstone.Core;

    /// <summary>
    /// FP9 management surfaces on a running Warden: tenant file-protocol settings (FP9.2b) with the system's limits and
    /// their audit records, POSIX ids of users and credentials (FP9.3), client certificates on credentials (FP9.2), and Kerberos
    /// realms with keytabs and principal mappings (FP9.2a).
    /// </summary>
    public static class WardenFileProtocolSuite
    {
        private const string _SuiteId = "WardenFileProtocols";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden file-protocol management (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "TenantSettings", p + ": a tenant starts with NFS off; its administrator enables it with a method the system allows, never without one, and each change is audited; members read but cannot change it", _ => TenantSettingsAsync()),
                    new TestCaseDescriptor(_SuiteId, "ContainerAccess", p + ": administrators of the tenant or of a container offer it over NFS and SMB, withdraw it, or make it read-only, each change audited; viewers, editors, principals without a role, and other tenants cannot (FP29.2)", _ => ContainerAccessAsync()),
                    new TestCaseDescriptor(_SuiteId, "Connect", p + ": anyone signed in to the tenant, also without a role, reads what connecting needs, as it is in force, and nothing administrative; other tenants and strangers do not (FP29.4)", _ => ConnectAsync()),
                    new TestCaseDescriptor(_SuiteId, "PosixIds", p + ": users and credentials get per-tenant POSIX ids on create (a user its own group, a credential its owner's), administrators set them within range and without clashes, older records get them on first use, and concurrent allocation keeps one", _ => PosixIdsAsync()),
                    new TestCaseDescriptor(_SuiteId, "ClientCertificates", p + ": a tenant administrator registers client certificates on credentials (certificate only, pinned by thumbprint, unique in the system, not expired), renames, disables, and removes them, each audited; a system administrator's credential is out of reach; a credential's delete takes its certificates", _ => ClientCertificatesAsync()),
                    new TestCaseDescriptor(_SuiteId, "KerberosRealms", p + ": a tenant registers a realm no other tenant has, stores a keytab with an AES nfs/ or cifs/ key (encrypted, never returned), maps principals explicitly or by rule, and resolution refuses unknown, disabled, and unmapped principals; each change is audited", _ => KerberosRealmsAsync()),
                    new TestCaseDescriptor(_SuiteId, "SystemLimits", p + ": a method the system does not allow cannot be turned on, and one it stops allowing stops being in force without losing the tenant's choice", _ => SystemLimitsAsync()),
                    new TestCaseDescriptor(_SuiteId, "SmbSettings", p + ": SMB starts off with encryption preferred, and a choice of required stays; it needs a method the system allows, Kerberos is one of them, NFS settings are untouched, and a method the system stops allowing stops being in force", _ => SmbSettingsAsync()),
                    new TestCaseDescriptor(_SuiteId, "SmbPasswords", p + ": administrators set, replace, and remove a user's SMB password (12 to 256 characters, not the login password); it is never returned, is stored encrypted, each change is audited, and other tenants' users are out of reach", _ => SmbPasswordsAsync())
                });
        }

        private static async Task TenantSettingsAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("files-a").ConfigureAwait(false);
                string admin = await f.CreateUserAsync(a, "admin@files.test", false, true).ConfigureAwait(false);
                string member = await f.CreateUserAsync(a, "member@files.test").ConfigureAwait(false);
                await f.AssignAsync(a, member, "TenantMember").ConfigureAwait(false);
                Dictionary<string, string> adminHeaders = await f.LoginAsync(a, "admin@files.test").ConfigureAwait(false);
                Dictionary<string, string> memberHeaders = await f.LoginAsync(a, "member@files.test").ConfigureAwait(false);
                string path = "/v1.0/tenants/" + a + "/file-protocols";

                ManagementAnswer initial = await f.ExpectAsync(HttpMethod.Get, path, adminHeaders, null, 200, "the tenant administrator reads the settings").ConfigureAwait(false);
                Check.False(initial.Json.GetProperty("nfs").GetProperty("enabled").GetBoolean(), "NFS starts off");
                Check.Equal("off", initial.Json.GetProperty("nfs").GetProperty("tls").GetString(), "TLS starts off");
                Check.Equal("off", initial.Json.GetProperty("nfs").GetProperty("kerberos").GetString(), "Kerberos starts off");
                Check.Equal(2, initial.Json.GetProperty("system").GetProperty("allowedNfsMethods").GetArrayLength(), "the system allows both methods by default");

                ManagementAnswer bare = await f.ExpectAsync(HttpMethod.Put, path, adminHeaders, "{\"nfs\":{\"enabled\":true}}", 400, "NFS cannot be enabled without a method").ConfigureAwait(false);
                Check.True(bare.Text.Contains("AUTH_SYS", StringComparison.Ordinal), "the refusal says AUTH_SYS alone is not accepted: " + bare.Text);
                await f.ExpectAsync(HttpMethod.Put, path, adminHeaders, "{\"nfs\":{\"tls\":\"sometimes\"}}", 400, "an unknown mode is refused").ConfigureAwait(false);
                foreach ((string body, string said) in new (string, string)[] { ("{\"nfs\":{\"tls\":\"sometimes\"}}", "nfs.tls must be one of off, allowed, required."), ("{\"smb\":{\"encrypton\":\"required\"}}", "smb.encrypton: unknown member; use enabled, accessKey, password, kerberos, encryption."), ("{\"sbm\":{\"enabled\":false}}", "sbm: unknown member; use nfs, smb.") })
                {
                    ManagementAnswer refused = await f.ExpectAsync(HttpMethod.Put, path, adminHeaders, body, 400, "a misspelled setting is refused, not ignored: " + body).ConfigureAwait(false);
                    Check.True(refused.Text.Contains(said, StringComparison.Ordinal), "the refusal says what is allowed: " + refused.Text);
                }

                await f.ExpectAsync(HttpMethod.Put, path, adminHeaders, initial.Text, 200, "what GET answers can be sent back").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, memberHeaders, "{\"nfs\":{\"enabled\":true,\"tls\":\"allowed\"}}", 403, "a member cannot change the settings").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, path, memberHeaders, null, 200, "a member reads them (tenant:read), so the Connect page can say whether NFS is offered").ConfigureAwait(false);

                ManagementAnswer on = await f.ExpectAsync(HttpMethod.Put, path, adminHeaders, "{\"nfs\":{\"enabled\":true,\"tls\":\"required\",\"kerberos\":\"allowed\",\"kerberosMinimumFlavor\":\"krb5i\"}}", 200, "the administrator enables NFS").ConfigureAwait(false);
                Check.True(on.Json.GetProperty("nfs").GetProperty("enabled").GetBoolean(), "enabled");
                Check.Equal("required", on.Json.GetProperty("nfs").GetProperty("tls").GetString(), "tls");
                Check.Equal("krb5i", on.Json.GetProperty("nfs").GetProperty("kerberosMinimumFlavor").GetString(), "minimum flavor");
                Check.Equal(2, on.Json.GetProperty("nfs").GetProperty("kerberosFlavors").GetArrayLength(), "krb5i and krb5p are accepted");

                ManagementAnswer partial = await f.ExpectAsync(HttpMethod.Put, path, adminHeaders, "{\"nfs\":{\"kerberos\":\"off\"}}", 200, "a partial change").ConfigureAwait(false);
                Check.Equal("required", partial.Json.GetProperty("nfs").GetProperty("tls").GetString(), "fields left out keep their values");
                Check.Equal("off", partial.Json.GetProperty("nfs").GetProperty("kerberos").GetString(), "kerberos off");
                await f.ExpectAsync(HttpMethod.Put, path, adminHeaders, "{\"nfs\":{\"tls\":\"off\"}}", 400, "the last method cannot be turned off while NFS is enabled").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, adminHeaders, "{\"nfs\":{\"enabled\":false,\"tls\":\"off\"}}", 200, "NFS and its last method turn off together").ConfigureAwait(false);

                string other = await f.CreateTenantAsync("files-b").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + other + "/file-protocols", adminHeaders, "{\"nfs\":{\"enabled\":true,\"tls\":\"allowed\"}}", 404, "another tenant's settings are out of reach (hidden as 404)").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/ten_missing/file-protocols", f.AdminKeyHeaders, null, 404, "an unknown tenant").ConfigureAwait(false);

                int records = await CountAuditAsync(f, a, AuditEventTypeEnum.FileProtocolsUpdated, 3).ConfigureAwait(false);
                Check.Equal(4, records, "every accepted change is audited");
                NfsTenantSettings inForce = await f.Server.FileProtocols!.NfsInForceAsync(a).ConfigureAwait(false);
                Check.False(inForce.Enabled, "the data plane sees the last change");
            }
        }

        private static async Task ContainerAccessAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("access-a").ConfigureAwait(false);
                string b = await f.CreateTenantAsync("access-b").ConfigureAwait(false);
                FrontendContainer media = await f.CreateContainerAsync(a, "media").ConfigureAwait(false);
                FrontendContainer other = await f.CreateContainerAsync(a, "other").ConfigureAwait(false);
                FrontendContainer foreign = await f.CreateContainerAsync(b, "foreign").ConfigureAwait(false);
                await f.CreateUserAsync(a, "admin@access.test", false, true).ConfigureAwait(false);
                await f.CreateUserAsync(b, "admin@other.test", false, true).ConfigureAwait(false);
                Dictionary<string, string> admin = await f.LoginAsync(a, "admin@access.test").ConfigureAwait(false);
                Dictionary<string, string> outsider = await f.LoginAsync(b, "admin@other.test").ConfigureAwait(false);
                string containers = "/v1.0/tenants/" + a + "/containers/";
                string path = containers + media.Id + "/file-access";

                await f.CreateUserAsync(a, "nobody@access.test").ConfigureAwait(false);
                foreach (string role in new string[] { "Viewer", "Editor", "Auditor", "SecurityAdmin", "TenantMember" })
                {
                    string id = await f.CreateUserAsync(a, role + "@access.test").ConfigureAwait(false);
                    await f.AssignAsync(a, id, role).ConfigureAwait(false);
                    await f.ExpectAsync(HttpMethod.Put, path, await f.LoginAsync(a, role + "@access.test").ConfigureAwait(false), "{\"readOnly\":true}", 403, role + " cannot change it").ConfigureAwait(false);
                }

                await f.ExpectAsync(HttpMethod.Put, path, await f.LoginAsync(a, "nobody@access.test").ConfigureAwait(false), "{\"readOnly\":true}", 403, "a user without a role cannot").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, null, "{\"readOnly\":true}", 401, "nor anyone who is not signed in").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, outsider, "{\"readOnly\":true}", 404, "nor another tenant's administrator").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + b + "/containers/" + media.Id + "/file-access", outsider, "{\"readOnly\":true}", 404, "who does not reach the container through its own tenant either").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, containers + foreign.Id + "/file-access", admin, "{\"readOnly\":true}", 404, "and the other way").ConfigureAwait(false);
                ManagementAnswer misspelled = await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"smb\":true,\"readOnyl\":true}", 400, "a misspelled member is refused, not ignored").ConfigureAwait(false);
                Check.True(misspelled.Text.Contains("readOnyl: unknown member; use nfs, smb, readOnly.", StringComparison.Ordinal), "the refusal names it: " + misspelled.Text);
                await f.ExpectAsync(HttpMethod.Put, path, admin, "{}", 400, "a change has to say something").ConfigureAwait(false);
                ManagementAnswer before = await f.ExpectAsync(HttpMethod.Get, containers + media.Id, admin, null, 200, "read").ConfigureAwait(false);
                Check.Equal("{\"nfs\":true,\"smb\":true,\"readOnly\":false}", before.Json.GetProperty("fileAccess").GetRawText().Replace(" ", String.Empty, StringComparison.Ordinal).Replace("\n", String.Empty, StringComparison.Ordinal), "none of that changed anything, and a container starts offered over both");

                ManagementAnswer changed = await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"smb\":false,\"readOnly\":true}", 200, "the tenant administrator changes it").ConfigureAwait(false);
                Check.Equal("media", changed.Get("name"), "the answer is the container");
                Check.True(changed.Json.GetProperty("fileAccess").GetProperty("nfs").GetBoolean(), "what is left out stays");
                Check.False(changed.Json.GetProperty("fileAccess").GetProperty("smb").GetBoolean(), "SMB is withdrawn");
                Check.True(changed.Json.GetProperty("fileAccess").GetProperty("readOnly").GetBoolean(), "and it is read-only");
                ManagementAnswer listed = await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/containers", await f.LoginAsync(a, "Viewer@access.test").ConfigureAwait(false), null, 200, "a viewer lists").ConfigureAwait(false);
                foreach (System.Text.Json.JsonElement entry in listed.Json.GetProperty("objects").EnumerateArray())
                    Check.Equal(entry.GetProperty("name").GetString() != "media", entry.GetProperty("fileAccess").GetProperty("smb").GetBoolean(), "the list says which are offered");

                string keeper = await f.CreateUserAsync(a, "keeper@access.test").ConfigureAwait(false);
                await f.AssignAsync(a, keeper, "ContainerAdmin", media.Id).ConfigureAwait(false);
                Dictionary<string, string> keeperHeaders = await f.LoginAsync(a, "keeper@access.test").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, keeperHeaders, "{\"smb\":true}", 200, "an administrator of the container changes it").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, containers + other.Id + "/file-access", keeperHeaders, "{\"smb\":false}", 403, "and no other").ConfigureAwait(false);

                Check.Equal(2, await CountAuditAsync(f, a, AuditEventTypeEnum.ContainerFileAccessUpdated, 2).ConfigureAwait(false), "both changes are audited");
                EnumerationResult<AuditRecord> page = await f.Server.Database!.AuditRecords.EnumerateAsync(new AuditFilter { TenantId = a, EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.ContainerFileAccessUpdated } }, new EnumerationQuery()).ConfigureAwait(false);
                Check.True(page.Objects.TrueForAll(r => r.ResourceId == media.Id && String.Equals(r.ResourceType, "Container", StringComparison.OrdinalIgnoreCase)), "against the container");
                Check.True(page.Objects.Exists(r => r.StatusDescription == "file access of media: NFS on, SMB off, read-only"), "with what it is now");
            }
        }

        private static async Task ConnectAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("connect-a").ConfigureAwait(false);
                string b = await f.CreateTenantAsync("connect-b").ConfigureAwait(false);
                await f.CreateUserAsync(a, "nobody@connect.test").ConfigureAwait(false);
                string viewer = await f.CreateUserAsync(a, "viewer@connect.test").ConfigureAwait(false);
                await f.AssignAsync(a, viewer, "Viewer").ConfigureAwait(false);
                await f.CreateUserAsync(b, "admin@other.test", false, true).ConfigureAwait(false);
                Dictionary<string, string> viewerHeaders = await f.LoginAsync(a, "viewer@connect.test").ConfigureAwait(false);
                string settings = "/v1.0/tenants/" + a + "/file-protocols";
                string path = settings + "/connect";

                await f.ExpectAsync(HttpMethod.Get, path, null, null, 401, "a stranger").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, path, await f.LoginAsync(b, "admin@other.test").ConfigureAwait(false), null, 404, "another tenant's administrator").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, settings, viewerHeaders, null, 403, "a viewer does not read the settings").ConfigureAwait(false);
                ManagementAnswer off = await f.ExpectAsync(HttpMethod.Get, path, viewerHeaders, null, 200, "but what connecting needs").ConfigureAwait(false);
                Check.False(off.Json.GetProperty("nfs").GetProperty("enabled").GetBoolean() || off.Json.GetProperty("smb").GetProperty("enabled").GetBoolean(), "both are off for a new tenant");

                await f.ExpectAsync(HttpMethod.Put, settings, f.AdminKeyHeaders, "{\"nfs\":{\"enabled\":true,\"tls\":\"required\",\"kerberos\":\"allowed\",\"kerberosMinimumFlavor\":\"krb5i\"},\"smb\":{\"enabled\":true,\"accessKey\":true,\"password\":true}}", 200, "settings").ConfigureAwait(false);
                f.Settings.Files.AllowedSmbMethods = new List<SmbAuthMethodEnum> { SmbAuthMethodEnum.Password };
                ManagementAnswer on = await f.ExpectAsync(HttpMethod.Get, path, await f.LoginAsync(a, "nobody@connect.test").ConfigureAwait(false), null, 200, "a user without a role").ConfigureAwait(false);
                System.Text.Json.JsonElement nfs = on.Json.GetProperty("nfs");
                System.Text.Json.JsonElement smb = on.Json.GetProperty("smb");
                Check.True(nfs.GetProperty("enabled").GetBoolean() && smb.GetProperty("enabled").GetBoolean(), "both are on");
                Check.Equal("required allowed 2", nfs.GetProperty("tls").GetString() + " " + nfs.GetProperty("kerberos").GetString() + " " + nfs.GetProperty("kerberosFlavors").GetArrayLength(), "the NFS methods");
                Check.True(smb.GetProperty("password").GetBoolean() && !smb.GetProperty("accessKey").GetBoolean(), "a method the system no longer allows is not offered");
                Check.Equal("preferred", smb.GetProperty("encryption").GetString(), "encryption");
                Check.True(nfs.GetProperty("port").GetInt32() > 0 && smb.GetProperty("port").GetInt32() > 0, "ports");

                // Everything the answer may hold. A new field is a decision: anyone of the tenant reads it.
                Check.Equal("tenantId,nfs,smb", Names(on.Json), "nothing else");
                Check.Equal("enabled,listening,tls,kerberos,kerberosFlavors,hostnames,port", Names(nfs), "nothing else about NFS");
                Check.Equal("enabled,listening,accessKey,password,kerberos,encryption,hostnames,port,minDialect", Names(smb), "nothing else about SMB");
            }
        }

        private static string Names(System.Text.Json.JsonElement value)
        {
            List<string> names = new List<string>();
            foreach (System.Text.Json.JsonProperty property in value.EnumerateObject()) names.Add(property.Name);
            return String.Join(",", names);
        }

        private static async Task PosixIdsAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("posix-a").ConfigureAwait(false);
                string b = await f.CreateTenantAsync("posix-b").ConfigureAwait(false);
                string users = "/v1.0/tenants/" + a + "/users";
                string credentials = "/v1.0/tenants/" + a + "/credentials";
                ManagementAnswer alice = await f.ExpectAsync(HttpMethod.Put, users, f.AdminKeyHeaders, "{\"email\":\"alice@posix.test\",\"firstName\":\"A\",\"lastName\":\"L\",\"password\":\"" + WardenManagementFixture.Password + "\"}", 201, "user created").ConfigureAwait(false);
                Check.Equal(100000L, alice.Json.GetProperty("posixUid").GetInt64(), "the first uid of the tenant");
                Check.Equal(100000L, alice.Json.GetProperty("posixGid").GetInt64(), "a user's gid is its own uid");
                string aliceId = alice.Get("id")!;
                ManagementAnswer key = await f.ExpectAsync(HttpMethod.Put, credentials, f.AdminKeyHeaders, "{\"userId\":\"" + aliceId + "\",\"name\":\"nfs\"}", 201, "credential created").ConfigureAwait(false);
                Check.Equal(100001L, key.Json.GetProperty("credential").GetProperty("posixUid").GetInt64(), "the credential gets the next uid");
                Check.Equal(100000L, key.Json.GetProperty("credential").GetProperty("posixGid").GetInt64(), "and its owner's gid");
                string keyId = key.Json.GetProperty("credential").GetProperty("id").GetString()!;
                ManagementAnswer other = await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + b + "/users", f.AdminKeyHeaders, "{\"email\":\"bob@posix.test\",\"firstName\":\"B\",\"lastName\":\"O\",\"password\":\"" + WardenManagementFixture.Password + "\"}", 201, "user in another tenant").ConfigureAwait(false);
                Check.Equal(100000L, other.Json.GetProperty("posixUid").GetInt64(), "ids are per tenant");

                await f.ExpectAsync(HttpMethod.Put, users, f.AdminKeyHeaders, "{\"email\":\"carol@posix.test\",\"firstName\":\"C\",\"lastName\":\"A\",\"password\":\"" + WardenManagementFixture.Password + "\",\"posixUid\":100000}", 409, "a uid another user has is refused").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, users, f.AdminKeyHeaders, "{\"email\":\"carol@posix.test\",\"firstName\":\"C\",\"lastName\":\"A\",\"password\":\"" + WardenManagementFixture.Password + "\",\"posixUid\":999}", 400, "a system uid is refused").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, users, f.AdminKeyHeaders, "{\"email\":\"carol@posix.test\",\"firstName\":\"C\",\"lastName\":\"A\",\"password\":\"" + WardenManagementFixture.Password + "\",\"posixUid\":65534}", 400, "nobody is refused").ConfigureAwait(false);
                ManagementAnswer carol = await f.ExpectAsync(HttpMethod.Put, users, f.AdminKeyHeaders, "{\"email\":\"carol@posix.test\",\"firstName\":\"C\",\"lastName\":\"A\",\"password\":\"" + WardenManagementFixture.Password + "\",\"posixUid\":100002,\"posixGid\":5000}", 201, "explicit ids").ConfigureAwait(false);
                Check.Equal(100002L, carol.Json.GetProperty("posixUid").GetInt64(), "explicit uid");
                Check.Equal(5000L, carol.Json.GetProperty("posixGid").GetInt64(), "explicit gid");
                ManagementAnswer dave = await f.ExpectAsync(HttpMethod.Put, users, f.AdminKeyHeaders, "{\"email\":\"dave@posix.test\",\"firstName\":\"D\",\"lastName\":\"A\",\"password\":\"" + WardenManagementFixture.Password + "\"}", 201, "allocated after an explicit one").ConfigureAwait(false);
                Check.Equal(100003L, dave.Json.GetProperty("posixUid").GetInt64(), "allocation skips a uid set by hand");

                ManagementAnswer moved = await f.ExpectAsync(HttpMethod.Put, credentials + "/" + keyId, f.AdminKeyHeaders, "{\"posixGid\":5000}", 200, "credential gid changed").ConfigureAwait(false);
                Check.Equal(5000L, moved.Json.GetProperty("posixGid").GetInt64(), "gid changed");
                Check.Equal(100001L, moved.Json.GetProperty("posixUid").GetInt64(), "uid kept");
                await f.ExpectAsync(HttpMethod.Put, users + "/" + aliceId, f.AdminKeyHeaders, "{\"posixUid\":100001}", 409, "a uid a credential has is refused").ConfigureAwait(false);
                ManagementAnswer renamed = await f.ExpectAsync(HttpMethod.Put, users + "/" + aliceId, f.AdminKeyHeaders, "{\"firstName\":\"Alicia\"}", 200, "an unrelated change").ConfigureAwait(false);
                Check.Equal(100000L, renamed.Json.GetProperty("posixUid").GetInt64(), "keeps the ids");
                Check.Equal(1, await CountAuditAsync(f, a, AuditEventTypeEnum.PosixIdsChanged, 1).ConfigureAwait(false), "a change of ids is audited");

                User legacy = new User { TenantId = a, FirstName = "L", LastName = "G", Email = "legacy@posix.test", PasswordHash = "h", PasswordSalt = "s", PasswordAlgorithm = "pbkdf2-sha256" };
                await f.Server.Database!.Users.CreateAsync(legacy).ConfigureAwait(false);
                List<Task<PosixIdentity>> racing = new List<Task<PosixIdentity>>();
                for (int i = 0; i < 8; i++) racing.Add(f.Server.PosixIds!.EnsureUserAsync(a, legacy.Id));
                PosixIdentity[] results = await Task.WhenAll(racing).ConfigureAwait(false);
                HashSet<long> seen = new HashSet<long>();
                foreach (PosixIdentity r in results) seen.Add(r.Uid);
                Check.Equal(1, seen.Count, "concurrent first use settles on one uid");
                User? stored = await f.Server.Database.Users.ReadAsync(a, legacy.Id).ConfigureAwait(false);
                Check.True(stored?.PosixUid != null && seen.Contains(stored.PosixUid.Value), "the stored uid is the one returned");
            }
        }

        private static async Task ClientCertificatesAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("certs-a").ConfigureAwait(false);
                string b = await f.CreateTenantAsync("certs-b").ConfigureAwait(false);
                await f.CreateUserAsync(a, "admin@certs.test", false, true).ConfigureAwait(false);
                Dictionary<string, string> admin = await f.LoginAsync(a, "admin@certs.test").ConfigureAwait(false);
                string alice = await f.CreateUserAsync(a, "alice@certs.test").ConfigureAwait(false);
                string root = await f.CreateUserAsync(a, "root@certs.test", true, false).ConfigureAwait(false);
                string bob = await f.CreateUserAsync(b, "bob@certs.test").ConfigureAwait(false);
                string key = await CreateCredentialAsync(f, a, alice).ConfigureAwait(false);
                string rootKey = await CreateCredentialAsync(f, a, root).ConfigureAwait(false);
                string bobKey = await CreateCredentialAsync(f, b, bob).ConfigureAwait(false);
                string path = "/v1.0/tenants/" + a + "/credentials/" + key + "/certificates";

                string pem;
                string keyPem;
                string thumbprint;
                using (System.Security.Cryptography.ECDsa ec = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256))
                {
                    System.Security.Cryptography.X509Certificates.CertificateRequest csr = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=alice-laptop, O=Certs", ec, System.Security.Cryptography.HashAlgorithmName.SHA256);
                    using (System.Security.Cryptography.X509Certificates.X509Certificate2 cert = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30)))
                    {
                        pem = cert.ExportCertificatePem();
                        keyPem = ec.ExportPkcs8PrivateKeyPem();
                        thumbprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(cert.RawData)).ToLowerInvariant();
                    }
                }

                string expiredPem;
                using (System.Security.Cryptography.ECDsa ec = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256))
                {
                    System.Security.Cryptography.X509Certificates.CertificateRequest csr = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=old", ec, System.Security.Cryptography.HashAlgorithmName.SHA256);
                    using (System.Security.Cryptography.X509Certificates.X509Certificate2 cert = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1))) expiredPem = cert.ExportCertificatePem();
                }

                ManagementAnswer registered = await f.ExpectAsync(HttpMethod.Put, path, admin, Json(new { certificatePem = pem }), 201, "the tenant administrator registers a certificate").ConfigureAwait(false);
                Check.Equal(thumbprint, registered.Get("thumbprint"), "pinned by the SHA-256 of its DER bytes");
                Check.Equal("alice-laptop", registered.Get("name"), "named after the subject's common name");
                Check.Equal(alice, registered.Get("userId"), "the credential's owner");
                Check.True(registered.Json.GetProperty("active").GetBoolean(), "active");
                string certificateId = registered.Get("id")!;

                await f.ExpectAsync(HttpMethod.Put, path, admin, Json(new { certificatePem = pem }), 409, "the same certificate twice").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + b + "/credentials/" + bobKey + "/certificates", f.AdminKeyHeaders, Json(new { certificatePem = pem }), 409, "the same certificate on another tenant's credential").ConfigureAwait(false);
                ManagementAnswer withKey = await f.ExpectAsync(HttpMethod.Put, path, admin, Json(new { certificatePem = pem + keyPem }), 400, "a private key is refused").ConfigureAwait(false);
                Check.True(withKey.Text.Contains("private key", StringComparison.Ordinal), "the refusal says why: " + withKey.Text);
                await f.ExpectAsync(HttpMethod.Put, path, admin, Json(new { certificatePem = expiredPem }), 400, "an expired certificate is refused").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, admin, Json(new { certificatePem = "not a certificate" }), 400, "garbage is refused").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, admin, "{}", 400, "the PEM is required").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a + "/credentials/" + rootKey + "/certificates", admin, Json(new { certificatePem = expiredPem }), 403, "a system administrator's credential is out of reach").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a + "/credentials/cred_missing/certificates", admin, Json(new { certificatePem = pem }), 404, "an unknown credential").ConfigureAwait(false);

                ManagementAnswer listed = await f.ExpectAsync(HttpMethod.Get, path, admin, null, 200, "listed").ConfigureAwait(false);
                Check.Equal(1L, listed.Json.GetProperty("totalRecords").GetInt64(), "one certificate");
                await f.ExpectAsync(HttpMethod.Post, path + "/enumerate", admin, "{}", 200, "enumerated").ConfigureAwait(false);
                ManagementAnswer renamed = await f.ExpectAsync(HttpMethod.Put, path + "/" + certificateId, admin, Json(new { name = "work laptop", active = false }), 200, "renamed and disabled").ConfigureAwait(false);
                Check.Equal("work laptop", renamed.Get("name"), "renamed");
                Check.False(renamed.Json.GetProperty("active").GetBoolean(), "disabled");
                await f.ExpectAsync(HttpMethod.Put, path + "/" + certificateId, admin, Json(new { certificatePem = pem }), 400, "a registered certificate is never replaced").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/credentials/" + rootKey + "/certificates/" + certificateId, f.AdminKeyHeaders, null, 404, "a certificate is found only under its own credential").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, path + "/" + certificateId, admin, null, 204, "removed").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, path + "/" + certificateId, admin, null, 404, "gone").ConfigureAwait(false);

                await f.ExpectAsync(HttpMethod.Put, path, admin, Json(new { certificatePem = pem, name = "again" }), 201, "registered again after removal").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, "/v1.0/tenants/" + a + "/credentials/" + key, admin, null, 204, "the credential is deleted").ConfigureAwait(false);
                Check.True(await f.Server.Database!.ClientCertificates.ReadByThumbprintAsync(thumbprint).ConfigureAwait(false) == null, "its certificates went with it");

                Check.Equal(2, await CountAuditAsync(f, a, AuditEventTypeEnum.ClientCertificateRegistered, 2).ConfigureAwait(false), "registrations audited");
                Check.Equal(1, await CountAuditAsync(f, a, AuditEventTypeEnum.ClientCertificateUpdated, 1).ConfigureAwait(false), "update audited");
                Check.Equal(1, await CountAuditAsync(f, a, AuditEventTypeEnum.ClientCertificateRemoved, 1).ConfigureAwait(false), "removal audited");
            }
        }

        private static async Task KerberosRealmsAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("krb-a").ConfigureAwait(false);
                string b = await f.CreateTenantAsync("krb-b").ConfigureAwait(false);
                await f.CreateUserAsync(a, "admin@krb.test", false, true).ConfigureAwait(false);
                Dictionary<string, string> admin = await f.LoginAsync(a, "admin@krb.test").ConfigureAwait(false);
                string alice = await f.CreateUserAsync(a, "alice@krb.test").ConfigureAwait(false);
                string bob = await f.CreateUserAsync(a, "bob@alpha.test").ConfigureAwait(false);
                string realms = "/v1.0/tenants/" + a + "/kerberos-realms";

                ManagementAnswer created = await f.ExpectAsync(HttpMethod.Put, realms, admin, Json(new { realm = "alpha.test", kdcs = new[] { "kdc.alpha.test:88" } }), 201, "realm registered").ConfigureAwait(false);
                Check.Equal("ALPHA.TEST", created.Get("realm"), "stored in upper case");
                Check.Equal("explicit", created.Get("mappingRule"), "explicit mappings by default");
                Check.False(created.Json.GetProperty("hasKeytab").GetBoolean(), "no keytab yet");
                string realmId = created.Get("id")!;
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + b + "/kerberos-realms", f.AdminKeyHeaders, Json(new { realm = "ALPHA.TEST" }), 409, "a realm belongs to one tenant").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, realms, admin, Json(new { realm = "not a realm" }), 400, "an invalid name").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, realms, admin, Json(new { realm = "BETA.TEST", mappingRule = "nameAtDomain" }), 400, "nameAtDomain needs a domain").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, realms + "/" + realmId, admin, Json(new { realm = "GAMMA.TEST" }), 400, "a realm's name never changes").ConfigureAwait(false);
                ManagementAnswer ruled = await f.ExpectAsync(HttpMethod.Put, realms + "/" + realmId, admin, Json(new { mappingRule = "nameAtDomain", mappingDomain = "Alpha.Test" }), 200, "mapping rule set").ConfigureAwait(false);
                Check.Equal("alpha.test", ruled.Get("mappingDomain"), "domain normalized");

                string keytabPath = realms + "/" + realmId + "/keytab";
                await f.ExpectAsync(HttpMethod.Put, keytabPath, admin, Json(new { keytabBase64 = "bm90IGEga2V5dGFi" }), 400, "garbage is refused").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, keytabPath, admin, Json(new { keytabBase64 = Convert.ToBase64String(TestKeytab.Build(new TestKeytabEntry("ALPHA.TEST", "nfs/warden.alpha.test", 23, 2))) }), 400, "an RC4-only keytab is refused").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, keytabPath, admin, Json(new { keytabBase64 = Convert.ToBase64String(TestKeytab.Build(new TestKeytabEntry("ALPHA.TEST", "host/warden.alpha.test", 18, 2))) }), 400, "a keytab without nfs/ or cifs/ is refused").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, keytabPath, admin, Json(new { keytabBase64 = Convert.ToBase64String(TestKeytab.Build(new TestKeytabEntry("BETA.TEST", "nfs/warden.beta.test", 18, 2))) }), 400, "a keytab of another realm is refused").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, keytabPath, admin, Json(new { keytabBase64 = Convert.ToBase64String(TestKeytab.Build(new TestKeytabEntry("ALPHA.TEST", "cifs/warden.alpha.test", 18, 2))) }), 200, "a cifs/ keytab, for SMB").ConfigureAwait(false);
                byte[] keytab = TestKeytab.Build(new TestKeytabEntry("ALPHA.TEST", "nfs/warden.alpha.test", 18, 3), new TestKeytabEntry("ALPHA.TEST", "nfs/warden.alpha.test", 17, 3), new TestKeytabEntry("ALPHA.TEST", "nfs/warden.alpha.test", 23, 3));
                ManagementAnswer stored = await f.ExpectAsync(HttpMethod.Put, keytabPath, admin, Json(new { keytabBase64 = Convert.ToBase64String(keytab) }), 200, "keytab stored").ConfigureAwait(false);
                Check.True(stored.Json.GetProperty("hasKeytab").GetBoolean(), "has a keytab");
                Check.Equal(3, stored.Json.GetProperty("keytabEntries").GetArrayLength(), "three keys listed");
                Check.Equal("aes256-cts-hmac-sha1-96", stored.Json.GetProperty("keytabEntries")[0].GetProperty("encryptionTypeName").GetString(), "named enctype");
                Check.Equal(3L, stored.Json.GetProperty("keytabEntries")[0].GetProperty("keyVersion").GetInt64(), "kvno");
                Check.False(stored.Json.GetProperty("keytabEntries")[2].GetProperty("supported").GetBoolean(), "RC4 is listed as unsupported");
                Check.False(stored.Text.Contains("keytabEncrypted", StringComparison.OrdinalIgnoreCase), "the keytab never leaves the server");
                Check.False(stored.Text.Contains(Convert.ToBase64String(keytab), StringComparison.Ordinal), "nor its bytes");
                KerberosRealm? record = await f.Server.Database!.KerberosRealms.ReadAsync(a, realmId).ConfigureAwait(false);
                Check.True(record?.KeytabEncrypted != null && !record.KeytabEncrypted.Contains(Convert.ToBase64String(keytab), StringComparison.Ordinal), "stored encrypted");
                PepperX.Warden.Core.Services.KerberosRealmService service = new PepperX.Warden.Core.Services.KerberosRealmService(f.Server.Database, f.Server.ManagementRoutes!.Secrets);
                Check.Equal(Convert.ToBase64String(keytab), Convert.ToBase64String(service.Keytab(record!)!), "and decrypts to the upload");

                string principals = realms + "/" + realmId + "/principals";
                ManagementAnswer mapped = await f.ExpectAsync(HttpMethod.Put, principals, admin, Json(new { principal = "alice", userId = alice }), 201, "principal mapped").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, principals, admin, Json(new { principal = "host/client1.alpha.test", userId = alice }), 201, "machine principal mapped").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, principals, admin, Json(new { principal = "alice", userId = bob }), 409, "a principal is mapped once").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, principals, admin, Json(new { principal = "alice@ALPHA.TEST", userId = alice }), 400, "the realm is not part of the principal").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, principals, admin, Json(new { principal = "carol", userId = "usr_missing" }), 404, "an unknown user").ConfigureAwait(false);
                ManagementAnswer listed = await f.ExpectAsync(HttpMethod.Get, principals, admin, null, 200, "mappings listed").ConfigureAwait(false);
                Check.Equal(2L, listed.Json.GetProperty("totalRecords").GetInt64(), "two mappings");

                KerberosResolution r1 = await service.ResolveAsync("ALPHA.TEST", "alice").ConfigureAwait(false);
                Check.True(r1.Mapped && r1.User!.Id == alice && r1.Realm!.TenantId == a, "an explicit mapping names the user and the tenant");
                KerberosResolution r2 = await service.ResolveAsync("alpha.test", "bob").ConfigureAwait(false);
                Check.True(r2.Mapped && r2.User!.Id == bob, "the rule maps bob to bob@alpha.test");
                KerberosResolution r3 = await service.ResolveAsync("ALPHA.TEST", "host/client2.alpha.test").ConfigureAwait(false);
                Check.False(r3.Mapped, "an unmapped machine principal maps to no one");
                KerberosResolution r4 = await service.ResolveAsync("ALPHA.TEST", "carol").ConfigureAwait(false);
                Check.False(r4.Mapped, "a principal without a user maps to no one: " + r4.Refusal);
                KerberosResolution r5 = await service.ResolveAsync("OTHER.TEST", "alice").ConfigureAwait(false);
                Check.True(!r5.Mapped && r5.Realm == null, "an unknown realm");
                await f.ExpectAsync(HttpMethod.Put, realms + "/" + realmId, admin, Json(new { active = false }), 200, "realm disabled").ConfigureAwait(false);
                Check.False((await service.ResolveAsync("ALPHA.TEST", "alice").ConfigureAwait(false)).Mapped, "a disabled realm maps no one");

                await f.ExpectAsync(HttpMethod.Delete, principals + "/" + mapped.Get("id"), admin, null, 204, "mapping removed").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, keytabPath, admin, null, 204, "keytab removed").ConfigureAwait(false);
                ManagementAnswer bare = await f.ExpectAsync(HttpMethod.Get, realms + "/" + realmId, admin, null, 200, "read").ConfigureAwait(false);
                Check.False(bare.Json.GetProperty("hasKeytab").GetBoolean(), "no keytab");
                await f.ExpectAsync(HttpMethod.Delete, realms + "/" + realmId, admin, null, 204, "realm deleted").ConfigureAwait(false);
                Check.True(await f.Server.Database.KerberosRealms.ReadMapByPrincipalAsync(realmId, "host/client1.alpha.test").ConfigureAwait(false) == null, "its mappings went with it");

                Check.Equal(1, await CountAuditAsync(f, a, AuditEventTypeEnum.KerberosRealmCreated, 1).ConfigureAwait(false), "created audited");
                Check.Equal(2, await CountAuditAsync(f, a, AuditEventTypeEnum.KerberosRealmUpdated, 2).ConfigureAwait(false), "updates audited");
                Check.Equal(2, await CountAuditAsync(f, a, AuditEventTypeEnum.KerberosKeytabUploaded, 2).ConfigureAwait(false), "keytab uploads audited");
                Check.Equal(1, await CountAuditAsync(f, a, AuditEventTypeEnum.KerberosKeytabRemoved, 1).ConfigureAwait(false), "keytab removal audited");
                Check.Equal(2, await CountAuditAsync(f, a, AuditEventTypeEnum.KerberosPrincipalMapped, 2).ConfigureAwait(false), "mappings audited");
                Check.Equal(1, await CountAuditAsync(f, a, AuditEventTypeEnum.KerberosPrincipalUnmapped, 1).ConfigureAwait(false), "unmapping audited");
                Check.Equal(1, await CountAuditAsync(f, a, AuditEventTypeEnum.KerberosRealmDeleted, 1).ConfigureAwait(false), "deletion audited");
            }
        }

        private static async Task<string> CreateCredentialAsync(WardenManagementFixture f, string tenantId, string userId)
        {
            ManagementAnswer created = await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + tenantId + "/credentials", f.AdminKeyHeaders, Json(new { userId = userId, name = "nfs-" + userId }), 201, "credential created").ConfigureAwait(false);
            return created.Json.GetProperty("credential").GetProperty("id").GetString()!;
        }

        private static string Json(object value)
        {
            return System.Text.Json.JsonSerializer.Serialize(value);
        }

        private static async Task SmbSettingsAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("smb-settings").ConfigureAwait(false);
                await f.CreateUserAsync(a, "admin@smb.test", false, true).ConfigureAwait(false);
                Dictionary<string, string> admin = await f.LoginAsync(a, "admin@smb.test").ConfigureAwait(false);
                string path = "/v1.0/tenants/" + a + "/file-protocols";
                ManagementAnswer initial = await f.ExpectAsync(HttpMethod.Get, path, admin, null, 200, "read").ConfigureAwait(false);
                Check.False(initial.Json.GetProperty("smb").GetProperty("enabled").GetBoolean(), "SMB starts off");
                Check.Equal("preferred", initial.Json.GetProperty("smb").GetProperty("encryption").GetString(), "encryption starts preferred");
                Check.Equal(3, initial.Json.GetProperty("system").GetProperty("allowedSmbMethods").GetArrayLength(), "access keys, SMB passwords, and Kerberos are allowed");
                Check.True(initial.Json.GetProperty("system").GetProperty("smbKerberosAvailable").GetBoolean(), "Kerberos is available");

                await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"smb\":{\"enabled\":true}}", 400, "SMB cannot be enabled without a method").ConfigureAwait(false);
                f.Settings.Files.AllowedSmbMethods = new List<SmbAuthMethodEnum> { SmbAuthMethodEnum.AccessKey, SmbAuthMethodEnum.Password };
                ManagementAnswer kerberos = await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"smb\":{\"enabled\":true,\"kerberos\":true}}", 400, "Kerberos cannot be turned on when the system does not allow it").ConfigureAwait(false);
                Check.True(kerberos.Text.Contains("Kerberos", StringComparison.OrdinalIgnoreCase), "the refusal says why: " + kerberos.Text);
                f.Settings.Files.AllowedSmbMethods = new List<SmbAuthMethodEnum> { SmbAuthMethodEnum.AccessKey, SmbAuthMethodEnum.Password, SmbAuthMethodEnum.Kerberos };
                ManagementAnswer tickets = await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"smb\":{\"enabled\":true,\"kerberos\":true}}", 200, "Kerberos alone is enough").ConfigureAwait(false);
                Check.True(tickets.Json.GetProperty("smb").GetProperty("kerberos").GetBoolean(), "Kerberos is on");
                await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"smb\":{\"enabled\":false,\"kerberos\":false}}", 200, "and off again").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"smb\":{\"encryption\":\"maybe\"}}", 400, "an unknown encryption policy").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"nfs\":{\"enabled\":true,\"tls\":\"allowed\"}}", 200, "NFS").ConfigureAwait(false);
                ManagementAnswer on = await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"smb\":{\"enabled\":true,\"accessKey\":true,\"encryption\":\"required\"}}", 200, "SMB with access keys").ConfigureAwait(false);
                Check.True(on.Json.GetProperty("nfs").GetProperty("enabled").GetBoolean(), "NFS stays as it was");
                Check.True(on.Json.GetProperty("smb").GetProperty("accessKey").GetBoolean(), "access keys");
                Check.Equal("required", on.Json.GetProperty("smb").GetProperty("encryption").GetString(), "encryption");
                await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"smb\":{\"accessKey\":false}}", 400, "the last method cannot be turned off alone").ConfigureAwait(false);
                Check.True((await f.Server.FileProtocols!.SmbInForceAsync(a).ConfigureAwait(false)).Enabled, "in force");

                f.Settings.Files.AllowedSmbMethods = new List<SmbAuthMethodEnum> { SmbAuthMethodEnum.Password };
                Check.False((await f.Server.FileProtocols.SmbInForceAsync(a).ConfigureAwait(false)).Enabled, "off when the system stops allowing its only method");
                ManagementAnswer kept = await f.ExpectAsync(HttpMethod.Get, path, admin, null, 200, "read").ConfigureAwait(false);
                Check.True(kept.Json.GetProperty("smb").GetProperty("accessKey").GetBoolean(), "the tenant's choice is kept");
                Check.Equal("required", kept.Json.GetProperty("smb").GetProperty("encryption").GetString(), "so is required encryption");
                Check.Equal(4, await CountAuditAsync(f, a, AuditEventTypeEnum.FileProtocolsUpdated, 4).ConfigureAwait(false), "all four changes are audited");
            }
        }

        private static async Task SmbPasswordsAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("smb-pw-a").ConfigureAwait(false);
                string b = await f.CreateTenantAsync("smb-pw-b").ConfigureAwait(false);
                await f.CreateUserAsync(a, "admin@smb.test", false, true).ConfigureAwait(false);
                string member = await f.CreateUserAsync(a, "member@smb.test").ConfigureAwait(false);
                string foreign = await f.CreateUserAsync(b, "bob@smb.test").ConfigureAwait(false);
                await f.AssignAsync(a, member, "TenantMember").ConfigureAwait(false);
                Dictionary<string, string> admin = await f.LoginAsync(a, "admin@smb.test").ConfigureAwait(false);
                Dictionary<string, string> memberHeaders = await f.LoginAsync(a, "member@smb.test").ConfigureAwait(false);
                string path = "/v1.0/tenants/" + a + "/users/" + member + "/smb-password";
                const string secret = "Sm8-Password-Of-Its-Own";

                await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"password\":\"short\"}", 400, "too short").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, admin, "{}", 400, "none").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"password\":\"" + new string('x', 257) + "\"}", 400, "too long").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"password\":\"" + WardenManagementFixture.Password + "\"}", 400, "the login password").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, memberHeaders, "{\"password\":\"" + secret + "\"}", 403, "a member").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a + "/users/" + foreign + "/smb-password", admin, "{\"password\":\"" + secret + "\"}", 404, "a user of another tenant").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + b + "/users/" + foreign + "/smb-password", admin, "{\"password\":\"" + secret + "\"}", 404, "through its own tenant").ConfigureAwait(false);

                ManagementAnswer set = await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"password\":\"" + secret + "\"}", 200, "set").ConfigureAwait(false);
                Check.False(String.IsNullOrEmpty(set.Get("smbPasswordSetUtc")), "the answer says when it was set");
                ManagementAnswer read = await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/users/" + member, admin, null, 200, "read").ConfigureAwait(false);
                User stored = (await f.Server.Database!.Users.ReadAsync(a, member).ConfigureAwait(false))!;
                foreach (string text in new[] { set.Text, read.Text })
                {
                    Check.False(text.Contains(secret, StringComparison.Ordinal) || text.Contains(stored.SmbPasswordEncrypted!, StringComparison.Ordinal) || text.Contains("smbPasswordEncrypted", StringComparison.OrdinalIgnoreCase), "neither the password nor its stored form is returned");
                }

                string hash = Convert.ToHexString(OpenCIFS.Server.OpenCifsServerCredential.ComputeNtHash(secret));
                Check.False(stored.SmbPasswordEncrypted!.Contains(hash, StringComparison.OrdinalIgnoreCase), "the hash is encrypted at rest");
                await f.LoginAsync(a, "member@smb.test").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, path, admin, "{\"password\":\"" + secret + "-2\"}", 200, "replaced").ConfigureAwait(false);
                Check.Equal(2, await CountAuditAsync(f, a, AuditEventTypeEnum.SmbPasswordSet, 2).ConfigureAwait(false), "each set is audited");
                await f.ExpectAsync(HttpMethod.Delete, path, admin, null, 204, "removed").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, path, admin, null, 204, "removing again changes nothing").ConfigureAwait(false);
                Check.Equal(1, await CountAuditAsync(f, a, AuditEventTypeEnum.SmbPasswordRemoved, 1).ConfigureAwait(false), "one removal is audited");
                Check.True((await f.Server.Database!.Users.ReadAsync(a, member).ConfigureAwait(false))!.SmbPasswordEncrypted == null, "gone");
                foreach (AuditRecord record in (await f.Server.Database!.AuditRecords.EnumerateAsync(new AuditFilter { TenantId = a }, new EnumerationQuery { MaxResults = 1000 }).ConfigureAwait(false)).Objects)
                {
                    Check.False((record.StatusDescription + record.Details + record.DenialReason).Contains(secret, StringComparison.Ordinal), "the audit log never holds the password");
                }
            }
        }

        private static async Task SystemLimitsAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync(s => s.Files.AllowedNfsMethods = new List<NfsAuthMethodEnum> { NfsAuthMethodEnum.Tls }).ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("limits-a").ConfigureAwait(false);
                string path = "/v1.0/tenants/" + a + "/file-protocols";
                ManagementAnswer refused = await f.ExpectAsync(HttpMethod.Put, path, f.AdminKeyHeaders, "{\"nfs\":{\"enabled\":true,\"kerberos\":\"allowed\"}}", 400, "Kerberos is not allowed by the system").ConfigureAwait(false);
                Check.True(refused.Text.Contains("Files.AllowedNfsMethods", StringComparison.Ordinal), "the refusal names the setting: " + refused.Text);
                await f.ExpectAsync(HttpMethod.Put, path, f.AdminKeyHeaders, "{\"nfs\":{\"enabled\":true,\"tls\":\"allowed\"}}", 200, "TLS is allowed").ConfigureAwait(false);
                Check.True((await f.Server.FileProtocols!.NfsInForceAsync(a).ConfigureAwait(false)).Enabled, "in force");

                f.Settings.Files.AllowedNfsMethods = new List<NfsAuthMethodEnum>();
                NfsTenantSettings inForce = await f.Server.FileProtocols.NfsInForceAsync(a).ConfigureAwait(false);
                Check.False(inForce.Enabled, "with no method allowed NFS is off for the tenant");
                ManagementAnswer kept = await f.ExpectAsync(HttpMethod.Get, path, f.AdminKeyHeaders, null, 200, "read").ConfigureAwait(false);
                Check.Equal("allowed", kept.Json.GetProperty("nfs").GetProperty("tls").GetString(), "the tenant's choice is kept");
                Check.Equal(0, kept.Json.GetProperty("system").GetProperty("allowedNfsMethods").GetArrayLength(), "and the limit is shown");
                f.Settings.Files.AllowedNfsMethods = new List<NfsAuthMethodEnum> { NfsAuthMethodEnum.Tls };
                Check.True((await f.Server.FileProtocols.NfsInForceAsync(a).ConfigureAwait(false)).Enabled, "allowing it again brings it back");
            }
        }

        /// <summary>
        /// Count a tenant's audit records of one kind, waiting up to five seconds for the audit queue to reach a count.
        /// </summary>
        /// <param name="f">Fixture.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="type">Event type.</param>
        /// <param name="atLeast">Count to wait for.</param>
        /// <returns>The count.</returns>
        internal static async Task<int> CountAuditAsync(WardenManagementFixture f, string tenantId, AuditEventTypeEnum type, int atLeast)
        {
            int found = 0;
            for (int i = 0; i < 50; i++)
            {
                found = 0;
                EnumerationResult<AuditRecord> page = await f.Server.Database!.AuditRecords.EnumerateAsync(new AuditFilter { TenantId = tenantId }, new EnumerationQuery { MaxResults = 1000 }).ConfigureAwait(false);
                foreach (AuditRecord record in page.Objects)
                {
                    if (record.EventType == type) found++;
                }

                if (found >= atLeast) break;
                await Task.Delay(100).ConfigureAwait(false);
            }

            return found;
        }
    }
}
