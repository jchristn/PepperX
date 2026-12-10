namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// W6.3: the request history store on the provider <see cref="WardenTestDatabase.Provider"/> selects. Entries with
    /// headers and session counters, filters and paging, tenant isolation, deletes that take the header rows with
    /// them, pruning, and summaries with every bucket filled, connection entries left out of latency averages, and more
    /// than 1000 buckets refused.
    /// </summary>
    public static class WardenRequestHistorySuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: "WardenRequestHistory",
                displayName: "Warden request history (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    Case("CreateRead", p + ": entries round trip with headers, bodies, and session counters", CreateReadAsync),
                    Case("Enumerate", p + ": enumeration omits bodies and headers, filters, and pages by token and offset", EnumerateAsync),
                    Case("TenantIsolation", p + ": tenant methods never see another tenant's entries or null-tenant entries", TenantIsolationAsync),
                    Case("Deletes", p + ": single and bulk deletes remove the entries' header rows", DeletesAsync),
                    Case("Prune", p + ": pruning removes old entries and their header rows", PruneAsync),
                    Case("Summary", p + ": every bucket is filled, counts and averages are right, the last bucket ends at the range end", SummaryAsync),
                    Case("SummaryConnections", p + ": connection entries are counted but left out of latency averages, and keep their durations", SummaryConnectionsAsync),
                    Case("SummaryLimits", p + ": more than 1000 buckets, an empty range, or a missing range is refused", SummaryLimitsAsync)
                });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<DatabaseDriverBase, Task> body)
        {
            return new TestCaseDescriptor("WardenRequestHistory", id, name, async _ =>
            {
                DatabaseSettings settings = WardenTestDatabase.NewSettings();
                DatabaseDriverBase db = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false);
                try
                {
                    await body(db).ConfigureAwait(false);
                }
                finally
                {
                    await db.DisposeAsync().ConfigureAwait(false);
                    await WardenTestDatabase.DropAsync(settings).ConfigureAwait(false);
                }
            });
        }

        /// <summary>
        /// An entry for tests.
        /// </summary>
        /// <param name="tenantId">Tenant, or null.</param>
        /// <param name="created">Creation time.</param>
        /// <param name="status">Status code.</param>
        /// <param name="durationMs">Duration.</param>
        /// <param name="path">Path.</param>
        /// <returns>The entry.</returns>
        public static RequestHistoryEntry Entry(string? tenantId, DateTime created, int status = 200, double durationMs = 10, string path = "/v1.0/tenants")
        {
            RequestHistoryEntry entry = new RequestHistoryEntry();
            entry.TenantId = tenantId;
            entry.UserId = tenantId == null ? null : "usr_" + tenantId;
            entry.PrincipalName = "user@example.com";
            entry.Protocol = ProtocolEnum.Management;
            entry.Method = "GET";
            entry.Path = path;
            entry.Url = path + "?maxResults=10";
            entry.StatusCode = status;
            entry.DurationMs = durationMs;
            entry.SourceIp = "127.0.0.1";
            entry.CreatedUtc = created;
            entry.CompletedUtc = created.AddMilliseconds(durationMs);
            return entry;
        }

        private static DateTime Ms(DateTime value)
        {
            return new DateTime(value.Ticks - (value.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
        }

        private static async Task<long> HeaderRowsAsync(DatabaseDriverBase db)
        {
            DataTable table = await db.ExecuteQueryAsync("SELECT COUNT(*) AS c FROM requesthistoryheaders").ConfigureAwait(false);
            return RowReader.GetInt64(table.Rows[0], "c");
        }

        private static async Task CreateReadAsync(DatabaseDriverBase db)
        {
            DateTime now = Ms(DateTime.UtcNow);
            RequestHistoryEntry entry = Entry("ten_a", now, 201, 12.5);
            entry.Method = "POST";
            entry.RequestHeaders["Content-Type"] = "application/json";
            entry.RequestHeaders["X-Correlation-Id"] = "corr-1";
            entry.ResponseHeaders["Content-Type"] = "application/json";
            entry.RequestBody = "{\"name\":\"a\"}";
            entry.RequestBodyBytes = 12;
            entry.ResponseBody = "{\"id\":\"x\"}";
            entry.ResponseBodyBytes = 10;
            entry.ResponseBodyTruncated = true;
            await db.RequestHistory.CreateAsync(entry).ConfigureAwait(false);

            RequestHistoryEntry read = (await db.RequestHistory.ReadAsync("ten_a", entry.Id).ConfigureAwait(false))!;
            Check.NotNull(read, "read in tenant");
            Check.True(read.Id.StartsWith("req_", StringComparison.Ordinal), "req_ prefix");
            Check.Equal("usr_ten_a", read.UserId, "user");
            Check.Equal("user@example.com", read.PrincipalName, "principal");
            Check.Equal(ProtocolEnum.Management, read.Protocol, "protocol");
            Check.Equal("POST", read.Method, "method");
            Check.Equal("/v1.0/tenants", read.Path, "path");
            Check.Equal("/v1.0/tenants?maxResults=10", read.Url, "url");
            Check.Equal(201, read.StatusCode, "status");
            Check.Equal(12.5, read.DurationMs, "duration");
            Check.Equal("127.0.0.1", read.SourceIp, "source");
            Check.Equal("{\"name\":\"a\"}", read.RequestBody, "request body");
            Check.Equal(12L, read.RequestBodyBytes, "request bytes");
            Check.Equal("{\"id\":\"x\"}", read.ResponseBody, "response body");
            Check.True(read.ResponseBodyTruncated && !read.RequestBodyTruncated, "truncation flags");
            Check.Equal(2, read.RequestHeaders.Count, "request headers");
            Check.Equal("corr-1", read.RequestHeaders["x-correlation-id"], "headers are case-insensitive");
            Check.Equal(1, read.ResponseHeaders.Count, "response headers");
            Check.Equal(now, read.CreatedUtc, "created");
            Check.Equal((DateTime?)now.AddMilliseconds(12.5), read.CompletedUtc, "completed");
            Check.True(read.SessionCommands == null && read.SessionDenials == null, "no session counters on HTTP entries");

            RequestHistoryEntry session = Entry("ten_a", now, 200, 5000, "/resp");
            session.Protocol = ProtocolEnum.Resp;
            session.Method = RequestHistoryEntry.SessionMethod;
            session.SessionCommands = 42;
            session.SessionDenials = 3;
            await db.RequestHistory.CreateAsync(session).ConfigureAwait(false);
            RequestHistoryEntry readSession = (await db.RequestHistory.ReadAsync(session.Id).ConfigureAwait(false))!;
            Check.Equal((long?)42, readSession.SessionCommands, "commands");
            Check.Equal((long?)3, readSession.SessionDenials, "denials");
            Check.Equal(0, readSession.RequestHeaders.Count + readSession.ResponseHeaders.Count, "counters are not headers");

            RequestHistoryEntry many = Entry(null, now);
            for (int i = 0; i < 200; i++) many.RequestHeaders["x-h" + i] = "v";
            await db.RequestHistory.CreateAsync(many).ConfigureAwait(false);
            Check.Equal(128, (await db.RequestHistory.ReadAsync(many.Id).ConfigureAwait(false))!.RequestHeaders.Count, "headers capped at 128 per direction");
        }

        private static async Task EnumerateAsync(DatabaseDriverBase db)
        {
            DateTime t0 = Ms(DateTime.UtcNow.AddHours(-1));
            HashSet<string> ids = new HashSet<string>();
            for (int i = 0; i < 7; i++)
            {
                RequestHistoryEntry e = Entry("ten_a", i < 3 ? t0 : t0.AddMinutes(i), i % 2 == 0 ? 200 : 404, 10, i == 6 ? "/v1.0/tenants/ten_a/Users" : "/v1.0/tenants");
                e.RequestBody = "secret body";
                e.RequestHeaders["Accept"] = "*/*";
                if (i == 5)
                {
                    e.Method = "DELETE";
                    e.Protocol = ProtocolEnum.Rest;
                }

                await db.RequestHistory.CreateAsync(e).ConfigureAwait(false);
                ids.Add(e.Id);
            }

            EnumerationResult<RequestHistoryEntry> all = await db.RequestHistory.EnumerateAsync("ten_a", null, null).ConfigureAwait(false);
            Check.Equal(7L, all.TotalRecords, "all");
            foreach (RequestHistoryEntry e in all.Objects) Check.True(e.RequestBody == null && e.RequestHeaders.Count == 0, "bodies and headers omitted");
            Check.True(all.Objects[0].CreatedUtc >= all.Objects[6].CreatedUtc, "newest first by default");

            Check.Equal(3L, (await db.RequestHistory.EnumerateAsync("ten_a", new RequestHistoryFilter { StatusCode = 404 }, null).ConfigureAwait(false)).TotalRecords, "status");
            Check.Equal(1L, (await db.RequestHistory.EnumerateAsync("ten_a", new RequestHistoryFilter { Method = "delete" }, null).ConfigureAwait(false)).TotalRecords, "method, case-insensitive");
            Check.Equal(1L, (await db.RequestHistory.EnumerateAsync("ten_a", new RequestHistoryFilter { Protocol = ProtocolEnum.Rest }, null).ConfigureAwait(false)).TotalRecords, "protocol");
            Check.Equal(1L, (await db.RequestHistory.EnumerateAsync("ten_a", new RequestHistoryFilter { PathContains = "/USERS" }, null).ConfigureAwait(false)).TotalRecords, "path contains, case-insensitive");
            Check.Equal(0L, (await db.RequestHistory.EnumerateAsync("ten_a", new RequestHistoryFilter { PathContains = "%" }, null).ConfigureAwait(false)).TotalRecords, "LIKE wildcards are literal");
            Check.Equal(7L, (await db.RequestHistory.EnumerateAsync("ten_a", new RequestHistoryFilter { UserId = "usr_ten_a" }, null).ConfigureAwait(false)).TotalRecords, "user");
            Check.Equal(3L, (await db.RequestHistory.EnumerateAsync("ten_a", new RequestHistoryFilter { FromUtc = t0, ToUtc = t0.AddMinutes(3) }, null).ConfigureAwait(false)).TotalRecords, "range");

            HashSet<string> seen = new HashSet<string>();
            EnumerationQuery q = new EnumerationQuery { MaxResults = 3, Ordering = EnumerationOrderEnum.CreatedAscending };
            int pages = 0;
            while (true)
            {
                EnumerationResult<RequestHistoryEntry> page = await db.RequestHistory.EnumerateAsync("ten_a", null, q).ConfigureAwait(false);
                foreach (RequestHistoryEntry e in page.Objects) Check.True(seen.Add(e.Id), "no duplicates");
                pages++;
                if (page.EndOfResults) break;
                q.ContinuationToken = page.ContinuationToken;
            }

            Check.Equal(3, pages, "three pages");
            Check.True(seen.SetEquals(ids), "no gaps");
        }

        private static async Task TenantIsolationAsync(DatabaseDriverBase db)
        {
            DateTime now = Ms(DateTime.UtcNow);
            RequestHistoryEntry a = Entry("ten_a", now);
            RequestHistoryEntry b = Entry("ten_b", now);
            RequestHistoryEntry anonymous = Entry(null, now, 401);
            await db.RequestHistory.CreateAsync(a).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(b).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(anonymous).ConfigureAwait(false);

            Check.True(await db.RequestHistory.ReadAsync("ten_b", a.Id).ConfigureAwait(false) == null, "read across tenants");
            Check.True(await db.RequestHistory.ReadAsync("ten_a", anonymous.Id).ConfigureAwait(false) == null, "tenant read of a null-tenant entry");
            EnumerationResult<RequestHistoryEntry> onlyA = await db.RequestHistory.EnumerateAsync("ten_a", new RequestHistoryFilter { TenantId = "ten_b" }, null).ConfigureAwait(false);
            Check.True(onlyA.TotalRecords == 1 && onlyA.Objects[0].Id == a.Id, "tenant enumeration ignores filter.TenantId");
            await Check.ThrowsAsync<EnumerationQueryException>(() => db.RequestHistory.EnumerateAsync("ten_a", null, new EnumerationQuery { ContinuationToken = b.Id }), "another tenant's entry is not a token").ConfigureAwait(false);
            Check.False(await db.RequestHistory.DeleteAsync("ten_b", a.Id).ConfigureAwait(false), "delete across tenants");
            Check.Equal(0L, await db.RequestHistory.DeleteManyAsync("ten_c", null).ConfigureAwait(false), "bulk delete in an empty tenant");
            RequestHistoryFilter summary = new RequestHistoryFilter { FromUtc = now.AddMinutes(-1), ToUtc = now.AddMinutes(1), BucketMinutes = 1 };
            Check.Equal(1L, (await db.RequestHistory.SummarizeAsync("ten_a", summary).ConfigureAwait(false)).TotalCount, "tenant summary");
            Check.Equal(3L, (await db.RequestHistory.SummarizeAsync(summary).ConfigureAwait(false)).TotalCount, "system summary");
            Check.Equal(3L, (await db.RequestHistory.EnumerateAsync(null, null).ConfigureAwait(false)).TotalRecords, "system sees every entry");
            Check.Equal(1L, (await db.RequestHistory.EnumerateAsync(new RequestHistoryFilter { TenantId = "ten_b" }, null).ConfigureAwait(false)).TotalRecords, "system narrowed to B");
        }

        private static async Task DeletesAsync(DatabaseDriverBase db)
        {
            DateTime now = Ms(DateTime.UtcNow);
            List<RequestHistoryEntry> entries = new List<RequestHistoryEntry>();
            for (int i = 0; i < 4; i++)
            {
                RequestHistoryEntry e = Entry(i < 3 ? "ten_a" : "ten_b", now, i == 0 ? 500 : 200);
                e.RequestHeaders["Accept"] = "*/*";
                e.ResponseHeaders["Content-Type"] = "application/json";
                await db.RequestHistory.CreateAsync(e).ConfigureAwait(false);
                entries.Add(e);
            }

            Check.Equal(8L, await HeaderRowsAsync(db).ConfigureAwait(false), "eight header rows");
            Check.True(await db.RequestHistory.DeleteAsync("ten_a", entries[1].Id).ConfigureAwait(false), "tenant delete");
            Check.Equal(6L, await HeaderRowsAsync(db).ConfigureAwait(false), "headers deleted with the entry");
            Check.Equal(1L, await db.RequestHistory.DeleteManyAsync("ten_a", new RequestHistoryFilter { StatusCode = 500 }).ConfigureAwait(false), "bulk delete by filter");
            Check.Equal(4L, await HeaderRowsAsync(db).ConfigureAwait(false), "headers deleted in bulk");
            Check.True(await db.RequestHistory.DeleteAsync(entries[3].Id).ConfigureAwait(false), "system delete");
            Check.Equal(1L, await db.RequestHistory.DeleteManyAsync(null).ConfigureAwait(false), "system bulk delete");
            Check.Equal(0L, await HeaderRowsAsync(db).ConfigureAwait(false), "no header rows left");
        }

        private static async Task PruneAsync(DatabaseDriverBase db)
        {
            DateTime now = Ms(DateTime.UtcNow);
            RequestHistoryEntry old = Entry("ten_a", now.AddDays(-31));
            old.RequestHeaders["Accept"] = "*/*";
            RequestHistoryEntry recent = Entry("ten_a", now.AddDays(-29));
            recent.RequestHeaders["Accept"] = "*/*";
            await db.RequestHistory.CreateAsync(old).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(recent).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(Entry(null, now.AddDays(-40))).ConfigureAwait(false);

            AccountingPruner pruner = new AccountingPruner(db, () => 30, () => 365);
            Check.Equal(2L, await pruner.RunOnceAsync().ConfigureAwait(false), "two pruned");
            Check.True(await db.RequestHistory.ReadAsync(old.Id).ConfigureAwait(false) == null, "old gone");
            Check.NotNull(await db.RequestHistory.ReadAsync(recent.Id).ConfigureAwait(false), "recent kept");
            Check.Equal(1L, await HeaderRowsAsync(db).ConfigureAwait(false), "old headers gone");

            pruner.InitialDelay = TimeSpan.Zero;
            pruner.Interval = TimeSpan.FromSeconds(1);
            pruner.Start();
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (pruner.Passes < 3 && DateTime.UtcNow < deadline) await Task.Delay(100).ConfigureAwait(false);
            await pruner.DisposeAsync().ConfigureAwait(false);
            Check.True(pruner.Passes >= 3, "background loop runs on its interval");
        }

        private static async Task SummaryAsync(DatabaseDriverBase db)
        {
            DateTime from = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
            DateTime to = from.AddMinutes(70);
            await db.RequestHistory.CreateAsync(Entry("ten_a", from, 200, 10)).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(Entry("ten_a", from.AddMinutes(14).AddSeconds(59), 404, 30)).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(Entry("ten_a", from.AddMinutes(15), 200, 50)).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(Entry("ten_a", from.AddMinutes(65), 503, 100)).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(Entry("ten_a", to, 200, 1)).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(Entry("ten_a", from.AddSeconds(-1), 200, 1)).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(Entry("ten_b", from.AddMinutes(1), 200, 1)).ConfigureAwait(false);

            RequestHistoryFilter filter = new RequestHistoryFilter { FromUtc = from, ToUtc = to, BucketMinutes = 15 };
            RequestHistorySummary summary = await db.RequestHistory.SummarizeAsync("ten_a", filter).ConfigureAwait(false);
            Check.Equal(5, summary.Buckets.Count, "70 minutes in 15-minute buckets is 5, all present");
            Check.Equal(4L, summary.TotalCount, "range is [from, to)");
            Check.Equal(2L, summary.TotalSuccess, "successes");
            Check.Equal(2L, summary.TotalFailure, "failures");
            Check.Equal(47.5, summary.AverageDurationMs, "average");
            Check.Equal(from, summary.Buckets[0].BucketStartUtc, "first start");
            Check.Equal(from.AddMinutes(15), summary.Buckets[0].BucketEndUtc, "first end");
            Check.Equal(1L, summary.Buckets[0].SuccessCount, "bucket 0 success");
            Check.Equal(1L, summary.Buckets[0].FailureCount, "bucket 0 failure (14:59 is still bucket 0)");
            Check.Equal(20.0, summary.Buckets[0].AverageDurationMs, "bucket 0 average");
            Check.Equal(1L, summary.Buckets[1].SuccessCount, "bucket 1 starts exactly at 15 minutes");
            Check.Equal(0L, summary.Buckets[2].SuccessCount + summary.Buckets[2].FailureCount, "empty bucket present");
            Check.Equal(0.0, summary.Buckets[2].AverageDurationMs, "empty bucket average");
            Check.Equal(1L, summary.Buckets[4].FailureCount, "last bucket");
            Check.Equal(to, summary.Buckets[4].BucketEndUtc, "last bucket ends at the range end");

            RequestHistoryFilter narrow = new RequestHistoryFilter { FromUtc = from, ToUtc = to, BucketMinutes = 15, StatusCode = 503 };
            Check.Equal(1L, (await db.RequestHistory.SummarizeAsync("ten_a", narrow).ConfigureAwait(false)).TotalCount, "filters apply to summaries");

            RequestHistoryFilter fine = new RequestHistoryFilter { FromUtc = from, ToUtc = from.AddMinutes(1000), BucketMinutes = 1 };
            RequestHistorySummary thousand = await db.RequestHistory.SummarizeAsync(fine).ConfigureAwait(false);
            Check.Equal(1000, thousand.Buckets.Count, "exactly 1000 buckets allowed");
            Check.Equal(6L, thousand.TotalCount, "system summary over every tenant");
        }

        private static RequestHistoryEntry Connection(DateTime created, ProtocolEnum protocol, string method, int status, double durationMs)
        {
            RequestHistoryEntry entry = Entry("ten_a", created, status, durationMs, "/" + protocol.ToString().ToLowerInvariant());
            entry.Protocol = protocol;
            entry.Method = method;
            if (method == RequestHistoryEntry.SessionMethod)
            {
                entry.SessionCommands = 12;
                entry.SessionDenials = 0;
            }

            return entry;
        }

        private static async Task SummaryConnectionsAsync(DatabaseDriverBase db)
        {
            Check.True(RequestHistoryEntry.IsConnection("SESSION", 200), "SESSION is a connection");
            Check.True(RequestHistoryEntry.IsConnection("GET", 101), "an accepted upgrade is a connection");
            Check.False(RequestHistoryEntry.IsConnection("GET", 401), "a refused upgrade is a request");
            Check.False(RequestHistoryEntry.IsConnection("session", 200), "the method match is exact");
            Check.False(RequestHistoryEntry.IsConnection(null, 200), "no method is a request");

            DateTime from = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
            DateTime to = from.AddMinutes(30);
            RequestHistoryEntry resp = Connection(from.AddMinutes(1), ProtocolEnum.Resp, RequestHistoryEntry.SessionMethod, 200, 830000);
            await db.RequestHistory.CreateAsync(Entry("ten_a", from, 200, 10)).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(Entry("ten_a", from.AddMinutes(2), 404, 30)).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(resp).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(Connection(from.AddMinutes(3), ProtocolEnum.WebSocket, "GET", 101, 380000)).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(Connection(from.AddMinutes(4), ProtocolEnum.WebSocket, "GET", 401, 2)).ConfigureAwait(false);
            await db.RequestHistory.CreateAsync(Connection(from.AddMinutes(20), ProtocolEnum.McpTcp, RequestHistoryEntry.SessionMethod, 504, 39000)).ConfigureAwait(false);

            RequestHistoryFilter filter = new RequestHistoryFilter { FromUtc = from, ToUtc = to, BucketMinutes = 15 };
            RequestHistorySummary summary = await db.RequestHistory.SummarizeAsync("ten_a", filter).ConfigureAwait(false);
            Check.Equal(6L, summary.TotalCount, "connections are counted");
            Check.Equal(3L, summary.TotalSuccess, "a 101 upgrade is a success");
            Check.Equal(3L, summary.TotalFailure, "404, refused upgrade, and the 504 connection");
            Check.Equal(3L, summary.TotalConnections, "two SESSION entries and one accepted upgrade");
            Check.Equal(14.0, summary.AverageDurationMs, "average over the three requests only: (10 + 30 + 2) / 3");
            Check.Equal(2L, summary.Buckets[0].ConnectionCount, "bucket 0 connections");
            Check.Equal(14.0, summary.Buckets[0].AverageDurationMs, "bucket 0 average leaves connections out");
            Check.Equal(1L, summary.Buckets[1].ConnectionCount, "bucket 1 connections");
            Check.Equal(1L, summary.Buckets[1].FailureCount, "bucket 1 still counts the connection");
            Check.Equal(0.0, summary.Buckets[1].AverageDurationMs, "a bucket with only connections has no latency");

            RequestHistoryFilter respOnly = new RequestHistoryFilter { FromUtc = from, ToUtc = to, BucketMinutes = 15, Protocol = ProtocolEnum.Resp };
            RequestHistorySummary respSummary = await db.RequestHistory.SummarizeAsync("ten_a", respOnly).ConfigureAwait(false);
            Check.Equal(1L, respSummary.TotalCount, "protocol filter applies");
            Check.Equal(1L, respSummary.TotalConnections, "the RESP connection");
            Check.Equal(0.0, respSummary.AverageDurationMs, "no request latency among connections");

            RequestHistoryEntry? read = await db.RequestHistory.ReadAsync("ten_a", resp.Id).ConfigureAwait(false);
            Check.NotNull(read, "connection entry readable");
            Check.Equal(830000.0, read!.DurationMs, "the connection keeps how long it was open");

            RequestHistorySummary empty = RequestHistorySummaryBuilder.Build(filter, RequestHistorySummaryBuilder.Validate(filter), new DataTable());
            Check.Equal(0L, empty.TotalConnections, "no rows, no connections");
            Check.Equal(0.0, empty.AverageDurationMs, "no rows, no average");
        }

        private static async Task SummaryLimitsAsync(DatabaseDriverBase db)
        {
            DateTime from = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => db.RequestHistory.SummarizeAsync("ten_a", new RequestHistoryFilter { FromUtc = from, ToUtc = from.AddMinutes(1001), BucketMinutes = 1 }), "1001 buckets refused").ConfigureAwait(false);
            await Check.ThrowsAsync<ArgumentOutOfRangeException>(() => db.RequestHistory.SummarizeAsync(new RequestHistoryFilter { FromUtc = from, ToUtc = from.AddDays(365), BucketMinutes = 60 }), "a year of hours refused").ConfigureAwait(false);
            await Check.ThrowsAsync<ArgumentException>(() => db.RequestHistory.SummarizeAsync("ten_a", new RequestHistoryFilter { FromUtc = from, ToUtc = from }), "empty range refused").ConfigureAwait(false);
            await Check.ThrowsAsync<ArgumentException>(() => db.RequestHistory.SummarizeAsync("ten_a", new RequestHistoryFilter { ToUtc = from }), "missing start refused").ConfigureAwait(false);
            Check.Throws<ArgumentOutOfRangeException>(() => new RequestHistoryFilter { BucketMinutes = 0 }, "zero-width bucket refused");
        }
    }
}
