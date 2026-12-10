namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.Settings;
    using Touchstone.Core;

    /// <summary>
    /// UT-05: the cache of authenticated access keys. A hit still checks the secret or signature and the credential's
    /// expiry; a change to the credential, its owner, its tenant, or its account takes effect at once on this replica
    /// and on another one sharing the authorization channel; the entry's lifetime is the backstop; and the shared rate
    /// limiter reuses a key's count for a second at most, rereading it after a local failure.
    /// </summary>
    public static class WardenKeyCacheSuite
    {
        private const string _SuiteId = "WardenKeyCache";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden access key cache (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    Case("Hits", p + ": a key is read once, then answered from the cache; a wrong secret or signature on a cached key is refused", HitsAsync),
                    Case("Revocation", p + ": deactivating or deleting the credential, or deactivating its owner, tenant, or account, takes effect at once on this replica and another", RevocationAsync),
                    Case("Backstop", p + ": without a version signal an entry is used for at most its lifetime", BackstopAsync),
                    Case("Expiry", p + ": a cached credential stops working when it expires", ExpiryAsync),
                    new TestCaseDescriptor(_SuiteId, "Setting", "auth.keyCacheSeconds defaults to 30, allows 0 to 300, and 0 turns the cache off", ct => SettingAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "RateCheckReuse", "The shared rate limiter reuses a key's count for its interval, rereads it after a local failure, and reads every time with no interval", _ => RateCheckReuseAsync()),
                    new TestCaseDescriptor(_SuiteId, "EndToEnd", "Through two Warden replicas sharing the state store: cached keys stop at once when the credential, its owner, or its tenant is disabled through the management API", ct => EndToEndAsync(ct))
                });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<WardenAuthFixture, Task> body)
        {
            return new TestCaseDescriptor(_SuiteId, id, name, async _ =>
            {
                await using (WardenAuthFixture f = await WardenAuthFixture.OpenAsync().ConfigureAwait(false))
                {
                    await body(f).ConfigureAwait(false);
                }
            });
        }

        private static async Task HitsAsync(WardenAuthFixture f)
        {
            using (AuthzVersionMonitor monitor = new AuthzVersionMonitor(f.Identity.Database.AuthzVersions, 60000))
            using (AccessKeyCache cache = new AccessKeyCache(monitor, TimeSpan.FromSeconds(30), () => f.Now))
            {
                AuthenticationService auth = f.Build(f.Identity.Database, null, null, cache);
                Check.True(auth.KeyCache == cache, "the service uses the cache");
                Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
                User owner = await f.Identity.UserAsync(tenant.Id, "owner@example.com").ConfigureAwait(false);
                CredentialSecret key = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);

                RequestContext first = await ExpectAsync(auth, Direct(key, key.SecretKey)).ConfigureAwait(false);
                Check.Equal(1L, cache.Misses, "the first request misses");
                Check.Equal(1, cache.Count, "and stores the key");
                RequestContext second = await ExpectAsync(auth, Direct(key, key.SecretKey)).ConfigureAwait(false);
                Check.Equal(1L, cache.Hits, "the second request is a hit");
                Check.Equal(key.Credential.Id, second.Authentication.PrincipalId, "the same credential");
                Check.Equal(owner.Id, second.UserId, "the same owner");
                Check.Equal(tenant.Id, second.TenantId, "the same tenant");
                Check.Equal(first.Authentication.Tenant?.Id, second.Authentication.Tenant?.Id, "tenant loaded from the cache");

                await ExpectFailureAsync(auth, Direct(key, "secret_wrong"), "a wrong secret on a cached key").ConfigureAwait(false);
                await ExpectFailureAsync(auth, Direct(key, key.SecretKey + "x"), "a secret with an extra character").ConfigureAwait(false);
                Check.Equal(3L, cache.Hits, "the wrong secrets were checked against the cached credential");
                Check.Equal(1, cache.Count, "and do not drop the entry");
                await ExpectAsync(auth, Direct(key, key.SecretKey)).ConfigureAwait(false);

                await ExpectAsync(auth, Signed(f, key, key.SecretKey, tenant.Id)).ConfigureAwait(false);
                long hits = cache.Hits;
                await ExpectFailureAsync(auth, Signed(f, key, "secret_wrong", tenant.Id), "a signature under the wrong secret on a cached key").ConfigureAwait(false);
                Check.True(cache.Hits > hits, "the signature was checked against the cached credential");
            }
        }

        private static async Task RevocationAsync(WardenAuthFixture f)
        {
            DatabaseDriverBase replica = await f.ReplicaAsync().ConfigureAwait(false);
            FakeAuthzChannel channel1 = new FakeAuthzChannel();
            FakeAuthzChannel channel2 = channel1.Join();

            // Polling is effectively off (60 s, never started), so only the write's own notification and the shared
            // channel can move the versions: the change must reach the second replica through the channel.
            using (AuthzVersionMonitor monitor1 = new AuthzVersionMonitor(f.Identity.Database.AuthzVersions, 60000, channel1))
            using (AuthzVersionMonitor monitor2 = new AuthzVersionMonitor(replica.AuthzVersions, 60000, channel2))
            using (AccessKeyCache cache1 = new AccessKeyCache(monitor1, TimeSpan.FromSeconds(30), () => f.Now))
            using (AccessKeyCache cache2 = new AccessKeyCache(monitor2, TimeSpan.FromSeconds(30), () => f.Now))
            {
                AuthenticationService auth1 = f.Build(f.Identity.Database, null, null, cache1);
                AuthenticationService auth2 = f.Build(replica, null, null, cache2);
                string[] changes = new string[] { "credential disabled", "credential deleted", "owner disabled", "tenant disabled", "account disabled" };
                for (int i = 0; i < changes.Length; i++)
                {
                    string change = changes[i];
                    Account account = await f.Identity.Accounts.CreateAsync("acct-" + i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                    Tenant tenant = await f.Identity.Tenants.CreateAsync(new Tenant { Name = "t" + i.ToString(CultureInfo.InvariantCulture), AccountId = account.Id }).ConfigureAwait(false);
                    User owner = await f.Identity.UserAsync(tenant.Id, "owner@example.com").ConfigureAwait(false);
                    CredentialSecret key = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);
                    await monitor1.NotifyWriteAsync(tenant.Id).ConfigureAwait(false);

                    await WarmAsync(auth1, cache1, key, change + ", replica 1").ConfigureAwait(false);
                    await WarmAsync(auth2, cache2, key, change + ", replica 2").ConfigureAwait(false);
                    long evicted1 = cache1.Evictions;
                    long evicted2 = cache2.Evictions;

                    // The write and its notification, as the management API makes them.
                    string scope = tenant.Id;
                    switch (i)
                    {
                        case 0:
                            Credential credential = await f.Credentials.ReadAsync(tenant.Id, key.Credential.Id).ConfigureAwait(false);
                            credential.Active = false;
                            await f.Credentials.UpdateAsync(tenant.Id, credential).ConfigureAwait(false);
                            break;
                        case 1:
                            await f.Credentials.DeleteAsync(tenant.Id, key.Credential.Id).ConfigureAwait(false);
                            break;
                        case 2:
                            owner.Active = false;
                            await f.Identity.Users.UpdateAsync(tenant.Id, owner).ConfigureAwait(false);
                            break;
                        case 3:
                            Tenant fresh = await f.Identity.Tenants.ReadAsync(tenant.Id).ConfigureAwait(false);
                            fresh.Active = false;
                            await f.Identity.Tenants.UpdateAsync(fresh).ConfigureAwait(false);
                            break;
                        default:
                            await f.Identity.Accounts.UpdateAsync(account.Id, account.Name, false).ConfigureAwait(false);
                            scope = AuthzScopes.Global;
                            break;
                    }

                    int published = channel1.Published;
                    await monitor1.NotifyWriteAsync(scope).ConfigureAwait(false);
                    Check.True(channel1.Published > published, change + ": the write was published on the shared channel");
                    Check.True(cache1.Evictions > evicted1, change + ": replica 1 dropped the key");
                    Check.True(cache2.Evictions > evicted2, change + ": replica 2 dropped the key when the channel delivered the version");
                    await ExpectFailureAsync(auth1, Direct(key, key.SecretKey), change + ": refused at once on replica 1").ConfigureAwait(false);
                    await ExpectFailureAsync(auth2, Direct(key, key.SecretKey), change + ": refused at once on replica 2").ConfigureAwait(false);
                    await ExpectFailureAsync(auth2, Signed(f, key, key.SecretKey, tenant.Id), change + ": signed requests too").ConfigureAwait(false);
                }
            }
        }

        private static async Task BackstopAsync(WardenAuthFixture f)
        {
            using (AuthzVersionMonitor monitor = new AuthzVersionMonitor(f.Identity.Database.AuthzVersions, 60000))
            using (AccessKeyCache cache = new AccessKeyCache(monitor, TimeSpan.FromSeconds(30), () => f.Now))
            {
                AuthenticationService auth = f.Build(f.Identity.Database, null, null, cache);
                Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
                User owner = await f.Identity.UserAsync(tenant.Id, "owner@example.com").ConfigureAwait(false);
                CredentialSecret key = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);
                DateTime start = f.Now;
                await WarmAsync(auth, cache, key, "backstop").ConfigureAwait(false);

                // Disabled in the database, but the monitor never hears of it (no notification, no poll).
                Credential credential = await f.Credentials.ReadAsync(tenant.Id, key.Credential.Id).ConfigureAwait(false);
                credential.Active = false;
                await f.Credentials.UpdateAsync(tenant.Id, credential).ConfigureAwait(false);

                f.Now = start.AddSeconds(29);
                await ExpectAsync(auth, Direct(key, key.SecretKey)).ConfigureAwait(false);
                f.Now = start.AddSeconds(30);
                await ExpectFailureAsync(auth, Direct(key, key.SecretKey), "refused once the entry is 30 seconds old").ConfigureAwait(false);
                Check.Equal(0, cache.Count, "the old entry was dropped and the disabled key not stored");

                f.Now = start;
                using (AccessKeyCache shortLived = new AccessKeyCache(monitor, TimeSpan.FromSeconds(5), () => f.Now))
                {
                    AuthenticationService quick = f.Build(f.Identity.Database, null, null, shortLived);
                    CredentialSecret other = await f.CredentialAsync(tenant.Id, owner.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);
                    await WarmAsync(quick, shortLived, other, "five-second cache").ConfigureAwait(false);
                    f.Now = start.AddSeconds(5);
                    long misses = shortLived.Misses;
                    await ExpectAsync(quick, Direct(other, other.SecretKey)).ConfigureAwait(false);
                    Check.Equal(misses + 1, shortLived.Misses, "the lifetime follows the setting");
                }
            }
        }

        private static async Task ExpiryAsync(WardenAuthFixture f)
        {
            using (AuthzVersionMonitor monitor = new AuthzVersionMonitor(f.Identity.Database.AuthzVersions, 60000))
            using (AccessKeyCache cache = new AccessKeyCache(monitor, TimeSpan.FromSeconds(30), () => f.Now))
            {
                AuthenticationService auth = f.Build(f.Identity.Database, null, null, cache);
                Tenant tenant = await f.Identity.TenantAsync("a").ConfigureAwait(false);
                User owner = await f.Identity.UserAsync(tenant.Id, "owner@example.com").ConfigureAwait(false);
                CredentialSecret key = await f.Credentials.CreateAsync(tenant.Id, owner.Id, "expiring", AuthModeEnum.Hybrid, f.Now.AddSeconds(10)).ConfigureAwait(false);
                DateTime start = f.Now;
                await WarmAsync(auth, cache, key, "expiring").ConfigureAwait(false);
                f.Now = start.AddSeconds(9);
                await ExpectAsync(auth, Direct(key, key.SecretKey)).ConfigureAwait(false);
                long hits = cache.Hits;
                f.Now = start.AddSeconds(10);
                await ExpectFailureAsync(auth, Direct(key, key.SecretKey), "refused at its expiry though still cached").ConfigureAwait(false);
                Check.Equal(hits + 1, cache.Hits, "the expiry was checked on a hit");
            }
        }

        private static async Task SettingAsync(CancellationToken ct)
        {
            WardenSettings settings = new WardenSettings();
            Check.Equal(30, settings.Auth.KeyCacheSeconds, "default");
            settings.Auth.KeyCacheSeconds = 0;
            settings.Auth.KeyCacheSeconds = 300;
            Check.Throws<ArgumentOutOfRangeException>(() => settings.Auth.KeyCacheSeconds = -1, "negative");
            Check.Throws<ArgumentOutOfRangeException>(() => settings.Auth.KeyCacheSeconds = 301, "over 300");

            WardenHarnessOptions options = Minimal();
            options.CreateAdministrator = false;
            options.Configure = s => s.Auth.KeyCacheSeconds = 0;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Check.True(h.Server.Authentication!.KeyCache == null, "0 turns the cache off");
            }

            options = Minimal();
            options.CreateAdministrator = false;
            options.Configure = s => s.Auth.KeyCacheSeconds = 12;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Check.NotNull(h.Server.Authentication!.KeyCache, "on by default");
                Check.Equal(TimeSpan.FromSeconds(12), h.Server.Authentication!.KeyCache!.Lifetime, "lifetime from the setting");
            }
        }

        private static async Task RateCheckReuseAsync()
        {
            DateTime now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
            TimeSpan window = TimeSpan.FromMinutes(5);
            CountingSharedStore store = new CountingSharedStore();
            SharedRateLimiter a = new SharedRateLimiter(store, 3, window, new InMemoryRateLimiter(3, window), TimeSpan.FromSeconds(1), () => now);
            SharedRateLimiter b = new SharedRateLimiter(store, 3, window, new InMemoryRateLimiter(3, window), TimeSpan.FromSeconds(1), () => now);
            string key = "key:access_reuse";

            Check.True(await a.CheckAsync(key).ConfigureAwait(false) == null, "not limited");
            Check.True(await a.CheckAsync(key).ConfigureAwait(false) == null, "still not limited");
            Check.True(await a.CheckAsync(key).ConfigureAwait(false) == null, "and again");
            Check.Equal(1, store.Reads, "one read for three checks within the interval");
            Check.True(await b.CheckAsync(key).ConfigureAwait(false) == null, "replica B");
            Check.Equal(2, store.Reads, "each replica reads once");

            await a.RecordFailureAsync(key).ConfigureAwait(false);
            await a.RecordFailureAsync(key).ConfigureAwait(false);
            await a.RecordFailureAsync(key).ConfigureAwait(false);
            TimeSpan? retry = await a.CheckAsync(key).ConfigureAwait(false);
            Check.True(retry != null && retry.Value > TimeSpan.Zero, "a local failure makes the next check reread: limited at once on replica A");
            Check.Equal(3, store.Reads, "that check read the store");
            Check.True(await a.CheckAsync(key).ConfigureAwait(false) != null, "the limit is reused too");
            Check.Equal(3, store.Reads, "without another read");

            Check.True(await b.CheckAsync(key).ConfigureAwait(false) == null, "replica B still reuses its answer within the interval");
            now = now.AddSeconds(1);
            Check.True(await b.CheckAsync(key).ConfigureAwait(false) != null, "and sees the limit once the interval has passed");

            await b.RecordFailureAsync("key:other").ConfigureAwait(false);
            SharedRateLimiter exact = new SharedRateLimiter(store, 3, window, new InMemoryRateLimiter(3, window), TimeSpan.Zero, () => now);
            int before = store.Reads;
            await exact.CheckAsync(key).ConfigureAwait(false);
            await exact.CheckAsync(key).ConfigureAwait(false);
            Check.Equal(before + 2, store.Reads, "with no interval every check reads the store");
        }

        private static async Task EndToEndAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = Minimal();
            options.Configure = s => s.SharedState.Enabled = true;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Check.NotNull(h.Server.SharedStore, "shared state is on");
                WardenSettings second = await h.StartReplicaAsync(ct).ConfigureAwait(false);
                WardenServer replica = h.Servers[h.Servers.Count - 1];
                string rest1 = h.RestUrl;
                string rest2 = "http://127.0.0.1:" + second.DataPlane.Rest.Port.ToString(CultureInfo.InvariantCulture);
                Dictionary<string, string> admin = WardenHarness.Bearer(await h.AdminTokenAsync(ct).ConfigureAwait(false), null);

                string[] changes = new string[] { "credential", "owner", "tenant" };
                for (int i = 0; i < changes.Length; i++)
                {
                    string change = changes[i];
                    Tenant tenant = await h.TenantAsync("keycache-" + i.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                    CredentialSecret key = await h.CredentialAsync(tenant.Id, "owner" + i.ToString(CultureInfo.InvariantCulture) + "@example.com", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                    Dictionary<string, string> headers = WardenHarness.Headers(key);

                    // Writes made through the harness's services reach a replica's monitor by its 1 s poll.
                    await WaitForStatusAsync(h, rest1, headers, 200, change + ": replica 1 accepts the key", ct).ConfigureAwait(false);
                    await WaitForStatusAsync(h, rest2, headers, 200, change + ": replica 2 accepts the key", ct).ConfigureAwait(false);
                    long hits1 = h.Server.Authentication!.KeyCache!.Hits;
                    long hits2 = replica.Authentication!.KeyCache!.Hits;
                    Check.Equal(200, (await GetAsync(h, rest1, headers, ct).ConfigureAwait(false)).Status, change + ": replica 1 again");
                    Check.Equal(200, (await GetAsync(h, rest2, headers, ct).ConfigureAwait(false)).Status, change + ": replica 2 again");
                    Check.True(h.Server.Authentication!.KeyCache!.Hits > hits1, change + ": replica 1 answered from its cache");
                    Check.True(replica.Authentication!.KeyCache!.Hits > hits2, change + ": replica 2 answered from its cache");

                    string path;
                    string body = "{\"Active\":false}";
                    if (i == 0) path = "/v1.0/tenants/" + tenant.Id + "/credentials/" + key.Credential.Id;
                    else if (i == 1) path = "/v1.0/tenants/" + tenant.Id + "/users/" + key.Credential.UserId;
                    else path = "/v1.0/tenants/" + tenant.Id;
                    WardenRestReply reply = await h.HttpAsync(HttpMethod.Put, h.ManagementUrl + path, admin, new StringContent(body, Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
                    Check.Equal(200, reply.Status, change + ": disabled through the management API on replica 1: " + reply);

                    reply = await GetAsync(h, rest1, headers, ct).ConfigureAwait(false);
                    Check.Equal(401, reply.Status, change + ": refused at once on replica 1: " + reply);
                    TimeSpan took = await WaitForStatusAsync(h, rest2, headers, 401, change + ": refused on replica 2", ct).ConfigureAwait(false);
                    Check.True(took < TimeSpan.FromSeconds(3), change + ": replica 2 refused it within " + took.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms");
                }
            }
        }

        private static WardenHarnessOptions Minimal()
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            return options;
        }

        private static Task<WardenRestReply> GetAsync(WardenHarness h, string rest, Dictionary<string, string> headers, CancellationToken ct)
        {
            return h.HttpAsync(HttpMethod.Get, rest + "/v1.0/containers", headers, null, ct);
        }

        private static async Task<TimeSpan> WaitForStatusAsync(WardenHarness h, string rest, Dictionary<string, string> headers, int status, string what, CancellationToken ct)
        {
            DateTime start = DateTime.UtcNow;
            DateTime deadline = start.AddSeconds(10);
            WardenRestReply reply = await GetAsync(h, rest, headers, ct).ConfigureAwait(false);
            while (reply.Status != status && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25, ct).ConfigureAwait(false);
                reply = await GetAsync(h, rest, headers, ct).ConfigureAwait(false);
            }

            Check.Equal(status, reply.Status, what + ": " + reply);
            return DateTime.UtcNow - start;
        }

        private static async Task WarmAsync(AuthenticationService auth, AccessKeyCache cache, CredentialSecret key, string what)
        {
            await ExpectAsync(auth, Direct(key, key.SecretKey)).ConfigureAwait(false);
            long hits = cache.Hits;
            await ExpectAsync(auth, Direct(key, key.SecretKey)).ConfigureAwait(false);
            Check.Equal(hits + 1, cache.Hits, what + ": the key is cached");
        }

        private static AuthenticationRequest Direct(CredentialSecret key, string secret)
        {
            return WardenAuthFixture.Request(ProtocolEnum.Rest, "x-access-key", key.Credential.AccessKey, "x-secret-key", secret);
        }

        private static AuthenticationRequest Signed(WardenAuthFixture f, CredentialSecret key, string secret, string tenantId)
        {
            string date = f.Now.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            AuthenticationRequest request = WardenAuthFixture.Request(ProtocolEnum.Rest);
            request.Method = "GET";
            request.Path = "/v1.0/containers";
            request.Host = "api.example.test";
            request.Query = new Dictionary<string, string>();
            string canonical = RequestSigner.Canonical(request.Method, request.Path, request.Query, request.Host, date, nonce, tenantId, RequestSigner.UnsignedPayload);
            request.Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "x-access-key", key.Credential.AccessKey },
                { "x-signature", RequestSigner.Sign(canonical, secret) },
                { "x-date", date },
                { "x-nonce", nonce },
                { "x-tenant-guid", tenantId },
                { "x-content-sha256", RequestSigner.UnsignedPayload }
            };
            return request;
        }

        private static async Task<RequestContext> ExpectAsync(AuthenticationService auth, AuthenticationRequest request)
        {
            RequestContext context = new RequestContext();
            AuthenticationOutcome outcome = await auth.AuthenticateAsync(request, context).ConfigureAwait(false);
            if (!outcome.Continue || !context.IsAuthenticated)
            {
                throw new Exception("Assertion failed: expected success, got " + outcome.StatusCode + " " + outcome.Result + " (" + context.Authentication.FailureReason + ")");
            }

            return context;
        }

        private static async Task ExpectFailureAsync(AuthenticationService auth, AuthenticationRequest request, string what)
        {
            RequestContext context = new RequestContext();
            AuthenticationOutcome outcome = await auth.AuthenticateAsync(request, context).ConfigureAwait(false);
            Check.Equal(401, outcome.StatusCode, what + " (" + context.Authentication.FailureReason + ")");
            Check.False(context.IsAuthenticated, what + " left the context unauthenticated");
        }
    }
}
