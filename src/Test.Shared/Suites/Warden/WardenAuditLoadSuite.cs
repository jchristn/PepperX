namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// The audit queue: a flood of events from one tenant stays bounded, loses no count, and does not keep other tenants
    /// from the database.
    /// </summary>
    public static class WardenAuditLoadSuite
    {
        private const string _SuiteId = "WardenAuditLoad";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden audit under load",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Repeats", "Equal events are stored as one record with their number, different ones one by one", ct => RepeatsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Bounded", "While the store hangs, a principal's script changes are bounded, it has to wait, and no count is lost", ct => BoundedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "NewDetails", "Events with ever new details each have a record or are counted, never under another event, and nobody waits", ct => NewDetailsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Claims", "A flood without credentials takes nothing from a principal, and many addresses at once are summarized first", ct => ClaimsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Principals", "Many principals of one tenant stay bounded, and each keeps its name in the records", ct => PrincipalsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Memory", "Long paths do not fill the memory", ct => MemoryAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Outage", "Records wait while the database is down and are stored when it is back", ct => OutageAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Stop", "A stop with a full queue and no database ends after a few seconds", ct => StopAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Turns", "An event of another caller does not wait behind a caller's backlog, and a search waits only for its tenant", ct => TurnsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "BadRecord", "A record the database refuses does not take the others of its batch with it", ct => BadRecordAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "FloodDenied", "While one tenant repeats a refused command, another tenant signs in, and every refusal is counted", ct => FloodAsync(false, ct)),
                    new TestCaseDescriptor(_SuiteId, "FloodManaged", "While one tenant loads scripts without end, another tenant signs in, and every script is recorded", ct => FloodAsync(true, ct))
                });
        }

        private static async Task RepeatsAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions { Window = TimeSpan.FromMinutes(5) }, store.StoreAsync);
            for (int i = 0; i < 1000; i++) queue.Post(Denied("a", "same"));
            for (int i = 0; i < 10; i++) queue.Post(Denied("a", "other " + i.ToString(CultureInfo.InvariantCulture)));
            AuditRecord longest = Denied("a", new string('x', 5000));
            queue.Post(longest);
            queue.Post(Denied("a", new string('x', 5000)));
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            Check.Equal(1012L, CountOf(stored), "events");
            Check.True(stored.Count >= 12 && stored.Count <= 14, "records: " + stored.Count);
            foreach (AuditRecord record in stored)
            {
                bool counted = record.DenialReason!.EndsWith("Z)", StringComparison.Ordinal);
                Check.True(!counted || record.DenialReason.Length <= 1024, "the count is not cut off");
            }

            queue.Post(Denied("a", "same"));
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            stored = store.Take();
            Check.Equal(1, stored.Count, "a later event");
            Check.Equal("same", stored[0].DenialReason, "without a number");
            Check.Equal(0, queue.Units, "nothing waits");
        }

        private static async Task BoundedAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueueOptions options = new AuditQueueOptions { CallerLimit = 100, ShareLimit = 1000, BatchSize = 10, MaxWait = TimeSpan.FromMilliseconds(300) };
            AuditQueue queue = new AuditQueue(options, store.StoreAsync);
            store.Hold();
            for (int i = 0; i < 99; i++) queue.Post(Managed("a", i));
            Check.True(queue.WaitAsync(Caller("a"), token).IsCompleted, "below the limit");
            for (int i = 99; i < 10000; i++) queue.Post(Managed("a", i));
            Check.True(queue.Units <= 210, "bounded: " + queue.Units);
            Task waiting = queue.WaitAsync(Caller("a"), token).AsTask();
            Check.False(waiting.IsCompleted, "the principal waits");
            Check.True(queue.WaitAsync(Caller("b"), token).IsCompleted, "another principal does not");
            Check.True(queue.WaitAsync(AuditQueueSource.Of(Anonymous("10.0.0.1", 0)), token).IsCompleted, "a caller without credentials does not");
            await waiting.WaitAsync(TimeSpan.FromSeconds(20), token).ConfigureAwait(false);

            // The whole tenant over its limit: whoever has more than the reserve waits.
            for (int t = 0; t < 50; t++)
            {
                for (int i = 0; i < 40; i++) queue.Post(Managed("t" + t.ToString(CultureInfo.InvariantCulture), i));
            }

            queue.Post(Managed("b", 0));
            Check.True(queue.WaitAsync(Caller("b"), token).IsCompleted, "a principal within its share does not wait");
            Check.False(queue.WaitAsync(Caller("t30"), token).IsCompleted, "one beyond its share waits");
            Check.True(queue.Units <= 2300, "bounded for all together: " + queue.Units);
            store.Release();
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            Check.Equal(12001L, CountOf(stored), "every event is counted");
            Check.True(stored.Exists(r => r.PrincipalId == "a" && r.TenantId == "ten_x" && r.StatusDescription!.StartsWith(AuditQueue.NotListed, StringComparison.Ordinal)), "the record of the rest names the principal");
            Check.Equal(0, queue.Units, "nothing waits");
            Check.True(queue.WaitAsync(Caller("a"), token).IsCompleted, "nobody waits");
        }

        private static async Task NewDetailsAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions { Window = TimeSpan.FromMinutes(5) }, store.StoreAsync);
            for (int i = 0; i < 20000; i++)
            {
                AuditRecord record = Denied("a", "refused");
                record.RequestType = "Resp:" + (i % 3 == 0 ? "SET" : "DEL");
                record.UrlPath = "/path/" + i.ToString(CultureInfo.InvariantCulture);
                queue.Post(record);
            }

            Check.True(queue.WaitAsync(Caller("a"), token).IsCompleted, "nobody waits");
            Check.True(queue.Units <= 600, "bounded: " + queue.Units);
            AuditRecord used = Denied("a", "credential used");
            used.EventType = AuditEventTypeEnum.CredentialUsed;
            queue.Post(used);
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            Check.Equal(20001L, CountOf(stored), "every event is counted");
            Check.True(stored.TrueForAll(r => r.TenantId == "ten_x" && r.PrincipalId == "a"), "all name tenant and principal");
            Check.True(stored.Exists(r => r.DenialReason == "credential used"), "another kind of event is still listed");
            HashSet<string> paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (AuditRecord record in stored)
            {
                if (record.StatusDescription != null && record.StatusDescription.StartsWith(AuditQueue.NotListed, StringComparison.Ordinal)) continue;
                Check.True(CountOf(new List<AuditRecord> { record }) == 1 && paths.Add(record.UrlPath ?? record.DenialReason!), "one record for one event: " + record.UrlPath + " " + record.DenialReason);
            }

            Check.True(paths.Count >= 500, "events with their own record: " + paths.Count);
            Check.True(queue.Units == 0, "nothing waits");
        }

        private static async Task ClaimsAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueueOptions options = new AuditQueueOptions { ShareLimit = 500, SummaryLimit = 500 };
            AuditQueue queue = new AuditQueue(options, store.StoreAsync);
            store.Hold();
            for (int a = 0; a < 3000; a++)
            {
                for (int i = 0; i < 20; i++) queue.Post(Anonymous("10.1." + (a / 250).ToString(CultureInfo.InvariantCulture) + "." + (a % 250).ToString(CultureInfo.InvariantCulture), i));
            }

            for (int i = 0; i < 5000; i++) queue.Post(Anonymous("2001:db8:1:1::" + i.ToString("x", CultureInfo.InvariantCulture), i));
            Check.True(queue.Units <= 1600, "bounded: " + queue.Units);
            AuditRecord victim = Denied("victim", "important");
            victim.UrlPath = "/mine";
            queue.Post(victim);
            queue.Post(Managed("victim", 1));
            Check.True(queue.WaitAsync(Caller("victim"), token).IsCompleted, "the principal does not wait");
            store.Release();
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            Check.Equal(65002L, CountOf(stored), "every event is counted");
            Check.Equal(2, stored.FindAll(r => r.PrincipalId == "victim" && r.TenantId == "ten_x" && (r.UrlPath == "/mine" || r.EventType == AuditEventTypeEnum.ScriptManaged)).Count, "the principal's records are whole");
            Check.True(stored.Exists(r => r.SourceIp == null && r.StatusDescription != null && r.StatusDescription.StartsWith(AuditQueue.NotListed, StringComparison.Ordinal)), "addresses are summarized");

            // One network is one caller: while the store hangs, it has the room of one.
            store.Hold();
            for (int i = 0; i < 5000; i++) queue.Post(Anonymous("2001:db8:2:2::" + i.ToString("x", CultureInfo.InvariantCulture), i));
            Check.True(queue.Units <= options.CallerLimit + 10, "units of one network: " + queue.Units);
            store.Release();
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            stored = store.Take();
            Check.Equal(5000L, CountOf(stored), "and their count");
        }

        private static async Task PrincipalsAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions { ShareLimit = 500 }, store.StoreAsync);
            store.Hold();
            for (int p = 0; p < 2000; p++)
            {
                for (int i = 0; i < 50; i++) queue.Post(Denied("usr" + p.ToString(CultureInfo.InvariantCulture), "event " + i.ToString(CultureInfo.InvariantCulture)));
            }

            Check.True(queue.Units <= 3100, "bounded: " + queue.Units);
            store.Release();
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            Check.Equal(100000L, CountOf(stored), "every event is counted");
            HashSet<string> names = new HashSet<string>();
            foreach (AuditRecord record in stored) names.Add(record.PrincipalId + "@" + record.TenantId);
            Check.Equal(2000, names.Count, "every principal is named, in its tenant");
        }

        private static async Task MemoryAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions(), store.StoreAsync);
            store.Hold();
            long before = GC.GetTotalMemory(true);
            for (int a = 0; a < 40; a++)
            {
                for (int i = 0; i < 2000; i++)
                {
                    AuditRecord record = Anonymous("10.0.0." + a.ToString(CultureInfo.InvariantCulture), i);
                    record.UrlPath = "/" + (a * 10000 + i).ToString(CultureInfo.InvariantCulture) + new string('x', 30000);
                    queue.Post(record);
                }
            }

            long held = (GC.GetTotalMemory(true) - before) / 1048576;
            Check.True(held < 60, "80,000 events with paths of 30,000 characters hold " + held + " MiB");
            store.Release();
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            Check.Equal(80000L, CountOf(store.Take()), "every event is counted");
        }

        private static async Task OutageAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions { RetryPause = TimeSpan.FromMilliseconds(50) }, store.StoreAsync);
            store.IsDown = true;
            for (int i = 0; i < 90; i++) queue.Post(Denied("a", "event " + i.ToString(CultureInfo.InvariantCulture)));
            await Task.Delay(300, token).ConfigureAwait(false);
            for (int i = 0; i < 90; i++) queue.Post(Denied("b", "event " + i.ToString(CultureInfo.InvariantCulture)));
            Check.Equal(0, store.Take().Count, "nothing is stored");
            store.IsDown = false;
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            Check.Equal(180, stored.Count, "everything is stored, once");
        }

        private static async Task StopAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User user = await f.TenantAsync("stop").ConfigureAwait(false);
                for (int i = 0; i < 5000; i++) f.Harness.Server.Audit!.Post(Managed(user.Id, i));
                Stopwatch time = Stopwatch.StartNew();
                await f.Harness.Server.Audit!.FlushAsync(token).ConfigureAwait(false);
                Check.True(time.ElapsedMilliseconds < 8000, "a flush of a full queue took " + time.ElapsedMilliseconds + " ms");
            }

            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions(), store.StoreAsync);
            store.IsDown = true;
            for (int i = 0; i < 5000; i++) queue.Post(Managed("a", i));
            using (CancellationTokenSource limit = new CancellationTokenSource(500))
            {
                bool stopped = false;
                try
                {
                    await queue.FlushAsync(null, limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    stopped = true;
                }

                Check.True(stopped, "a flush without a database ends with its token");
            }
        }

        private static async Task TurnsAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions { BatchSize = 10 }, store.StoreAsync);
            store.Hold();
            for (int i = 0; i < 900; i++) queue.Post(Managed("a", i));
            queue.Post(Denied("b", "mine"));
            for (int p = 0; p < 200; p++) queue.Post(Denied("c" + p.ToString(CultureInfo.InvariantCulture), "x"));
            AuditRecord searched = Denied("d", "searched");
            searched.TenantId = "ten_d";
            queue.Post(searched);
            Task search = queue.FlushAsync("ten_d", token);
            store.Release();
            await search.ConfigureAwait(false);
            await queue.FlushAsync(null, token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            Check.Equal(1102, stored.Count, "everything is stored");
            int position = stored.FindIndex(r => r.PrincipalId == "b");
            Check.True(position >= 0 && position < 30, "in one of the first batches: " + position);
            position = stored.FindIndex(r => r.PrincipalId == "d");
            Check.True(position >= 0 && position < 30, "searched first: " + position);
        }

        private static async Task BadRecordAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User user = await f.TenantAsync("bad").ConfigureAwait(false);
                AuditRecord first = DeniedIn(user.TenantId, "first");
                AuditRecord twin = DeniedIn(user.TenantId, "twin");
                twin.Id = first.Id;
                f.Harness.Server.Audit!.Post(first);
                f.Harness.Server.Audit.Post(twin);
                for (int i = 0; i < 20; i++) f.Harness.Server.Audit.Post(DeniedIn(user.TenantId, "good " + i.ToString(CultureInfo.InvariantCulture)));
                Check.Equal(21, (await f.RecordsAsync(user.TenantId, AuditEventTypeEnum.AuthorizationDenied).ConfigureAwait(false)).Count, "all but the second with the same ID");
            }
        }

        private static async Task FloodAsync(bool managed, CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User loud = await f.TenantAsync("loud").ConfigureAwait(false);
                User quiet = await f.TenantAsync("quiet").ConfigureAwait(false);
                string session = await f.Harness.UserTokenAsync(quiet.TenantId, quiet.Email, token).ConfigureAwait(false);
                long sent = 0;
                long stop = 0;
                List<RespPushClient> clients = new List<RespPushClient>();
                try
                {
                    // Signed in first: the flood throttles its principal, also for a sign-in.
                    List<Task> loops = new List<Task>();
                    for (int i = 0; i < 4; i++) clients.Add(await f.ConnectAsync(loud).ConfigureAwait(false));
                    foreach (RespPushClient client in clients)
                    {
                        loops.Add(Task.Run(async () =>
                        {
                            while (Interlocked.Read(ref stop) == 0)
                            {
                                long number = Interlocked.Increment(ref sent);
                                string reply = managed
                                    ? await client.CommandAsync("SCRIPT", "LOAD", "return " + number.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false)
                                    : await client.CommandAsync("FLUSHALL").ConfigureAwait(false);
                                Check.True(reply.StartsWith(managed ? "$40" : "-NOPERM", StringComparison.Ordinal) || (!managed && reply.StartsWith("-ERR too many refused requests", StringComparison.Ordinal)), reply);
                            }
                        }));
                    }

                    for (int i = 0; i < 3; i++)
                    {
                        await Task.Delay(managed ? 500 : 1500, token).ConfigureAwait(false);
                        using (RespPushClient other = await RespPushClient.ConnectAsync(f.Harness.RespPort, token).ConfigureAwait(false))
                        {
                            other.ReplyTimeout = TimeSpan.FromSeconds(20);
                            Check.Equal("+OK\r\n", await other.CommandAsync("AUTH", session).ConfigureAwait(false), "another tenant signs in during the flood");
                        }
                    }

                    Interlocked.Exchange(ref stop, 1);
                    await Task.WhenAll(loops).ConfigureAwait(false);
                }
                finally
                {
                    foreach (RespPushClient client in clients) client.Dispose();
                }

                // A refusal while the principal is throttled is counted in the throttle's record, written when it ends.
                long expected = Interlocked.Read(ref sent);
                if (!managed) await Task.Delay(6500, token).ConfigureAwait(false);
                long counted = await CountAsync(f, loud.TenantId, managed ? AuditEventTypeEnum.ScriptManaged : AuditEventTypeEnum.AuthorizationDenied, token).ConfigureAwait(false);
                long throttled = 0;
                foreach (AuditRecord record in await f.RecordsAsync(loud.TenantId, AuditEventTypeEnum.RateLimited).ConfigureAwait(false))
                {
                    if (record.DenialReason == CallerThrottle.ThrottledDenial) throttled += Int64.Parse(record.StatusDescription!.Split(' ')[0], CultureInfo.InvariantCulture);
                }

                Check.Equal(expected, counted + throttled, "every event is counted: " + counted + " recorded, " + throttled + " while throttled");
            }
        }

        private static async Task<long> CountAsync(WardenScriptFixture f, string tenantId, AuditEventTypeEnum type, CancellationToken token)
        {
            AuditFilter filter = new AuditFilter();
            filter.EventTypes = new List<AuditEventTypeEnum> { type };
            EnumerationQuery query = new EnumerationQuery { MaxResults = 1000 };
            long count = 0;
            while (true)
            {
                EnumerationResult<AuditRecord> page = await f.Harness.Server.Audit!.EnumerateAsync(tenantId, filter, query, token).ConfigureAwait(false);
                count += CountOf(page.Objects);
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) return count;
                query.ContinuationToken = page.ContinuationToken;
            }
        }

        private static long CountOf(List<AuditRecord> records)
        {
            long count = 0;
            foreach (AuditRecord record in records)
            {
                Match match = Regex.Match(record.DenialReason ?? record.StatusDescription ?? String.Empty, " \\(([0-9]+) times, last at [^)]+\\)$");
                count += match.Success ? long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 1;
            }

            return count;
        }

        private static AuditQueueSource Caller(string principalId)
        {
            return AuditQueueSource.Of(Managed(principalId, 0));
        }

        private static AuditRecord Denied(string principalId, string reason)
        {
            AuditRecord record = AuditRecordFactory.System(AuditEventTypeEnum.AuthorizationDenied, "ten_x", null);
            record.AuthenticationResult = AuthenticationResultEnum.Success;
            record.PrincipalId = principalId;
            record.DenialReason = reason;
            return record;
        }

        private static AuditRecord DeniedIn(string tenantId, string reason)
        {
            AuditRecord record = Denied("usr_x", reason);
            record.TenantId = tenantId;
            return record;
        }

        private static AuditRecord Managed(string principalId, int number)
        {
            AuditRecord record = Denied(principalId, String.Empty);
            record.EventType = AuditEventTypeEnum.ScriptManaged;
            record.DenialReason = null;
            record.StatusDescription = "script " + number.ToString(CultureInfo.InvariantCulture);
            return record;
        }

        private static AuditRecord Anonymous(string address, int number)
        {
            AuditRecord record = AuditRecordFactory.System(AuditEventTypeEnum.AuthFailure, null, "attempt");
            record.SourceIp = address;
            record.UrlPath = "/" + number.ToString(CultureInfo.InvariantCulture);
            return record;
        }
    }
}
