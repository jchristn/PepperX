namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Analytics;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Enums;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// T-ANL-23 to T-ANL-42 (M25-16), per target: rollups of every tier against a direct aggregation, bucket
    /// alignment and points per range, tier choice, <c>Partial</c>, top-N with <c>(other)</c>, filters, cube rows,
    /// restart read-back, retention, Memory bounds, request history, and reset.
    /// </summary>
    public static class AnalyticsRollupSuite
    {
        #region Private-Members

        private const string SuiteId = "AnalyticsRollup";
        private const string NodeA = "node-a";
        private const string NodeB = "node-b";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite for the Durable target.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return Build(TestTargetEnum.Durable);
        }

        /// <summary>
        /// Build the suite for a target: on Durable the Memory-only cases are skipped; the Memory build is meant for
        /// <c>TestTarget.Retarget</c> with <see cref="MemorySkips"/>.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            string? durable = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            IReadOnlyDictionary<string, string>? skips = target == TestTargetEnum.Durable ? DurableSkips : null;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-ANL-23", "Every tier's series rows equal a direct aggregation of the same minutes", durable, async ct =>
            {
                await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                {
                    List<AnalyticsMinuteRollup> minutes = await WriteMinutesAsync(h, NodeA, PastStart(), 150, ct);
                    foreach (int tier in AnalyticsTiers.Minutes)
                    {
                        Dictionary<DateTime, AnalyticsMinuteRollup> expected = Aggregate(minutes, tier);
                        List<AnalyticsStoredBucket> stored = await h.Store.ReadBucketsAsync(new AnalyticsBucketQuery { Tier = tier, FromUtc = DateTime.MinValue, ToUtc = DateTime.MaxValue, Series = true }, ct);
                        Check.Equal(expected.Count, stored.Count, "tier " + tier + " bucket count");
                        foreach (AnalyticsStoredBucket b in stored) CompareSeries(expected[b.BucketUtc], b.Rows, "tier " + tier + " " + b.BucketUtc.ToString("O"));
                    }
                }
            }));

            cases.Add(Case("T-ANL-24", "Every tier's container and dimension rows equal a direct aggregation, and query totals match", durable, async ct =>
            {
                await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                {
                    List<AnalyticsMinuteRollup> minutes = await WriteMinutesAsync(h, NodeA, PastStart(), 75, ct);
                    foreach (int tier in AnalyticsTiers.Minutes)
                    {
                        Dictionary<DateTime, AnalyticsMinuteRollup> expected = Aggregate(minutes, tier);
                        List<AnalyticsStoredBucket> stored = await h.Store.ReadBucketsAsync(new AnalyticsBucketQuery { Tier = tier, FromUtc = DateTime.MinValue, ToUtc = DateTime.MaxValue, Series = false, Containers = true, Dimensions = true }, ct);
                        foreach (AnalyticsStoredBucket b in stored)
                        {
                            AnalyticsMinuteRollup e = expected[b.BucketUtc];
                            Check.Equal(e.Containers.Count, b.Rows.Containers.Count, "tier " + tier + " container rows");
                            foreach (AnalyticsContainerRollup c in b.Rows.Containers)
                            {
                                AnalyticsContainerRollup ec = e.GetOrAddContainer(c.ContainerId, c.Protocol);
                                Check.Equal(ec.RequestCount, c.RequestCount, "container requests");
                                Check.Equal(ec.ErrorCount, c.ErrorCount, "container errors");
                                Check.Equal(ec.ServerErrorCount, c.ServerErrorCount, "container server errors");
                                Check.Equal(ec.BytesOut, c.BytesOut, "container bytes out");
                                Check.True(ec.Total.ContentEquals(c.Total), "container histogram");
                            }
                            Check.Equal(e.Dimensions.Count, b.Rows.Dimensions.Count, "tier " + tier + " dimension rows");
                            foreach (AnalyticsDimensionRollup d in b.Rows.Dimensions)
                            {
                                Check.Equal(e.GetOrAddDimension(d.Kind, d.Protocol, d.Value).Count, d.Count, "dimension " + d.Value);
                            }
                        }
                    }

                    long direct = 0;
                    foreach (AnalyticsMinuteRollup m in minutes) direct += m.RequestCount;
                    AnalyticsSeriesResponse series = (AnalyticsSeriesResponse)await h.Query.QueryAsync(Parse(AnalyticsViewEnum.Series, "fromUtc", Iso(PastStart()), "toUtc", Iso(PastStart().AddMinutes(75))), ct);
                    Check.Equal(direct, series.Totals.Count, "query totals equal the direct sum");
                }
            }));

            string[] ranges = new string[] { "hour", "day", "week", "month" };
            int[] tiers = new int[] { 1, 15, 60, 360 };
            int[] points = new int[] { 60, 96, 168, 120 };
            for (int i = 0; i < 4; i++)
            {
                string range = ranges[i];
                int tier = tiers[i];
                int count = points[i];
                cases.Add(Case("T-ANL-" + (25 + i), "range=" + range + " gives " + count + " aligned " + tier + "-minute buckets ending at the open bucket", durable, async ct =>
                {
                    await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                    {
                        DateTime now = DateTime.UtcNow;
                        AnalyticsSeriesResponse r = (AnalyticsSeriesResponse)await h.Query.QueryAsync(Parse(AnalyticsViewEnum.Series, "range", range), ct);
                        Check.Equal(tier, r.BucketMinutes, "bucket minutes");
                        Check.Equal(tier * 60, r.BucketSeconds, "bucket seconds");
                        Check.Equal(AnalyticsTiers.Resolution(tier), r.Resolution, "resolution");
                        Check.Equal(1, r.Series.Count, "one series without groupBy");
                        List<AnalyticsPoint> p = r.Series[0].Points;
                        Check.Equal(count, p.Count, "points");
                        DateTime open = AnalyticsTiers.Floor(now, tier);
                        Check.True(p[p.Count - 1].BucketStartUtc == open || p[p.Count - 1].BucketStartUtc == AnalyticsTiers.Floor(DateTime.UtcNow, tier), "last point is the open bucket");
                        Check.True(p[p.Count - 1].Open, "last point open");
                        Check.False(p[0].Open, "first point closed");
                        Check.Equal(r.ToUtc, p[p.Count - 1].BucketStartUtc.AddMinutes(tier), "ToUtc is the end of the open bucket");
                        Check.Equal(r.FromUtc, r.ToUtc.AddMinutes(-count * tier), "FromUtc");
                        for (int j = 0; j < p.Count; j++)
                        {
                            Check.Equal(0L, p[j].BucketStartUtc.Ticks % (TimeSpan.TicksPerMinute * tier), "aligned to UTC multiples");
                            if (j > 0) Check.Equal(p[j - 1].BucketStartUtc.AddMinutes(tier), p[j].BucketStartUtc, "contiguous");
                        }
                    }
                }));
            }

            cases.Add(Case("T-ANL-29", "A custom window picks the smallest tier with at most 360 points, and an explicit bucketMinutes is honored", durable, async ct =>
            {
                await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                {
                    DateTime to = AnalyticsTiers.Floor(DateTime.UtcNow, 360);
                    KeyValuePair<double, int>[] expect = new KeyValuePair<double, int>[]
                    {
                        new KeyValuePair<double, int>(3, 1),
                        new KeyValuePair<double, int>(48, 15),
                        new KeyValuePair<double, int>(240, 60),
                        new KeyValuePair<double, int>(24 * 60, 360)
                    };
                    foreach (KeyValuePair<double, int> e in expect)
                    {
                        AnalyticsSeriesResponse r = (AnalyticsSeriesResponse)await h.Query.QueryAsync(Parse(AnalyticsViewEnum.Series, "fromUtc", Iso(to.AddHours(-e.Key)), "toUtc", Iso(to)), ct);
                        Check.Equal(e.Value, r.BucketMinutes, e.Key + " hours");
                        Check.Equal(AnalyticsTiers.Resolution(e.Value), r.Resolution, "resolution of " + e.Key + " hours");
                        Check.True(r.Series[0].Points.Count <= 360, "at most 360 points");
                    }
                    AnalyticsSeriesResponse forced = (AnalyticsSeriesResponse)await h.Query.QueryAsync(Parse(AnalyticsViewEnum.Series, "fromUtc", Iso(to.AddHours(-3)), "toUtc", Iso(to), "bucketMinutes", "15"), ct);
                    Check.Equal(15, forced.BucketMinutes, "bucketMinutes=15");
                    Check.Equal(12, forced.Series[0].Points.Count, "12 quarter hours");
                    bool refused = false;
                    try
                    {
                        await h.Query.QueryAsync(Parse(AnalyticsViewEnum.Series, "fromUtc", Iso(to.AddDays(-2)), "toUtc", Iso(to), "bucketMinutes", "1"), ct);
                    }
                    catch (ArgumentException)
                    {
                        refused = true;
                    }
                    Check.True(refused, "more than 1,000 points refused");
                }
            }));

            cases.Add(Case("T-ANL-30", "A window older than retention sets Partial", durable, async ct =>
            {
                await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                {
                    DateTime to = AnalyticsTiers.Floor(DateTime.UtcNow, 360);
                    AnalyticsSeriesResponse old = (AnalyticsSeriesResponse)await h.Query.QueryAsync(Parse(AnalyticsViewEnum.Series, "fromUtc", Iso(to.AddDays(-100)), "toUtc", Iso(to.AddDays(-95))), ct);
                    Check.True(old.Partial, "window before the six-hour retention");
                    AnalyticsSeriesResponse recent = (AnalyticsSeriesResponse)await h.Query.QueryAsync(Parse(AnalyticsViewEnum.Series, "range", "day"), ct);
                    Check.False(recent.Partial, "a day is inside retention");
                    AnalyticsSeriesResponse raised = (AnalyticsSeriesResponse)await h.Query.QueryAsync(Parse(AnalyticsViewEnum.Series, "fromUtc", Iso(to.AddHours(-30)), "toUtc", Iso(to.AddHours(-28))), ct);
                    Check.True(raised.BucketMinutes >= 15, "a window past minute retention moves to a coarser tier");
                }
            }));

            cases.Add(Case("T-ANL-31", "Top-N plus (other) sums to the total", durable, async ct =>
            {
                await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                {
                    DateTime start = PastStart();
                    AnalyticsMinuteRollup m = new AnalyticsMinuteRollup(start);
                    m.IsComplete = true;
                    for (int op = 0; op < 12; op++) AddSeries(m, AnalyticsProtocolEnum.Resp, "OP" + op, AnalyticsStatusClassEnum.Success, 10 + op, op);
                    await h.Writer.WriteMinuteAsync(m, ct);
                    AnalyticsSeriesResponse r = (AnalyticsSeriesResponse)await h.Query.QueryAsync(Parse(AnalyticsViewEnum.Series, "fromUtc", Iso(start), "toUtc", Iso(start.AddMinutes(60)), "groupBy", "operation", "top", "5"), ct);
                    Check.Equal(6, r.Series.Count, "five groups and (other)");
                    Check.Equal(AnalyticsRecorder.OtherName, r.Series[r.Series.Count - 1].Name, "(other) last");
                    long sum = 0;
                    foreach (AnalyticsSeries s in r.Series)
                    {
                        foreach (AnalyticsPoint p in s.Points) sum += p.Count;
                    }
                    Check.Equal(r.Totals.Count, sum, "groups sum to the total");
                    Check.Equal(m.RequestCount, r.Totals.Count, "total");
                    Check.Equal("OP11", r.Series[0].Name, "largest group first");
                }
            }));

            cases.Add(Case("T-ANL-32", "Filters by protocol, operation, container, node, and status class", durable, async ct =>
            {
                await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                {
                    DateTime start = PastStart();
                    AnalyticsMinuteRollup m = new AnalyticsMinuteRollup(start);
                    m.IsComplete = true;
                    AddSeries(m, AnalyticsProtocolEnum.Rest, "GET /v1.0/containers/{container}/object", AnalyticsStatusClassEnum.Success, 7, 1);
                    AddSeries(m, AnalyticsProtocolEnum.Rest, "GET /v1.0/containers/{container}/object", AnalyticsStatusClassEnum.ClientError, 3, 2);
                    AddSeries(m, AnalyticsProtocolEnum.S3, "ObjectRead", AnalyticsStatusClassEnum.Success, 11, 3);
                    AddSeries(m, AnalyticsProtocolEnum.Resp, "GET", AnalyticsStatusClassEnum.ServerError, 5, 4);
                    AnalyticsContainerRollup c = m.GetOrAddContainer("ctr_photos", AnalyticsProtocolEnum.S3);
                    c.RequestCount = 11;
                    for (int i = 0; i < 11; i++) c.Total.Record(100 + i);
                    await h.Writer.WriteMinuteAsync(m, ct);
                    if (h.Durable)
                    {
                        AnalyticsMinuteRollup other = new AnalyticsMinuteRollup(start);
                        other.IsComplete = true;
                        AddSeries(other, AnalyticsProtocolEnum.Resp, "GET", AnalyticsStatusClassEnum.Success, 100, 5);
                        await new AnalyticsRollupWriter(h.Store, NodeB, null).WriteMinuteAsync(other, ct);
                    }

                    string from = Iso(start);
                    string to = Iso(start.AddMinutes(60));
                    Check.Equal(10L, await TotalAsync(h, ct, "fromUtc", from, "toUtc", to, "protocol", "rest"), "protocol=rest");
                    Check.Equal(21L, await TotalAsync(h, ct, "fromUtc", from, "toUtc", to, "protocol", "rest,s3"), "protocol=rest,s3");
                    Check.Equal(10L, await TotalAsync(h, ct, "fromUtc", from, "toUtc", to, "operation", "get /v1.0/containers/{container}/object"), "operation, case-insensitive");
                    Check.Equal(11L, await TotalAsync(h, ct, "fromUtc", from, "toUtc", to, "container", "photos"), "container");
                    Check.Equal(3L, await TotalAsync(h, ct, "fromUtc", from, "toUtc", to, "statusClass", "ClientError"), "statusClass");
                    Check.Equal(5L, await TotalAsync(h, ct, "fromUtc", from, "toUtc", to, "statusClass", "ServerError"), "server errors");
                    Check.Equal(26L, await TotalAsync(h, ct, "fromUtc", from, "toUtc", to, "node", NodeA), "node filter isolates this node");
                    Check.Equal(h.Durable ? 100L : 0L, await TotalAsync(h, ct, "fromUtc", from, "toUtc", to, "node", NodeB), "node filter isolates the other node");
                    Check.Equal(h.Durable ? 126L : 26L, await TotalAsync(h, ct, "fromUtc", from, "toUtc", to), "every node");
                }
            }));

            cases.Add(Case("T-ANL-33", "Cube rows equal the sum of the detail rows", durable, async ct =>
            {
                await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                {
                    List<AnalyticsMinuteRollup> minutes = await WriteMinutesAsync(h, NodeA, PastStart(), 20, ct);
                    foreach (AnalyticsMinuteRollup m in minutes)
                    {
                        List<AnalyticsSeriesRollup> cube = m.BuildCubeRows();
                        foreach (AnalyticsSeriesRollup row in cube)
                        {
                            long count = 0;
                            long bytesOut = 0;
                            AnalyticsHistogram total = new AnalyticsHistogram();
                            foreach (AnalyticsSeriesRollup d in m.Series)
                            {
                                if (d.StatusClass != row.StatusClass) continue;
                                if (row.Protocol != AnalyticsProtocolEnum.All && d.Protocol != row.Protocol) continue;
                                count += d.RequestCount;
                                bytesOut += d.BytesOut;
                                total.Merge(d.Total);
                            }
                            Check.Equal(count, row.RequestCount, "cube count " + row.Protocol + " " + row.StatusClass);
                            Check.Equal(bytesOut, row.BytesOut, "cube bytes");
                            Check.True(total.ContentEquals(row.Total), "cube histogram");
                        }
                    }
                    if (h.Durable)
                    {
                        foreach (int tier in AnalyticsTiers.Minutes)
                        {
                            long detail = await h.ScalarAsync("SELECT COALESCE(sum(request_count), 0) FROM analytics_rollups WHERE tier = " + tier + " AND protocol <> 0 AND operation <> ''", ct);
                            long perProtocol = await h.ScalarAsync("SELECT COALESCE(sum(request_count), 0) FROM analytics_rollups WHERE tier = " + tier + " AND protocol <> 0 AND operation = ''", ct);
                            long all = await h.ScalarAsync("SELECT COALESCE(sum(request_count), 0) FROM analytics_rollups WHERE tier = " + tier + " AND protocol = 0", ct);
                            Check.True(detail > 0, "detail rows stored");
                            Check.Equal(detail, perProtocol, "per-protocol cube rows, tier " + tier);
                            Check.Equal(detail, all, "all-protocol cube rows, tier " + tier);
                        }
                    }
                }
            }));

            cases.Add(Case("T-ANL-34", "A restart mid-hour neither drops nor double counts", durable, async ct =>
            {
                await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                {
                    DateTime hour = AnalyticsTiers.Floor(DateTime.UtcNow.AddHours(-3), 60);
                    List<AnalyticsMinuteRollup> first = await WriteMinutesAsync(h, NodeA, hour, 22, ct);
                    AnalyticsRollupWriter restarted = new AnalyticsRollupWriter(h.Store, NodeA, null);
                    int seeded = await restarted.SeedAsync(hour.AddMinutes(22), ct);
                    Check.True(seeded >= 3, "open buckets read back: " + seeded);
                    List<AnalyticsMinuteRollup> second = new List<AnalyticsMinuteRollup>();
                    for (int i = 22; i < 60; i++)
                    {
                        AnalyticsMinuteRollup m = BuildMinute(hour.AddMinutes(i), i);
                        await restarted.WriteMinuteAsync(m, ct);
                        second.Add(m);
                    }
                    List<AnalyticsMinuteRollup> all = new List<AnalyticsMinuteRollup>(first);
                    all.AddRange(second);
                    foreach (int tier in new int[] { 15, 60, 360 })
                    {
                        Dictionary<DateTime, AnalyticsMinuteRollup> expected = Aggregate(all, tier);
                        List<AnalyticsStoredBucket> stored = await h.Store.ReadBucketsAsync(new AnalyticsBucketQuery { Tier = tier, FromUtc = DateTime.MinValue, ToUtc = DateTime.MaxValue, Series = true }, ct);
                        foreach (AnalyticsStoredBucket b in stored) CompareSeries(expected[b.BucketUtc], b.Rows, "tier " + tier + " after restart");
                    }
                }
            }));

            cases.Add(Case("T-ANL-35", "The 1- and 15-minute tiers are pruned at their retention", durable, async ct =>
            {
                await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                {
                    DateTime now = DateTime.UtcNow;
                    await PruneAndCheckAsync(h, now, 1, now.AddHours(-27), now.AddHours(-25), ct);
                    await PruneAndCheckAsync(h, now, 15, now.AddDays(-9), now.AddDays(-7), ct);
                }
            }));

            cases.Add(Case("T-ANL-36", "The 60- and 360-minute tiers and slow requests are pruned at their retention", durable, async ct =>
            {
                await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                {
                    DateTime now = DateTime.UtcNow;
                    await PruneAndCheckAsync(h, now, 60, now.AddDays(-36), now.AddDays(-34), ct);
                    await PruneAndCheckAsync(h, now, 360, now.AddDays(-92), now.AddDays(-88), ct);
                    List<AnalyticsSlowRequest> slow = new List<AnalyticsSlowRequest>
                    {
                        new AnalyticsSlowRequest { Id = "slw_old", NodeId = NodeA, CreatedUtc = now.AddDays(-8), Operation = "GET" },
                        new AnalyticsSlowRequest { Id = "slw_new", NodeId = NodeA, CreatedUtc = now.AddDays(-6), Operation = "GET" }
                    };
                    await h.Store.WriteSlowRequestsAsync(slow, ct);
                    await h.Flush.PruneAsync(now, ct);
                    List<AnalyticsSlowRequest> left = await h.Store.ReadSlowRequestsAsync(DateTime.MinValue, DateTime.MaxValue, 10, ct);
                    Check.Equal(1, left.Count, "one slow request left");
                    Check.Equal("slw_new", left[0].Id, "the newer one");
                }
            }));

            cases.Add(Case("T-ANL-37", "A shorter retention applies at the next prune", durable, async ct =>
            {
                await using (StoreHarness h = await StoreHarness.CreateAsync(ct))
                {
                    DateTime now = DateTime.UtcNow;
                    DateTime at = AnalyticsTiers.Floor(now.AddHours(-3), 1);
                    await h.Store.WriteBucketsAsync(new List<AnalyticsStoredBucket> { new AnalyticsStoredBucket(1, at, NodeA, BuildMinute(at, 1)) }, 32, ct);
                    await h.Flush.PruneAsync(now, ct);
                    Check.Equal(1, (await ReadTierAsync(h, 1, ct)).Count, "kept under 26 hours");
                    h.Settings.MinuteRetentionHours = 2;
                    await h.Flush.PruneAsync(now, ct);
                    Check.Equal(0, (await ReadTierAsync(h, 1, ct)).Count, "pruned under 2 hours");
                }
            }));

            cases.Add(Case("T-ANL-38", "Under a series storm Memory stays under MemoryMaxBytes, dropping the oldest minute buckets first", durable, async ct =>
            {
                MemoryAnalyticsStore store = new MemoryAnalyticsStore(1024 * 1024);
                AnalyticsRollupWriter writer = new AnalyticsRollupWriter(store, NodeA, null);
                DateTime start = AnalyticsTiers.Floor(DateTime.UtcNow.AddHours(-20), 360);
                for (int i = 0; i < 240; i++)
                {
                    AnalyticsMinuteRollup m = new AnalyticsMinuteRollup(start.AddMinutes(i));
                    m.IsComplete = true;
                    for (int s = 0; s < 40; s++) AddSeries(m, AnalyticsProtocolEnum.Resp, "CMD" + ((i * 7 + s) % 200), AnalyticsStatusClassEnum.Success, 3, s);
                    await writer.WriteMinuteAsync(m, ct);
                    Check.True(store.UsedBytes <= store.MaxBytes!.Value, "under the bound after minute " + i);
                }
                Check.True(store.DroppedBuckets[0] > 0, "minute buckets dropped");
                List<AnalyticsStoredBucket> minutes = await store.ReadBucketsAsync(new AnalyticsBucketQuery { Tier = 1, FromUtc = DateTime.MinValue, ToUtc = DateTime.MaxValue }, ct);
                Check.True(minutes.Count > 0 && minutes.Count < 240, "some minute buckets kept: " + minutes.Count);
                Check.Equal(start.AddMinutes(239), minutes[minutes.Count - 1].BucketUtc, "the newest minute kept");
                Check.Equal(start.AddMinutes(240 - minutes.Count), minutes[0].BucketUtc, "the oldest minutes went first");
            }));

            cases.Add(Case("T-ANL-39", "Memory keeps the coarser tiers while minute buckets are dropped", durable, async ct =>
            {
                MemoryAnalyticsStore store = new MemoryAnalyticsStore(1024 * 1024);
                AnalyticsRollupWriter writer = new AnalyticsRollupWriter(store, NodeA, null);
                DateTime start = AnalyticsTiers.Floor(DateTime.UtcNow.AddHours(-20), 360);
                long total = 0;
                for (int i = 0; i < 240; i++)
                {
                    AnalyticsMinuteRollup m = new AnalyticsMinuteRollup(start.AddMinutes(i));
                    m.IsComplete = true;
                    for (int s = 0; s < 40; s++) AddSeries(m, AnalyticsProtocolEnum.Resp, "CMD" + ((i * 7 + s) % 200), AnalyticsStatusClassEnum.Success, 3, s);
                    total += m.RequestCount;
                    await writer.WriteMinuteAsync(m, ct);
                }
                long[] dropped = store.DroppedBuckets;
                Check.True(dropped[0] > 0, "minutes dropped");
                Check.Equal(0L, dropped[3], "no six-hour bucket dropped");
                List<AnalyticsStoredBucket> six = await store.ReadBucketsAsync(new AnalyticsBucketQuery { Tier = 360, FromUtc = DateTime.MinValue, ToUtc = DateTime.MaxValue }, ct);
                long sixTotal = 0;
                foreach (AnalyticsStoredBucket b in six) sixTotal += b.Rows.RequestCount;
                Check.Equal(total, sixTotal, "the six-hour tier still holds every request");
            }));

            cases.Add(Case("T-ANL-40", "Analytics bytes are reported separately and never cause an eviction or OOM refusal at a full MaxMemoryBytes", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(TestTargetEnum.Memory, s =>
                {
                    s.Storage.Memory.MaxMemoryBytes = 8L * 1024 * 1024;
                    s.Storage.Memory.EvictionPolicy = "allkeys-lru";
                }, ct))
                {
                    using (RawResp resp = await AnalyticsTestApi.RespAsync(server, ct))
                    {
                        string value = new string('v', 4096);
                        for (int i = 0; i < 1500; i++) await resp.CommandAsync("SET", "fill:" + i, value);
                        JsonElement before = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/admin/memory", 200, ct);
                        long evictedBefore = before.GetProperty("EvictedKeys").GetInt64();
                        long usedBefore = before.GetProperty("UsedBytes").GetInt64();
                        for (int i = 0; i < 3000; i++) await resp.CommandAsync("GET", "storm:" + i);
                        for (int i = 0; i < 50; i++) await AnalyticsTestApi.SendAsync(server, HttpMethod.Get, "/v1.0/storm-" + i, null, ct);
                        await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour", ct);
                        JsonElement after = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/admin/memory", 200, ct);
                        Check.True(after.GetProperty("AnalyticsBytes").GetInt64() > 0, "analytics bytes reported");
                        Check.Equal(server.Settings!.Analytics.MemoryMaxBytes, after.GetProperty("AnalyticsMaxBytes").GetInt64(), "analytics bound reported");
                        Check.Equal(evictedBefore, after.GetProperty("EvictedKeys").GetInt64(), "no eviction from analytics");
                        Check.Equal(usedBefore, after.GetProperty("UsedBytes").GetInt64(), "used bytes exclude analytics");
                        Check.Equal(before.GetProperty("OomRejections").GetInt64(), after.GetProperty("OomRejections").GetInt64(), "no OOM refusal");
                    }
                }
            }));

            cases.Add(Case("T-ANL-41", "Request history routes and capture are unchanged", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(s => s.RequestHistory.Enabled = true, ct))
                {
                    string c = AnalyticsTestApi.NewName("rh");
                    await AnalyticsTestApi.CreateContainerAsync(server, c, ct);
                    await AnalyticsTestApi.PutObjectAsync(server, c, "k", new byte[] { 1, 2, 3 }, ct);
                    await AnalyticsTestApi.GetObjectAsync(server, c, "k", ct);
                    JsonElement page = default;
                    for (int attempt = 0; attempt < 50; attempt++)
                    {
                        page = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/api/request-history?pathContains=" + c, 200, ct);
                        if (page.GetProperty("Entries").GetArrayLength() >= 2) break;
                        await Task.Delay(100, ct);
                    }
                    Check.True(page.GetProperty("Entries").GetArrayLength() >= 2, "captured");
                    await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/api/request-history/summary?fromUtc=" + Iso(DateTime.UtcNow.AddHours(-1)) + "&toUtc=" + Iso(DateTime.UtcNow.AddMinutes(1)) + "&bucketMinutes=5", 200, ct);
                    JsonElement b = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&groupBy=protocol&container=" + c, ct);
                    Check.Equal((long)page.GetProperty("Entries").GetArrayLength(), b.GetProperty("TotalCount").GetInt64(), "analytics counts the same requests");
                }
            }));

            cases.Add(Case("T-ANL-42", "Reset without confirm is refused; with confirm it deletes every row and the minute in progress", durable, async ct =>
            {
                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                {
                    for (int i = 0; i < 5; i++) await AnalyticsTestApi.SendAsync(server, HttpMethod.Get, "/v1.0/api/health", null, ct);
                    Check.True(AnalyticsTestApi.TotalCount(await AnalyticsTestApi.ViewAsync(server, "series?range=hour", ct)) >= 5, "requests counted");
                    KeyValuePair<int, string> refused = await AnalyticsTestApi.SendAsync(server, HttpMethod.Delete, "/v1.0/admin/analytics", null, ct);
                    Check.Equal(400, refused.Key, "no confirm");
                    Check.True(refused.Value.Contains("BadRequest", StringComparison.Ordinal), "error type");
                    Check.True(refused.Value.Contains("confirm", StringComparison.Ordinal), "names confirm");
                    KeyValuePair<int, string> wrong = await AnalyticsTestApi.SendAsync(server, HttpMethod.Delete, "/v1.0/admin/analytics?confirm=false", null, ct);
                    Check.Equal(400, wrong.Key, "confirm=false");
                    KeyValuePair<int, string> done = await AnalyticsTestApi.SendAsync(server, HttpMethod.Delete, "/v1.0/admin/analytics?confirm=true", null, ct);
                    Check.Equal(200, done.Key, "reset");
                    Check.True(done.Value.Contains("DeletedRows", StringComparison.Ordinal), "deleted rows reported");
                    Check.Equal(0L, AnalyticsTestApi.TotalCount(await AnalyticsTestApi.ViewAsync(server, "series?range=hour", ct)), "nothing left");
                }
            }));

            ApplySkips(cases, skips);
            return new TestSuiteDescriptor(SuiteId, "Analytics rollups, queries, retention, and bounds (T-ANL-23 to 42)", cases);
        }

        /// <summary>
        /// Cases that do not apply on the Memory target.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-ANL-34", "Durable only: Memory mode keeps nothing across a restart" }
        };

        /// <summary>
        /// Cases that apply only on the Memory target, skipped on Durable.
        /// </summary>
        public static IReadOnlyDictionary<string, string> DurableSkips { get; } = new Dictionary<string, string>
        {
            { "T-ANL-38", "Memory only: the Durable store has no byte bound" },
            { "T-ANL-39", "Memory only: the Durable store has no byte bound" },
            { "T-ANL-40", "Memory only: MaxMemoryBytes applies in Memory mode" }
        };

        #endregion

        #region Internal-Methods

        internal static AnalyticsQuery Parse(AnalyticsViewEnum view, params string[] pairs)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) map[pairs[i]] = pairs[i + 1];
            return AnalyticsQuery.Parse(view, name =>
            {
                string? value;
                return map.TryGetValue(name, out value) ? value : null;
            });
        }

        internal static string Iso(DateTime value)
        {
            return value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ");
        }

        /// <summary>
        /// A minute of deterministic traffic: three protocols, two status classes, one container, dimensions.
        /// </summary>
        internal static AnalyticsMinuteRollup BuildMinute(DateTime at, int seed)
        {
            AnalyticsMinuteRollup m = new AnalyticsMinuteRollup(at);
            m.IsComplete = true;
            AddSeries(m, AnalyticsProtocolEnum.Rest, "GET /v1.0/containers/{container}/object", AnalyticsStatusClassEnum.Success, 5 + seed % 7, seed);
            AddSeries(m, AnalyticsProtocolEnum.Rest, "GET /v1.0/containers/{container}/object", AnalyticsStatusClassEnum.ClientError, 1 + seed % 3, seed + 1);
            AddSeries(m, AnalyticsProtocolEnum.S3, "ObjectWrite", AnalyticsStatusClassEnum.Success, 2 + seed % 5, seed + 2);
            AddSeries(m, AnalyticsProtocolEnum.Resp, "GET", AnalyticsStatusClassEnum.Success, 20 + seed % 11, seed + 3);
            AddSeries(m, AnalyticsProtocolEnum.Resp, "SET", AnalyticsStatusClassEnum.ServerError, seed % 2, seed + 4);
            AnalyticsContainerRollup c = m.GetOrAddContainer("ctr_photos", AnalyticsProtocolEnum.S3);
            c.RequestCount += 2 + seed % 5;
            c.ErrorCount += seed % 2;
            c.ServerErrorCount += seed % 2;
            c.BytesIn += 1000 + seed;
            c.BytesOut += 10 + seed;
            for (int i = 0; i < 2 + seed % 5; i++) c.Total.Record(500 + 37L * i + seed);
            m.GetOrAddDimension(AnalyticsDimensionKindEnum.StatusCode, AnalyticsProtocolEnum.Rest, "200").Count += 5 + seed % 7;
            m.GetOrAddDimension(AnalyticsDimensionKindEnum.StatusCode, AnalyticsProtocolEnum.Rest, "404").Count += 1 + seed % 3;
            m.GetOrAddDimension(AnalyticsDimensionKindEnum.Client, AnalyticsProtocolEnum.Resp, "redis-py").Count += 20 + seed % 11;
            return m;
        }

        internal static void AddSeries(AnalyticsMinuteRollup m, AnalyticsProtocolEnum protocol, string operation, AnalyticsStatusClassEnum cls, int count, int seed)
        {
            if (count <= 0) return;
            AnalyticsSeriesRollup s = m.GetOrAddSeries(protocol, operation, cls);
            s.RequestCount += count;
            for (int i = 0; i < count; i++)
            {
                long ttfb = 50 + ((seed * 31 + i * 17) % 5000);
                s.Ttfb.Record(ttfb);
                s.Total.Record(ttfb + 10 + (i % 13) * 100);
                s.RequestSize.Record(20 + i);
                s.ResponseSize.Record(100 + seed + i);
                s.BytesIn += 20 + i;
                s.BytesOut += 100 + seed + i;
            }
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, body, skipReason: skip);
        }

        private static void ApplySkips(List<TestCaseDescriptor> cases, IReadOnlyDictionary<string, string>? skips)
        {
            if (skips == null) return;
            for (int i = 0; i < cases.Count; i++)
            {
                string? reason;
                if (skips.TryGetValue(cases[i].CaseId, out reason)) cases[i] = new TestCaseDescriptor(SuiteId, cases[i].CaseId, cases[i].DisplayName, _ => Task.CompletedTask, skipReason: reason);
            }
        }

        private static DateTime PastStart()
        {
            // Six hours back, aligned to a six-hour bucket: every tier's buckets are closed and inside retention.
            return AnalyticsTiers.Floor(DateTime.UtcNow.AddHours(-12), 360);
        }

        private static async Task<List<AnalyticsMinuteRollup>> WriteMinutesAsync(StoreHarness h, string node, DateTime start, int count, CancellationToken ct)
        {
            AnalyticsRollupWriter writer = String.Equals(node, NodeA, StringComparison.Ordinal) ? h.Writer : new AnalyticsRollupWriter(h.Store, node, null);
            List<AnalyticsMinuteRollup> minutes = new List<AnalyticsMinuteRollup>();
            for (int i = 0; i < count; i++)
            {
                AnalyticsMinuteRollup m = BuildMinute(start.AddMinutes(i), i);
                minutes.Add(m);
                await writer.WriteMinuteAsync(m, ct);
            }
            return minutes;
        }

        private static Dictionary<DateTime, AnalyticsMinuteRollup> Aggregate(List<AnalyticsMinuteRollup> minutes, int tier)
        {
            Dictionary<DateTime, AnalyticsMinuteRollup> result = new Dictionary<DateTime, AnalyticsMinuteRollup>();
            foreach (AnalyticsMinuteRollup m in minutes)
            {
                DateTime bucket = AnalyticsTiers.Floor(m.BucketUtc, tier);
                AnalyticsMinuteRollup? existing;
                if (!result.TryGetValue(bucket, out existing))
                {
                    existing = new AnalyticsMinuteRollup(bucket);
                    result[bucket] = existing;
                }
                existing.Merge(m);
            }
            return result;
        }

        private static void CompareSeries(AnalyticsMinuteRollup expected, AnalyticsMinuteRollup actual, string label)
        {
            Check.Equal(expected.Series.Count, actual.Series.Count, label + ": series rows");
            foreach (AnalyticsSeriesRollup a in actual.Series)
            {
                AnalyticsSeriesRollup e = expected.GetOrAddSeries(a.Protocol, a.Operation, a.StatusClass);
                string what = label + " " + a.Protocol + " " + a.Operation + " " + a.StatusClass;
                Check.Equal(e.RequestCount, a.RequestCount, what + " count");
                Check.Equal(e.BytesIn, a.BytesIn, what + " bytes in");
                Check.Equal(e.BytesOut, a.BytesOut, what + " bytes out");
                Check.True(e.Ttfb.ContentEquals(a.Ttfb), what + " TTFB histogram");
                Check.True(e.Total.ContentEquals(a.Total), what + " total histogram");
                Check.True(e.RequestSize.ContentEquals(a.RequestSize), what + " request size histogram");
                Check.True(e.ResponseSize.ContentEquals(a.ResponseSize), what + " response size histogram");
            }
        }

        private static async Task<long> TotalAsync(StoreHarness h, CancellationToken ct, params string[] pairs)
        {
            AnalyticsSeriesResponse r = (AnalyticsSeriesResponse)await h.Query.QueryAsync(Parse(AnalyticsViewEnum.Series, pairs), ct);
            return r.Totals.Count;
        }

        private static async Task<List<AnalyticsStoredBucket>> ReadTierAsync(StoreHarness h, int tier, CancellationToken ct)
        {
            return await h.Store.ReadBucketsAsync(new AnalyticsBucketQuery { Tier = tier, FromUtc = DateTime.MinValue, ToUtc = DateTime.MaxValue, Series = true }, ct);
        }

        private static async Task PruneAndCheckAsync(StoreHarness h, DateTime now, int tier, DateTime old, DateTime kept, CancellationToken ct)
        {
            DateTime oldBucket = AnalyticsTiers.Floor(old, tier);
            DateTime keptBucket = AnalyticsTiers.Floor(kept, tier);
            await h.Store.WriteBucketsAsync(new List<AnalyticsStoredBucket>
            {
                new AnalyticsStoredBucket(tier, oldBucket, NodeA, BuildMinute(oldBucket, 1)),
                new AnalyticsStoredBucket(tier, keptBucket, NodeA, BuildMinute(keptBucket, 2))
            }, 32, ct);
            await h.Store.WriteSamplesAsync(new List<AnalyticsSampleRow>
            {
                new AnalyticsSampleRow { Tier = tier, BucketUtc = oldBucket, ScopeNodeId = NodeA, Metric = AnalyticsGaugeEnum.Connections, Last = 1, Min = 1, Max = 1, Sum = 1, SampleCount = 1 },
                new AnalyticsSampleRow { Tier = tier, BucketUtc = keptBucket, ScopeNodeId = NodeA, Metric = AnalyticsGaugeEnum.Connections, Last = 2, Min = 2, Max = 2, Sum = 2, SampleCount = 1 }
            }, ct);
            long deleted = await h.Flush.PruneAsync(now, ct);
            Check.True(deleted > 0, "tier " + tier + ": rows deleted");
            List<AnalyticsStoredBucket> left = await ReadTierAsync(h, tier, ct);
            Check.Equal(1, left.Count, "tier " + tier + ": one bucket left");
            Check.Equal(keptBucket, left[0].BucketUtc, "tier " + tier + ": the bucket inside retention");
            List<AnalyticsSampleRow> samples = await h.Store.ReadSamplesAsync(tier, DateTime.MinValue, DateTime.MaxValue, null, ct);
            Check.Equal(1, samples.Count, "tier " + tier + ": one sample row left");
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// A store of the current target with a writer, a flush service (for pruning), and a query service.
        /// </summary>
        private sealed class StoreHarness : IAsyncDisposable
        {
            public IAnalyticsStore Store = null!;
            public AnalyticsRollupWriter Writer = null!;
            public AnalyticsFlushService Flush = null!;
            public AnalyticsQueryService Query = null!;
            public AnalyticsSettings Settings = new AnalyticsSettings();
            public bool Durable;
            private IMetadataDatabaseDriver? _Driver;
            private string? _Database;

            public static async Task<StoreHarness> CreateAsync(CancellationToken ct)
            {
                StoreHarness h = new StoreHarness();
                h.Durable = TestTarget.Current == TestTargetEnum.Durable;
                if (h.Durable)
                {
                    h._Database = await PostgresTestFixture.CreateDatabaseAsync(ct);
                    h._Driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(h._Database), null, ct);
                    h.Store = new PostgresqlAnalyticsStore(((PostgresqlMetadataDatabaseDriver)h._Driver).DataSource);
                }
                else
                {
                    h.Store = new MemoryAnalyticsStore(64L * 1024 * 1024);
                }
                AnalyticsRecorder recorder = new AnalyticsRecorder(h.Settings);
                AnalyticsOperationRegistry registry = new AnalyticsOperationRegistry(recorder);
                h.Writer = new AnalyticsRollupWriter(h.Store, NodeA, null);
                h.Flush = new AnalyticsFlushService(recorder, h.Store, h.Settings, NodeA, null, null);
                h.Query = new AnalyticsQueryService(recorder, registry, h.Store, h.Settings, new ClusterSettings(), h.Durable ? ServerModeEnum.Durable : ServerModeEnum.Memory, NodeA);
                h.Query.ResolveContainerId = (name, token) => Task.FromResult<string?>(String.Equals(name, "photos", StringComparison.Ordinal) ? "ctr_photos" : null);
                h.Query.ResolveContainerName = (id, token) => Task.FromResult<string?>(String.Equals(id, "ctr_photos", StringComparison.Ordinal) ? "photos" : null);
                return h;
            }

            public async Task<long> ScalarAsync(string sql, CancellationToken ct)
            {
                NpgsqlDataSource source = ((PostgresqlMetadataDatabaseDriver)_Driver!).DataSource;
                await using (NpgsqlCommand cmd = source.CreateCommand(sql))
                {
                    object? value = await cmd.ExecuteScalarAsync(ct);
                    return value == null || value == DBNull.Value ? 0 : Convert.ToInt64(value);
                }
            }

            public async ValueTask DisposeAsync()
            {
                Flush.Dispose();
                if (_Driver != null) await _Driver.DisposeAsync();
                if (_Database != null) await PostgresTestFixture.DropDatabaseAsync(_Database);
            }
        }

        #endregion
    }
}
