namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// What one caller's audit events may do to others, and rules that change while a connection has work under way.
    /// </summary>
    public static class WardenAuditCallersSuite
    {
        private const string _SuiteId = "WardenAuditCallers";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite descriptor. Never null.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden audit callers",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Anonymous", "A flood without credentials that names a tenant does not slow the tenant, and is not in its audit", ct => FloodAsync("anonymous", ct)),
                    new TestCaseDescriptor(_SuiteId, "Expired", "A flood with an expired token does not slow the tenant, and writes nothing for a tenant that is gone", ct => FloodAsync("expired", ct)),
                    new TestCaseDescriptor(_SuiteId, "Viewer", "A flood of one user's refused requests does not slow other users, their audit, or another tenant's search", ct => FloodAsync("viewer", ct)),
                    new TestCaseDescriptor(_SuiteId, "Text", "Text that a database refuses is stored cleaned, and takes no other record with it", ct => TextAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "ExecRevoked", "EXEC does not run a command whose permission was revoked after it was queued", ct => ExecRevokedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "PipelineRevoked", "A pipeline of scripts stops soon after the permission is revoked", ct => PipelineRevokedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "MapKeys", "A WebSocket script's reply with keys that differ in case arrives, and its refused commands are recorded", ct => MapKeysAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "DeleteRace", "A failed tenant delete does not enable a tenant that someone else disabled meanwhile", ct => DeleteRaceAsync(ct))
                });
        }

        private static async Task FloodAsync(string kind, CancellationToken token)
        {
            bool expired = kind == "expired";
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false, s => { if (expired) s.Auth.AccessTokenLifetimeSeconds = 60; }, true).ConfigureAwait(false))
            {
                User victim = await f.TenantAsync("victim").ConfigureAwait(false);
                User bystander = await f.TenantAsync("bystander").ConfigureAwait(false);
                await ContainerAsync(f, victim).ConfigureAwait(false);
                await ContainerAsync(f, bystander).ConfigureAwait(false);
                User busy = await f.TenantAsync("busy").ConfigureAwait(false);
                await ContainerAsync(f, busy).ConfigureAwait(false);
                Dictionary<string, string> permitted = WardenHarness.Headers(await f.Harness.CredentialAsync(busy.TenantId, "busy@busy.example", BuiltInRoles.Viewer, null, token).ConfigureAwait(false));
                User loud = await f.Harness.UserAsync(victim.TenantId, "loud@victim.example", BuiltInRoles.Viewer, null, token).ConfigureAwait(false);
                CredentialSecret secret = await f.Harness.CredentialAsync(victim.TenantId, "insider@victim.example", BuiltInRoles.Viewer, null, token).ConfigureAwait(false);
                Dictionary<string, string> insider = WardenHarness.Headers(secret);
                Dictionary<string, string> outsider = WardenHarness.Headers(await f.Harness.CredentialAsync(bystander.TenantId, "outsider@bystander.example", BuiltInRoles.Viewer, null, token).ConfigureAwait(false));
                Dictionary<string, string> flood = kind == "anonymous"
                    ? new Dictionary<string, string> { { "x-tenant-guid", victim.TenantId } }
                    : expired
                        ? WardenHarness.Bearer(await f.Harness.UserTokenAsync(loud.TenantId, loud.Email, token).ConfigureAwait(false), null)
                        : WardenHarness.Headers(await f.Harness.GrantAsync(loud.TenantId, loud.Id, BuiltInRoles.Viewer, null, token).ConfigureAwait(false));
                if (expired) await Task.Delay(62000, token).ConfigureAwait(false);

                // Phase 0: nothing else. Phase 1: as many requests that are permitted, which cost processor time but no events.
                // Phase 2: the flood. The averages of three alternating rounds.
                double[] insides = new double[3];
                double[] outsides = new double[3];
                long[] sent = new long[3];
                long denied = 0;
                long numbers = 0;
                long slowest = 0;
                for (int round = 0; round < 3; round++)
                {
                    for (int phase = 0; phase < 3; phase++)
                    {
                        int now = phase;
                        using (CancellationTokenSource stop = new CancellationTokenSource())
                        {
                            List<Task> loops = new List<Task>();

                            for (int i = 0; now > 0 && i < 32; i++)
                            {
                                loops.Add(Task.Run(async () =>
                                {
                                    while (!stop.IsCancellationRequested)
                                    {
                                        string number = Interlocked.Increment(ref numbers).ToString(CultureInfo.InvariantCulture);

                                        // Every path is another one, so that no two events are equal.
                                        if (now == 1) await f.Harness.RestAsync(HttpMethod.Head, "/v1.0/containers/box", permitted, null, CancellationToken.None).ConfigureAwait(false);
                                        else if (kind == "viewer") await f.Harness.RestAsync(HttpMethod.Delete, "/v1.0/containers/box/object?key=a&versionId=loud" + number, flood, null, CancellationToken.None).ConfigureAwait(false);
                                        else await f.Harness.RestAsync(HttpMethod.Get, "/v1.0/containers/loud" + number, flood, null, CancellationToken.None).ConfigureAwait(false);
                                        Interlocked.Increment(ref sent[now]);

                                        // A pause, so that the flood does not simply use up the processors that it shares with Warden.
                                        await Task.Delay(2).ConfigureAwait(false);
                                    }
                                }));
                            }

                            await Task.Delay(1500, token).ConfigureAwait(false);
                            Task<double> inside = CommandRateAsync(f, secret, 2500);
                            Task<double> outside = RateAsync(f, outsider, 2500);
                            for (int i = 0; now == 2 && i < 10; i++)
                            {
                                WardenRestReply reply = await f.Harness.RestAsync(HttpMethod.Delete, "/v1.0/containers/box/object?key=a&versionId=insider" + (denied++).ToString(CultureInfo.InvariantCulture) + "x", insider, null, token).ConfigureAwait(false);
                                Check.Equal(403, reply.Status, "the insider is refused");
                            }

                            insides[now] += await inside.ConfigureAwait(false) / 3;
                            outsides[now] += await outside.ConfigureAwait(false) / 3;
                            if (now == 2)
                            {
                                Stopwatch search = Stopwatch.StartNew();
                                await f.Harness.Server.Audit!.EnumerateAsync(bystander.TenantId, null, null, token).ConfigureAwait(false);
                                slowest = Math.Max(slowest, search.ElapsedMilliseconds);
                            }

                            stop.Cancel();
                            await Task.WhenAll(loops).ConfigureAwait(false);
                        }
                    }
                }

                string rates = String.Format(
                    CultureInfo.InvariantCulture,
                    "{0}: {1} flood requests ({2} permitted ones); per second alone, with permitted requests, with the flood: victim {3:F0}, {4:F0}, {5:F0}; other tenant {6:F0}, {7:F0}, {8:F0}; its search took {9} ms",
                    kind, sent[2], sent[1], insides[0], insides[1], insides[2], outsides[0], outsides[1], outsides[2], slowest);
                Console.WriteLine("  " + rates);

                // Compared with as many permitted requests, because any load on this machine takes a part of the speed.
                Check.True(insides[2] > insides[1] / 2, "the tenant's other users keep working; " + rates);
                Check.True(outsides[2] > outsides[1] / 2, "the other tenant keeps working; " + rates);

                // The flood's throttle ends when it has been quiet for a while, and only then is its record written.
                await Task.Delay(6500, token).ConfigureAwait(false);
                long total = (await f.Harness.Server.Audit!.EnumerateAsync(victim.TenantId, null, null, token).ConfigureAwait(false)).TotalRecords;
                long everywhere = (await f.Harness.Server.Audit!.EnumerateSystemAsync(null, null, token).ConfigureAwait(false)).TotalRecords;
                Console.WriteLine("  records in the tenant's audit: " + total + ", in all: " + everywhere);

                // A caller refused too often is throttled, and its further requests are counted in a record per throttle.
                Check.True(total < 2000, "records in the tenant's audit: " + total + "; " + rates);
                Check.True(everywhere < 3000, "records in all: " + everywhere + "; " + rates);
                EnumerationResult<AuditRecord> limited = await f.Harness.Server.Audit!.EnumerateSystemAsync(new AuditFilter { EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.RateLimited } }, new EnumerationQuery { MaxResults = 1000 }, token).ConfigureAwait(false);
                List<AuditRecord> throttles = limited.Objects.FindAll(r => r.DenialReason == CallerThrottle.ThrottledDenial);
                Check.True(throttles.Count >= 3 && throttles.TrueForAll(r => (r.TenantId == victim.TenantId) == (kind == "viewer")), "a throttle record for each flood, in the tenant only for its principal: " + throttles.Count);
                List<AuditRecord> records = await AllAsync(f, victim.TenantId, token).ConfigureAwait(false);
                int own = records.FindAll(r => r.EventType == AuditEventTypeEnum.AuthorizationDenied && r.StatusDescription != null && r.StatusDescription.Contains("insider", StringComparison.Ordinal) && r.CredentialId != null).Count;
                Check.Equal(denied, own, "the insider's refusals are listed one by one, with principal; " + rates);
                Check.True(slowest < 3000, "another tenant's search; " + rates);
                if (kind == "viewer") return;

                Check.False(records.Exists(r => r.CredentialId == null && (r.EventType == AuditEventTypeEnum.SessionExpired || r.EventType == AuditEventTypeEnum.RateLimited || (r.EventType == AuditEventTypeEnum.AuthorizationDenied && r.PrincipalId == null))), "a claim is not a record of the tenant");
                EnumerationResult<AuditRecord> all = await f.Harness.Server.Audit!.EnumerateSystemAsync(null, new EnumerationQuery { MaxResults = 1000 }, token).ConfigureAwait(false);
                Check.True(all.Objects.Exists(r => r.TenantId == null && r.Details == "claimed tenant: " + victim.TenantId), "the claim is recorded");
                if (!expired) return;

                string root = await f.Harness.AdminTokenAsync(token).ConfigureAwait(false);
                WardenRestReply nuked = await f.Harness.HttpAsync(HttpMethod.Delete, f.Harness.ManagementUrl + "/v1.0/tenants/" + victim.TenantId + "/nuke?confirm=" + victim.TenantId, WardenHarness.Bearer(root, null), null, token).ConfigureAwait(false);
                Check.Equal(200, nuked.Status, "nuke " + nuked);
                await f.Harness.RestAsync(HttpMethod.Get, "/v1.0/containers/after", flood, null, token).ConfigureAwait(false);
                Check.Equal(0, (await AllAsync(f, victim.TenantId, token).ConfigureAwait(false)).Count, "records of a tenant that is gone");
            }
        }

        private static async Task TextAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false, null, true).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("text").ConfigureAwait(false);
                await ContainerAsync(f, admin).ConfigureAwait(false);
                User viewer = await f.Harness.UserAsync(admin.TenantId, "viewer@text.example", BuiltInRoles.Viewer, null, token).ConfigureAwait(false);
                Dictionary<string, string> headers = WardenHarness.Bearer(await f.Harness.UserTokenAsync(viewer.TenantId, viewer.Email, token).ConfigureAwait(false), null);
                foreach (string version in new string[] { "good1", "nul%00one", "nul%00two", "nul%00three", "nul%00four", "good2" })
                {
                    Check.Equal(403, (await f.Harness.RestAsync(HttpMethod.Delete, "/v1.0/containers/box/object?key=a&versionId=" + version, headers, null, token).ConfigureAwait(false)).Status, version);
                }

                using (RespPushClient c = await RespPushClient.ConnectAsync(f.Harness.RespPort, token).ConfigureAwait(false))
                {
                    Check.True((await c.CommandAsync("AUTH", new string('a', 127) + "\U0001F600", "x").ConfigureAwait(false)).StartsWith("-WRONGPASS", StringComparison.Ordinal), "sign-in refused");
                }

                // The last ones of a batch with several bad ones before them.
                for (int i = 0; i < 10; i++)
                {
                    AuditRecord record = Core(admin.TenantId, "half \uD83D of a pair \0 " + i.ToString(CultureInfo.InvariantCulture));
                    f.Harness.Server.Audit!.Post(record);
                }

                for (int i = 0; i < 10; i++) f.Harness.Server.Audit!.Post(Core(admin.TenantId, "fine " + i.ToString(CultureInfo.InvariantCulture)));
                List<AuditRecord> records = await AllAsync(f, admin.TenantId, token).ConfigureAwait(false);
                Check.Equal(2, records.FindAll(r => Has(r, "good")).Count, "good ones");
                Check.Equal(4, records.FindAll(r => Has(r, "nul\uFFFD")).Count, "NUL is replaced");
                Check.Equal(10, records.FindAll(r => Has(r, "half \uFFFD of a pair \uFFFD ")).Count, "half a pair is replaced");
                Check.Equal(10, records.FindAll(r => Has(r, "fine")).Count, "those after them");
                EnumerationResult<AuditRecord> failures = await f.Harness.Server.Audit!.EnumerateSystemAsync(new AuditFilter { EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.AuthFailure } }, null, token).ConfigureAwait(false);
                Check.True(failures.Objects.Exists(r => Has(r, new string('a', 127) + "\uFFFD")), "a pair that was cut in half");
            }
        }

        private static async Task ExecRevokedAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("exec").ConfigureAwait(false);
                User editor = await f.Harness.UserAsync(admin.TenantId, "editor@exec.example", BuiltInRoles.ContainerAdmin, null, token).ConfigureAwait(false);
                using (RespPushClient owner = await f.ConnectAsync(admin).ConfigureAwait(false))
                using (RespPushClient c = await f.ConnectAsync(editor).ConfigureAwait(false))
                {
                    await owner.CommandAsync("SET", "seed", "1").ConfigureAwait(false);
                    Check.Equal("+OK\r\n", await c.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                    Check.Equal("+QUEUED\r\n", await c.CommandAsync("SET", "late", "1").ConfigureAwait(false), "queued");
                    await f.GrantAsync(editor, "readonly", PermissionTypeEnum.Deny, ResourceTypeEnum.Object, OperationTypeEnum.Update, null).ConfigureAwait(false);
                    await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                    await DeniedAsync(c, f, editor, token).ConfigureAwait(false);
                    string reply = await c.CommandAsync("EXEC").ConfigureAwait(false);
                    Check.Equal("$-1\r\n", await owner.CommandAsync("GET", "late").ConfigureAwait(false), "not written; EXEC answered " + reply);
                    Check.True(reply.StartsWith("-EXECABORT", StringComparison.Ordinal), "EXEC: " + reply);
                    Check.Equal("$1\r\n1\r\n", await c.CommandAsync("GET", "seed").ConfigureAwait(false), "the connection goes on, outside the transaction");
                }
            }
        }

        private static async Task PipelineRevokedAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("pipe").ConfigureAwait(false);
                User editor = await f.Harness.UserAsync(admin.TenantId, "editor@pipe.example", BuiltInRoles.TenantAdmin, null, token).ConfigureAwait(false);
                const string body = "local n=0 while n < 3000000 do n=n+1 end redis.call('INCR','count') return 1";
                using (RespPushClient owner = await f.ConnectAsync(admin).ConfigureAwait(false))
                using (RespPushClient c = await f.ConnectAsync(editor).ConfigureAwait(false))
                {
                    Check.Equal(":1\r\n", await c.CommandAsync("EVAL", body, "0").ConfigureAwait(false), "one script");
                    StringBuilder batch = new StringBuilder();
                    for (int i = 0; i < 60; i++) batch.Append("*3\r\n$4\r\nEVAL\r\n$").Append(body.Length).Append("\r\n").Append(body).Append("\r\n$1\r\n0\r\n");
                    await c.SendRawAsync(Encoding.ASCII.GetBytes(batch.ToString())).ConfigureAwait(false);
                    Check.Equal(":1\r\n", await c.ReadAsync().ConfigureAwait(false), "the first of the batch");
                    await f.GrantAsync(editor, "none", PermissionTypeEnum.Deny, ResourceTypeEnum.Object, OperationTypeEnum.Update, null).ConfigureAwait(false);
                    await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                    int before = Number(await owner.CommandAsync("GET", "count").ConfigureAwait(false));
                    for (int i = 1; i < 60; i++) await c.ReadAsync().ConfigureAwait(false);
                    int after = Number(await owner.CommandAsync("GET", "count").ConfigureAwait(false));
                    Check.True(before < 40, "the revocation came in time: " + before);
                    Check.True(after <= before + 9, "scripts after the revocation: " + (after - before));
                }
            }
        }

        private static async Task MapKeysAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false, null, true, s => s.Resp.Scripting.AllowOnCommandInterface = true).ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("map").ConfigureAwait(false);
                await ContainerAsync(f, admin).ConfigureAwait(false);
                User viewer = await f.Harness.UserAsync(admin.TenantId, "viewer@map.example", BuiltInRoles.Viewer, null, token).ConfigureAwait(false);
                Dictionary<string, string> headers = WardenHarness.Bearer(await f.Harness.UserTokenAsync(viewer.TenantId, viewer.Email, token).ConfigureAwait(false), null);
                await using (WardenWsClient ws = await f.Harness.WebsocketAsync(headers, token).ConfigureAwait(false))
                using (CancellationTokenSource limit = new CancellationTokenSource(10000))
                {
                    string script = "redis.pcall('UNLINK','secret') redis.setresp(3) return {map={a=1,A=2}}";
                    string answer = (await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"box\",\"Body\":{\"Command\":\"EVAL\",\"Arguments\":[" + JsonSerializer.Serialize(script) + ",0]}}", limit.Token).ConfigureAwait(false)).ToString()!;
                    Check.True(answer.Contains("\"A\":2", StringComparison.Ordinal) && answer.Contains("\"a\":1", StringComparison.Ordinal), "both keys: " + answer);
                }

                await f.AuditAsync(admin.TenantId, AuditEventTypeEnum.AuthorizationDenied, r => r.RequestType == "Resp:UNLINK" && r.DenialReason!.StartsWith("refused inside script", StringComparison.Ordinal), "the refused UNLINK").ConfigureAwait(false);
            }
        }

        private static async Task DeleteRaceAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(true).ConfigureAwait(false))
            {
                f.Fake.ContextReply = "-ERR not now\r\n";
                Dictionary<string, string> root = WardenHarness.Bearer(await f.Harness.AdminTokenAsync(token).ConfigureAwait(false), null);
                foreach (bool meanwhile in new bool[] { false, true })
                {
                    Tenant tenant = await f.Harness.TenantAsync("race" + meanwhile, token).ConfigureAwait(false);
                    Task<WardenRestReply> delete = f.Harness.HttpAsync(HttpMethod.Delete, f.Harness.ManagementUrl + "/v1.0/tenants/" + tenant.Id, root, null, token);
                    Tenant? seen = null;
                    while (!delete.IsCompleted && (seen == null || seen.Active)) seen = await f.Harness.Server.Database!.Tenants.ReadAsync(tenant.Id, token).ConfigureAwait(false);
                    Check.False(delete.IsCompleted, "the delete is under way");
                    if (meanwhile) await f.Harness.Server.Database!.Tenants.UpdateAsync(seen!, token).ConfigureAwait(false);
                    Check.Equal(503, (await delete.ConfigureAwait(false)).Status, "the delete fails");
                    Tenant? left = await f.Harness.Server.Database!.Tenants.ReadAsync(tenant.Id, token).ConfigureAwait(false);
                    Check.Equal(!meanwhile, left!.Active, meanwhile ? "stays disabled" : "enabled again");
                }
            }
        }

        private static async Task DeniedAsync(RespPushClient inMulti, WardenScriptFixture f, User user, CancellationToken token)
        {
            // Another connection of the user shows when the rule is in force.
            using (RespPushClient probe = await f.ConnectAsync(user).ConfigureAwait(false))
            {
                for (int i = 0; i < 100; i++)
                {
                    if ((await probe.CommandAsync("SET", "probe", "1").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal)) return;
                    await Task.Delay(50, token).ConfigureAwait(false);
                }
            }

            Check.True(false, "the rule did not come into force");
        }

        private static async Task<double> RateAsync(WardenScriptFixture f, Dictionary<string, string> headers, int milliseconds)
        {
            Stopwatch time = Stopwatch.StartNew();
            int count = 0;
            while (time.ElapsedMilliseconds < milliseconds)
            {
                WardenRestReply reply = await f.Harness.RestAsync(HttpMethod.Head, "/v1.0/containers/box", headers, null, CancellationToken.None).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "a permitted request");
                count++;
            }

            return count * 1000.0 / time.ElapsedMilliseconds;
        }

        // RESP, where a full audit queue made every command wait.
        private static async Task<double> CommandRateAsync(WardenScriptFixture f, CredentialSecret secret, int milliseconds)
        {
            using (RespPushClient c = await RespPushClient.ConnectAsync(f.Harness.RespPort, CancellationToken.None).ConfigureAwait(false))
            {
                c.ReplyTimeout = TimeSpan.FromSeconds(60);
                Stopwatch time = Stopwatch.StartNew();
                Check.Equal("+OK\r\n", await c.CommandAsync("AUTH", secret.Credential.AccessKey, secret.SecretKey).ConfigureAwait(false), "AUTH");
                int count = 0;
                while (time.ElapsedMilliseconds < milliseconds)
                {
                    Check.Equal("+PONG\r\n", await c.CommandAsync("PING").ConfigureAwait(false), "PING");
                    count++;
                }

                return count * 1000.0 / time.ElapsedMilliseconds;
            }
        }

        private static async Task ContainerAsync(WardenScriptFixture f, User admin)
        {
            Dictionary<string, string> headers = WardenHarness.Bearer(await f.Harness.UserTokenAsync(admin.TenantId, admin.Email, CancellationToken.None).ConfigureAwait(false), null);
            WardenRestReply reply = await f.Harness.RestAsync(HttpMethod.Put, "/v1.0/containers", headers, "{\"Name\":\"box\"}", CancellationToken.None).ConfigureAwait(false);
            Check.True(reply.Status >= 200 && reply.Status < 300, "container: " + reply);
        }

        private static async Task<List<AuditRecord>> AllAsync(WardenScriptFixture f, string tenantId, CancellationToken token)
        {
            List<AuditRecord> all = new List<AuditRecord>();
            EnumerationQuery query = new EnumerationQuery { MaxResults = 1000 };
            while (true)
            {
                EnumerationResult<AuditRecord> page = await f.Harness.Server.Audit!.EnumerateAsync(tenantId, null, query, token).ConfigureAwait(false);
                all.AddRange(page.Objects);
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) return all;
                query.ContinuationToken = page.ContinuationToken;
            }
        }

        private static AuditRecord Core(string tenantId, string description)
        {
            return PepperX.Warden.Core.Services.AuditRecordFactory.System(AuditEventTypeEnum.ConfigurationWarning, tenantId, description);
        }

        private static bool Has(AuditRecord record, string text)
        {
            return record.StatusDescription != null && record.StatusDescription.Contains(text, StringComparison.Ordinal);
        }

        private static int Number(string reply)
        {
            string[] lines = reply.Split("\r\n");
            return lines.Length > 1 ? Int32.Parse(lines[1], CultureInfo.InvariantCulture) : 0;
        }
    }
}
