namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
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
                    new TestCaseDescriptor(_SuiteId, "Bounded", "While the store hangs, a source holds a bounded number of events, has to wait, and loses no count", ct => BoundedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Turns", "An event of another tenant does not wait behind a tenant's backlog", ct => TurnsAsync(ct)),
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
            await queue.FlushAsync(token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            Check.Equal(1012L, CountOf(stored), "events");
            Check.True(stored.Count >= 12 && stored.Count <= 14, "records: " + stored.Count);
            foreach (AuditRecord record in stored)
            {
                bool counted = record.DenialReason!.EndsWith("Z)", StringComparison.Ordinal);
                Check.True(!counted || record.DenialReason.Length <= 1024, "the count is not cut off");
            }

            queue.Post(Denied("a", "same"));
            await queue.FlushAsync(token).ConfigureAwait(false);
            stored = store.Take();
            Check.Equal(1, stored.Count, "a later event");
            Check.Equal("same", stored[0].DenialReason, "without a number");
            Check.Equal(0, queue.Units, "nothing waits");
        }

        private static async Task BoundedAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions { SourceLimit = 100, TotalLimit = 1000, BatchSize = 10 }, store.StoreAsync);
            store.Hold();
            for (int i = 0; i < 99; i++) queue.Post(Denied("a", "event " + i.ToString(CultureInfo.InvariantCulture)));
            Check.True(queue.WaitAsync("b", null, token).IsCompleted, "another tenant does not wait");
            for (int i = 99; i < 10000; i++) queue.Post(Denied("a", "event " + i.ToString(CultureInfo.InvariantCulture)));
            Check.True(queue.Units <= 210, "bounded: " + queue.Units);
            Task waiting = queue.WaitAsync("a", null, token).AsTask();
            await Task.Delay(100, token).ConfigureAwait(false);
            Check.False(waiting.IsCompleted, "the tenant waits");
            Check.True(queue.WaitAsync("b", null, token).IsCompleted, "another tenant still does not wait");

            for (int t = 0; t < 1000; t++)
            {
                for (int i = 0; i < 20; i++) queue.Post(Denied("t" + t.ToString(CultureInfo.InvariantCulture), "event " + i.ToString(CultureInfo.InvariantCulture)));
            }

            Check.True(queue.Units <= 1100, "bounded for all together: " + queue.Units);
            store.Release();
            await waiting.WaitAsync(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
            await queue.FlushAsync(token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            Check.Equal(30000L, CountOf(stored), "every event is counted");
            Check.True(stored.Exists(r => r.TenantId == "a" && r.StatusDescription != null && r.StatusDescription.StartsWith(AuditQueue.NotListed, StringComparison.Ordinal)), "the tenant's record of the rest");
            Check.Equal(0, queue.Units, "nothing waits");
        }

        private static async Task TurnsAsync(CancellationToken token)
        {
            AuditStoreProbe store = new AuditStoreProbe();
            AuditQueue queue = new AuditQueue(new AuditQueueOptions { BatchSize = 10 }, store.StoreAsync);
            store.Hold();
            for (int i = 0; i < 900; i++) queue.Post(Denied("a", "event " + i.ToString(CultureInfo.InvariantCulture)));
            queue.Post(Denied("b", "mine"));
            store.Release();
            await queue.FlushAsync(token).ConfigureAwait(false);
            List<AuditRecord> stored = store.Take();
            int position = stored.FindIndex(r => r.TenantId == "b");
            Check.True(position >= 0 && position < 20, "in the first or second batch: " + position);
        }

        private static async Task BadRecordAsync(CancellationToken token)
        {
            await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false).ConfigureAwait(false))
            {
                User user = await f.TenantAsync("bad").ConfigureAwait(false);
                AuditRecord first = Denied(user.TenantId, "first");
                AuditRecord twin = Denied(user.TenantId, "twin");
                twin.Id = first.Id;
                f.Harness.Server.Audit!.Post(first);
                f.Harness.Server.Audit.Post(twin);
                for (int i = 0; i < 20; i++) f.Harness.Server.Audit.Post(Denied(user.TenantId, "good " + i.ToString(CultureInfo.InvariantCulture)));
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
                    List<Task> loops = new List<Task>();
                    for (int i = 0; i < 4; i++)
                    {
                        RespPushClient client = await f.ConnectAsync(loud).ConfigureAwait(false);
                        clients.Add(client);
                        loops.Add(Task.Run(async () =>
                        {
                            while (Interlocked.Read(ref stop) == 0)
                            {
                                long number = Interlocked.Increment(ref sent);
                                string reply = managed
                                    ? await client.CommandAsync("SCRIPT", "LOAD", "return " + number.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false)
                                    : await client.CommandAsync("FLUSHALL").ConfigureAwait(false);
                                Check.True(reply.StartsWith(managed ? "$40" : "-NOPERM", StringComparison.Ordinal), reply);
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

                long expected = Interlocked.Read(ref sent);
                long counted = await CountAsync(f, loud.TenantId, managed ? AuditEventTypeEnum.ScriptManaged : AuditEventTypeEnum.AuthorizationDenied, token).ConfigureAwait(false);
                Check.Equal(expected, counted, "every event is counted");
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

        private static AuditRecord Denied(string tenantId, string reason)
        {
            AuditRecord record = AuditRecordFactory.System(AuditEventTypeEnum.AuthorizationDenied, tenantId, null);
            record.DenialReason = reason;
            return record;
        }
    }
}
