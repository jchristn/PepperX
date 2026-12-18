namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Data.Sqlite;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// How the audit queue is divided: tenants, refused attempts on their keys, administrators, and everyone else take nothing
    /// from each other.
    /// </summary>
    public static class WardenAuditSharesSuite
    {
        private const string _SuiteId = "WardenAuditShares";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite. Never null.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden audit shares",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Model", "Random floods: every event is counted once under its tenant and type, and quiet callers lose nothing and never wait", ct => ModelAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Tenants", "Many keys of one tenant take no detail from another tenant's records", ct => TenantsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Types", "Events that are only counted stay with their tenant", ct => TypesAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Targets", "Wrong secrets and passwords are recorded with the key, user, or administrator, also behind a flood and over the rate limit", ct => TargetsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "ApiKey", "An administrator API key keeps its details in an anonymous flood, and waits for its own script changes", ct => ApiKeyAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Searches", "Searches that give up while the store does not answer leave nothing behind", ct => SearchesAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Summaries", "With the queue full, the summaries of very many callers count toward its bound", ct => SummariesAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Distinct", "Every different target that a caller is refused is recorded, also after hundreds of others", ct => DistinctAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Locked", "Records wait while the database can be read but not written", ct => LockedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Tokens", "A token that has expired or was revoked is always answered with 401, and forged ones are limited per network", ct => TokensAsync(ct))
                });
        }

        private static async Task ModelAsync(CancellationToken token)
        {
            int runs = Int32.Parse(Environment.GetEnvironmentVariable("PEPPERX_AUDIT_MODEL_RUNS") ?? "60", CultureInfo.InvariantCulture);
            int first = Environment.TickCount & 0xFFFFFF;
            await Parallel.ForEachAsync(
                System.Linq.Enumerable.Range(first, runs),
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token },
                async (seed, ct) =>
                {
                    string? problem = await new AuditQueueModel(seed).RunAsync(150, ct).ConfigureAwait(false);
                    Check.True(problem == null, "seed " + seed + ": " + problem);
                }).ConfigureAwait(false);
        }

        private static async Task TenantsAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions { Window = TimeSpan.FromMinutes(5) }, store.StoreAsync);
            string path = new string('x', 2100);
            for (int round = 0; round < 2; round++)
            {
                for (int p = 0; p < 90; p++)
                {
                    for (int i = 0; i < 100; i++)
                    {
                        AuditRecord noise = Denied("ten_loud", "crd_" + p.ToString(CultureInfo.InvariantCulture), i);
                        noise.UrlPath += path;
                        queue.Post(noise);
                    }
                }

                // The second round repeats what is stored by then, and the store is slow.
                if (round > 0) continue;
                await queue.FlushAsync(null, token).ConfigureAwait(false);
                store.Hold();
            }

            for (int i = 0; i < 60; i++) queue.Post(Denied("ten_quiet", "crd_q", i));
            store.Release();
            await queue.FlushAsync("ten_quiet", token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take().FindAll(r => r.TenantId == "ten_quiet");
            Check.Equal(60, stored.FindAll(r => r.UrlPath != null && r.DenialReason != null).Count, "denials of the quiet tenant with path and reason");
            await queue.FlushAsync(null, token).ConfigureAwait(false);
        }

        private static async Task TypesAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions { Window = TimeSpan.FromMinutes(5) }, store.StoreAsync);
            for (int i = 0; i < 1000; i++)
            {
                queue.Post(Failure(i % 2 == 0 ? "ten_loud" : null, null, i));
            }

            for (int i = 0; i < 10; i++) queue.Post(Failure("ten_victim", "crd_victim", i));
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            Check.Equal(500L, Sum(stored, "ten_loud"), "events of the attacker's tenant");
            Check.Equal(500L, Sum(stored, null), "events without a tenant");
            Check.Equal(10, stored.FindAll(r => r.TenantId == "ten_victim" && r.CredentialId == "crd_victim" && r.UrlPath != null).Count, "attempts on the victim's key, one by one");
        }

        private static async Task TargetsAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false, null, true).ConfigureAwait(false))
            {
                User evil = await f.TenantAsync("evil").ConfigureAwait(false);
                User victim = await f.TenantAsync("victim").ConfigureAwait(false);
                CredentialSecret own = await f.Harness.GrantAsync(evil.TenantId, evil.Id, null, null, token).ConfigureAwait(false);
                CredentialSecret key = await f.Harness.GrantAsync(victim.TenantId, victim.Id, null, null, token).ConfigureAwait(false);

                // An anonymous flood from the same address, and a failure on the attacker's own key first.
                for (int i = 0; i < 400; i++) await f.Harness.RestAsync(HttpMethod.Get, "/v1.0/containers/none" + i.ToString(CultureInfo.InvariantCulture), null, null, token).ConfigureAwait(false);
                await TryAsync(f, "x-access-key", own.Credential.AccessKey, "x-secret-key", null, token).ConfigureAwait(false);
                for (int i = 0; i < 3; i++) await TryAsync(f, "x-email", victim.Email, "x-password", victim.TenantId, token).ConfigureAwait(false);
                await TryAsync(f, "x-email", "nobody@victim.example", "x-password", victim.TenantId, token).ConfigureAwait(false);

                int limited = 0;
                for (int i = 0; i < 12; i++)
                {
                    if (await TryAsync(f, "x-access-key", key.Credential.AccessKey, "x-secret-key", null, token).ConfigureAwait(false) == 429) limited++;
                }

                Check.True(limited > 0, "over the limit");

                List<AuditRecord> failures = await f.RecordsAsync(victim.TenantId, AuditEventTypeEnum.AuthFailure).ConfigureAwait(false);
                List<AuditRecord> over = await f.RecordsAsync(victim.TenantId, AuditEventTypeEnum.RateLimited).ConfigureAwait(false);
                failures.AddRange(over);
                long onKey = 0;
                long onUser = 0;
                foreach (AuditRecord record in failures)
                {
                    Check.Equal(victim.Id, record.UserId, "names the user: " + record.StatusDescription);
                    if (record.CredentialId == key.Credential.Id) onKey += AuditQueueModel.CountOf(record);
                    if (record.CredentialId == null) onUser += AuditQueueModel.CountOf(record);
                }

                Check.Equal(12L, onKey, "attempts on the key");
                Check.True(onUser == 3, "attempts on the user: " + onUser);
                foreach (AuditRecord record in await f.RecordsAsync(evil.TenantId, AuditEventTypeEnum.AuthFailure).ConfigureAwait(false))
                {
                    Check.Equal(own.Credential.Id, record.CredentialId, "the attacker's tenant has only its own key");
                }
            }

            await using (WardenAuthFixture f = await WardenAuthFixture.OpenAsync().ConfigureAwait(false))
            {
                Administrator admin = await f.AdministratorAsync("root@example.com").ConfigureAwait(false);
                AuthenticationRequest request = WardenAuthFixture.Request(ProtocolEnum.Management, "x-email", "root@example.com", "x-password", "wrong password!");
                RequestContext context = new RequestContext();
                await f.Auth.IssueTokenAsync(request, context, token).ConfigureAwait(false);
                AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.AuthFailure, context);
                Check.Equal(admin.Id, record.ResourceId, "names the administrator");
                Check.Equal(AuditRecordFactory.AdministratorResource, record.ResourceType, "as a resource, not as the caller");
                Check.True(record.PrincipalId == null && record.TenantId == null, "nobody signed in");
                Check.Equal(AuditQueueSource.OfRefused(null), AuditQueueSource.Of(record).Share, "share");
            }
        }

        private static async Task<int> TryAsync(WardenScriptFixture f, string name, string identity, string secret, string? tenantId, CancellationToken token)
        {
            Dictionary<string, string> headers = new Dictionary<string, string> { { name, identity }, { secret, "a wrong one" } };
            if (tenantId != null) headers["x-tenant-guid"] = tenantId;
            return (await f.Harness.HttpAsync(HttpMethod.Post, f.Harness.ManagementUrl + "/v1.0/token", headers, null, token).ConfigureAwait(false)).Status;
        }

        private static async Task ApiKeyAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions { MaxWait = TimeSpan.FromMilliseconds(200) }, store.StoreAsync);
            store.Hold();
            for (int a = 0; a < 100; a++)
            {
                for (int i = 0; i < 100; i++)
                {
                    AuditRecord noise = Failure(null, null, i);
                    noise.SourceIp = "10.1.0." + a.ToString(CultureInfo.InvariantCulture);
                    queue.Post(noise);
                }
            }

            RequestContext context = new RequestContext();
            context.SourceIp = "10.1.0.1";
            context.Authentication.Result = AuthenticationResultEnum.Success;
            context.Authentication.Scheme = AuthSchemeEnum.AdminApiKey;
            context.Authentication.PrincipalType = PrincipalTypeEnum.Administrator;
            AuditRecord used = AuditRecordFactory.FromContext(AuditEventTypeEnum.AdminApiKeyUsed, context);
            used.UrlPath = "/v1.0/tenants";
            queue.Post(used);
            for (int i = 0; i < 600; i++)
            {
                AuditRecord change = AuditRecordFactory.FromContext(AuditEventTypeEnum.ScriptManaged, context);
                change.TenantId = "ten_x";
                change.StatusDescription = "library " + i.ToString(CultureInfo.InvariantCulture);
                queue.Post(change);
            }

            Check.True(queue.IsCrowded, "someone waits");
            Check.False(queue.WaitAsync(AuditQueueSource.Of(AuditRecordFactory.FromContext(AuditEventTypeEnum.ScriptManaged, context)), token).IsCompleted, "the API key waits");
            Check.True(queue.WaitAsync(AuditQueueSource.Of(Denied("ten_x", "crd_x", 1)), token).IsCompleted, "the tenant's principals do not");
            store.Release();
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            Check.True(stored.Exists(r => r.EventType == AuditEventTypeEnum.AdminApiKeyUsed && r.UrlPath == "/v1.0/tenants"), "with its path");
            Check.Equal(600, stored.FindAll(r => r.TenantId == "ten_x" && r.StatusDescription!.StartsWith("library ", StringComparison.Ordinal)).Count, "every script change");
        }

        private static async Task SearchesAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions(), store.StoreAsync);
            store.Hold();
            for (int p = 0; p < 100; p++)
            {
                for (int i = 0; i < 100; i++) queue.Post(Denied("ten_x", "crd_" + p.ToString(CultureInfo.InvariantCulture), i));
            }

            List<Task> searches = new List<Task>();
            for (int i = 0; i < 10; i++) searches.Add(queue.FlushAsync(i % 2 == 0 ? "ten_x" : null, token));
            long before = GC.GetTotalMemory(true);
            using (CancellationTokenSource gone = new CancellationTokenSource())
            {
                gone.Cancel();
                for (int i = 0; i < 3000; i++)
                {
                    try
                    {
                        await queue.FlushAsync(i % 2 == 0 ? "ten_x" : null, gone.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }

            long held = (GC.GetTotalMemory(true) - before) / 1048576;
            Check.True(held < 40, "3,000 searches that gave up hold " + held + " MiB");
            store.Release();
            await Task.WhenAll(searches).ConfigureAwait(false);
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            Check.Equal(10000L, Sum(store.Take(), "ten_x"), "every event is counted once");
        }

        private static async Task SummariesAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueueOptions options = new AuditQueueOptions { TotalLimit = 1000, ShareLimit = 1000, ShareReserve = 10, CallerLimit = 1000 };
            AuditQueue queue = new AuditQueue(options, store.StoreAsync);
            store.Hold();
            for (int i = 0; i < 1000; i++) queue.Post(Denied("ten_a", "crd_full", i));
            for (int t = 0; t < 5; t++)
            {
                string tenant = "ten_" + t.ToString(CultureInfo.InvariantCulture);
                for (int c = 0; c < 1500; c++) queue.Post(Denied(tenant, "crd_" + c.ToString(CultureInfo.InvariantCulture), c));
            }

            // The total, and for each of the five other shares its events and its summaries, and one summary for the rest.
            int bound = 1000 + (5 * 2 * (10 + 2)) + 5;
            Check.True(queue.Units <= bound, queue.Units + " units wait, more than " + bound);
            store.Release();
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            long all = 0;
            foreach (AuditRecord record in stored) all += AuditQueueModel.CountOf(record);
            Check.Equal(8500L, all, "every event is counted");
        }

        private static async Task DistinctAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions(), store.StoreAsync);
            for (int i = 0; i < 300; i++) queue.Post(Denied("ten_x", "crd_viewer", i));
            for (int i = 0; i < 50; i++) queue.Post(Denied("ten_x", "crd_viewer", 7));
            AuditRecord payroll = Denied("ten_x", "crd_viewer", 0);
            payroll.UrlPath = "/payroll";
            queue.Post(payroll);
            await queue.FlushAsync(null, token).ConfigureAwait(false);

            List<AuditRecord> stored = store.Take();
            Check.Equal(351L, Sum(stored, "ten_x"), "every event is counted");
            HashSet<string> paths = new HashSet<string>(StringComparer.Ordinal);
            long sevens = 0;
            foreach (AuditRecord record in stored)
            {
                Check.True(record.UrlPath != null && record.DenialReason!.StartsWith("reason", StringComparison.Ordinal), "a record of one target: " + record.UrlPath + " " + record.DenialReason);
                paths.Add(record.UrlPath!);
                if (record.UrlPath == "/7") sevens += AuditQueueModel.CountOf(record);
            }

            Check.Equal(301, paths.Count, "a record for each target");
            Check.True(paths.Contains("/payroll"), "the last target has its own record");
            Check.Equal(51L, sevens, "equal denials are counted under their target");
            Check.True(stored.Count < 310, "equal denials are merged: " + stored.Count + " records");
        }

        private static async Task LockedAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false, s => { if (s.Database.Type == DatabaseTypeEnum.Sqlite) s.Database.CommandTimeoutSeconds = 1; }).ConfigureAwait(false))
            {
                if (f.Harness.Settings.Database.Type != DatabaseTypeEnum.Sqlite) return;
                User user = await f.TenantAsync("locked").ConfigureAwait(false);
                await f.Harness.Server.Audit!.FlushAsync(token).ConfigureAwait(false);
                using (SqliteConnection other = new SqliteConnection("Data Source=" + f.Harness.Settings.Database.Filename))
                {
                    await other.OpenAsync(token).ConfigureAwait(false);
                    using (SqliteCommand command = other.CreateCommand())
                    {
                        command.CommandText = "BEGIN IMMEDIATE";
                        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        for (int i = 0; i < 5; i++) f.Harness.Server.Audit.Post(AuditRecordFactory.System(AuditEventTypeEnum.AuthorizationDenied, user.TenantId, "during " + i.ToString(CultureInfo.InvariantCulture)));
                        await Task.Delay(12000, token).ConfigureAwait(false);
                        Check.NotNull(await f.Harness.Server.Database!.Tenants.ReadAsync(user.TenantId, token).ConfigureAwait(false), "reads work");
                        command.CommandText = "ROLLBACK";
                        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }

                Stopwatch time = Stopwatch.StartNew();
                while (!await f.Harness.Server.Audit.FlushAsync(token).ConfigureAwait(false) && time.ElapsedMilliseconds < 60000)
                {
                }

                List<AuditRecord> records = await f.RecordsAsync(user.TenantId, AuditEventTypeEnum.AuthorizationDenied).ConfigureAwait(false);
                Check.Equal(5, records.FindAll(r => r.StatusDescription!.StartsWith("during ", StringComparison.Ordinal)).Count, "every record, with its text");
                Check.Equal(5, records.Count, "and each once");
            }
        }

        private static async Task TokensAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false, s => s.DataPlane.Rest.TrustedProxies = new List<string> { "127.0.0.1" }, true).ConfigureAwait(false))
            {
                User user = await f.TenantAsync("tokens").ConfigureAwait(false);
                string old = await f.Harness.UserTokenAsync(user.TenantId, user.Email, token).ConfigureAwait(false);
                EnumerationResult<AuthSession> sessions = await f.Harness.Server.Database!.Sessions.EnumerateAsync(user.TenantId, new EnumerationQuery(), token).ConfigureAwait(false);
                foreach (AuthSession session in sessions.Objects) await f.Harness.Server.Database.Sessions.RevokeAsync(session.Id, "test", token).ConfigureAwait(false);
                for (int i = 0; i < 30; i++)
                {
                    Check.Equal(401, await StatusAsync(f, old, "2001:db8:1:1::1", token).ConfigureAwait(false), "a revoked token, time " + i);
                }

                int limited = 0;
                for (int i = 0; i < 14; i++)
                {
                    if (await StatusAsync(f, "wt1.forged" + i.ToString(CultureInfo.InvariantCulture), "2001:db8:1:1::" + i.ToString("x", CultureInfo.InvariantCulture), token).ConfigureAwait(false) == 429) limited++;
                }

                Check.True(limited > 0, "forged tokens from one /64 network are limited");
                Check.Equal(401, await StatusAsync(f, old, "2001:db8:1:1::2", token).ConfigureAwait(false), "a revoked token behind forged ones");
                Check.Equal(401, await StatusAsync(f, "wt1.forged", "2001:db8:1:2::1", token).ConfigureAwait(false), "another network");
            }
        }

        private static async Task<int> StatusAsync(WardenScriptFixture f, string bearer, string address, CancellationToken token)
        {
            Dictionary<string, string> headers = WardenHarness.Bearer(bearer, null);
            headers["X-Forwarded-For"] = address;
            return (await f.Harness.RestAsync(HttpMethod.Get, "/v1.0/containers", headers, null, token).ConfigureAwait(false)).Status;
        }

        private static long Sum(List<AuditRecord> records, string? tenantId)
        {
            long sum = 0;
            foreach (AuditRecord record in records)
            {
                if (record.TenantId == tenantId) sum += AuditQueueModel.CountOf(record);
            }

            return sum;
        }

        private static AuditRecord Denied(string tenantId, string principalId, int number)
        {
            AuditRecord record = AuditRecordFactory.System(AuditEventTypeEnum.AuthorizationDenied, tenantId, null);
            record.AuthenticationResult = AuthenticationResultEnum.Success;
            record.PrincipalId = principalId;
            record.SourceIp = "10.0.0.1";
            record.RequestType = "Resp:DEL";
            record.UrlPath = "/" + number.ToString(CultureInfo.InvariantCulture);
            record.DenialReason = "reason";
            return record;
        }

        private static AuditRecord Failure(string? tenantId, string? credentialId, int number)
        {
            AuditRecord record = AuditRecordFactory.System(AuditEventTypeEnum.AuthFailure, tenantId, "secret mismatch");
            record.AuthenticationResult = AuthenticationResultEnum.Invalid;
            record.CredentialId = credentialId;
            record.SourceIp = "10.0.0.9";
            record.RequestType = "T" + (number % 50).ToString(CultureInfo.InvariantCulture);
            record.UrlPath = "/" + number.ToString(CultureInfo.InvariantCulture);
            return record;
        }
    }
}
