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
    /// their audit records.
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
                    new TestCaseDescriptor(_SuiteId, "SystemLimits", p + ": a method the system does not allow cannot be turned on, and one it stops allowing stops being in force without losing the tenant's choice", _ => SystemLimitsAsync())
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
                Check.Equal(3, records, "every accepted change is audited");
                NfsTenantSettings inForce = await f.Server.FileProtocols!.NfsInForceAsync(a).ConfigureAwait(false);
                Check.False(inForce.Enabled, "the data plane sees the last change");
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
