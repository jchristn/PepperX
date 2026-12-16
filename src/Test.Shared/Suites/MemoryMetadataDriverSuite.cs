namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Memory;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using Touchstone.Core;

    /// <summary>
    /// T-MMD: the Memory metadata driver's own cases, over a store with a manual clock. The shared
    /// <c>Database*Suite</c> cases run on the Memory target separately (D26).
    /// </summary>
    public static class MemoryMetadataDriverSuite
    {
        private const string Suite = "MemoryMetadataDriver";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            #region Containers

            cases.Add(Case("T-MMD-01", "Container create, read by id and by name", async (env, ct) =>
            {
                Container created = await env.Driver.Containers.CreateAsync(new Container { Name = "alpha", Tags = new Dictionary<string, string> { { "t", "1" } } }, ct).ConfigureAwait(false);
                Container? byId = await env.Driver.Containers.ReadByIdAsync(created.Id, ct).ConfigureAwait(false);
                Container? byName = await env.Driver.Containers.ReadByNameAsync("alpha", ct).ConfigureAwait(false);
                Check.NotNull(byId, "by id");
                Check.NotNull(byName, "by name");
                Check.Equal(created.Id, byName!.Id, "same container");
                Check.Equal("1", byId!.Tags["t"], "tags kept");
                Check.True(await env.Driver.Containers.ReadByIdAsync("ctr_missing", ct).ConfigureAwait(false) == null, "missing id");
                created.Tags["t"] = "changed";
                Container? again = await env.Driver.Containers.ReadByIdAsync(created.Id, ct).ConfigureAwait(false);
                Check.Equal("1", again!.Tags["t"], "the store keeps its own copy");
            }));

            cases.Add(Case("T-MMD-02", "Container exists", async (env, ct) =>
            {
                await env.Driver.Containers.CreateAsync(new Container { Name = "beta" }, ct).ConfigureAwait(false);
                Check.True(await env.Driver.Containers.ExistsAsync("beta", ct).ConfigureAwait(false), "exists");
                Check.False(await env.Driver.Containers.ExistsAsync("gamma", ct).ConfigureAwait(false), "absent");
            }));

            cases.Add(Case("T-MMD-03", "Duplicate container name is a 409", async (env, ct) =>
            {
                await env.Driver.Containers.CreateAsync(new Container { Name = "dup" }, ct).ConfigureAwait(false);
                await Check.ThrowsAsync<PepperXException>(() => env.Driver.Containers.CreateAsync(new Container { Name = "dup" }, ct), "duplicate name").ConfigureAwait(false);
                await ExpectStatusAsync(409, () => env.Driver.Containers.CreateAsync(new Container { Name = "dup" }, ct)).ConfigureAwait(false);
            }));

            cases.Add(Case("T-MMD-04", "Duplicate RESP index is a 409 on create and on update", async (env, ct) =>
            {
                await env.Driver.Containers.CreateAsync(new Container { Name = "rr0", RespDatabaseIndex = 3 }, ct).ConfigureAwait(false);
                await ExpectStatusAsync(409, () => env.Driver.Containers.CreateAsync(new Container { Name = "rr1", RespDatabaseIndex = 3 }, ct)).ConfigureAwait(false);
                Container other = await env.Driver.Containers.CreateAsync(new Container { Name = "rr2" }, ct).ConfigureAwait(false);
                await ExpectStatusAsync(409, () => env.Driver.Containers.UpdateRespDatabaseIndexAsync(other.Id, 3, ct)).ConfigureAwait(false);
                Check.False(await env.Driver.Containers.ExistsAsync("rr1", ct).ConfigureAwait(false), "refused create left nothing");
            }));

            cases.Add(Case("T-MMD-05", "Read by RESP index", async (env, ct) =>
            {
                Container created = await env.Driver.Containers.CreateAsync(new Container { Name = "idx", RespDatabaseIndex = 7 }, ct).ConfigureAwait(false);
                Container? read = await env.Driver.Containers.ReadByRespDatabaseIndexAsync(7, ct).ConfigureAwait(false);
                Check.Equal(created.Id, read!.Id, "resolved");
                Check.True(await env.Driver.Containers.ReadByRespDatabaseIndexAsync(8, ct).ConfigureAwait(false) == null, "unassigned index");
            }));

            cases.Add(Case("T-MMD-06", "Clearing a RESP index frees it", async (env, ct) =>
            {
                Container a = await env.Driver.Containers.CreateAsync(new Container { Name = "aaa", RespDatabaseIndex = 2 }, ct).ConfigureAwait(false);
                Container b = await env.Driver.Containers.CreateAsync(new Container { Name = "bbb" }, ct).ConfigureAwait(false);
                Container? cleared = await env.Driver.Containers.UpdateRespDatabaseIndexAsync(a.Id, null, ct).ConfigureAwait(false);
                Check.True(cleared!.RespDatabaseIndex == null, "cleared");
                Check.True(await env.Driver.Containers.ReadByRespDatabaseIndexAsync(2, ct).ConfigureAwait(false) == null, "index unmapped");
                Container? moved = await env.Driver.Containers.UpdateRespDatabaseIndexAsync(b.Id, 2, ct).ConfigureAwait(false);
                Check.Equal(2, moved!.RespDatabaseIndex!.Value, "reassigned");
                Check.Equal(b.Id, (await env.Driver.Containers.ReadByRespDatabaseIndexAsync(2, ct).ConfigureAwait(false))!.Id, "maps to b");
            }));

            cases.Add(Case("T-MMD-07", "Container enumeration ordering", async (env, ct) =>
            {
                List<string> ids = new List<string>();
                foreach (string name in new string[] { "mmm", "ccc", "xxx", "aaa" })
                    ids.Add((await env.Driver.Containers.CreateAsync(new Container { Name = name }, ct).ConfigureAwait(false)).Id);
                List<string> idsAsc = new List<string>(ids);
                idsAsc.Sort(StringComparer.Ordinal);

                EnumerationResult<Container> byName = await env.Driver.Containers.EnumerateAsync(new EnumerationQuery { Ordering = EnumerationOrderEnum.KeyAscending }, ct).ConfigureAwait(false);
                Check.Equal("aaa,ccc,mmm,xxx", JoinNames(byName.Objects), "name ascending");
                EnumerationResult<Container> byNameDesc = await env.Driver.Containers.EnumerateAsync(new EnumerationQuery { Ordering = EnumerationOrderEnum.KeyDescending }, ct).ConfigureAwait(false);
                Check.Equal("xxx,mmm,ccc,aaa", JoinNames(byNameDesc.Objects), "name descending");
                EnumerationResult<Container> created = await env.Driver.Containers.EnumerateAsync(new EnumerationQuery { Ordering = EnumerationOrderEnum.CreatedAscending }, ct).ConfigureAwait(false);
                Check.Equal(String.Join(",", idsAsc), JoinIds(created.Objects), "id ascending");
                EnumerationResult<Container> newest = await env.Driver.Containers.EnumerateAsync(new EnumerationQuery(), ct).ConfigureAwait(false);
                idsAsc.Reverse();
                Check.Equal(String.Join(",", idsAsc), JoinIds(newest.Objects), "id descending by default");
            }));

            cases.Add(Case("T-MMD-08", "Container enumeration paging with Skip", async (env, ct) =>
            {
                for (int i = 0; i < 5; i++) await env.Driver.Containers.CreateAsync(new Container { Name = "ppp" + i }, ct).ConfigureAwait(false);
                EnumerationResult<Container> page = await env.Driver.Containers.EnumerateAsync(new EnumerationQuery { Ordering = EnumerationOrderEnum.KeyAscending, MaxResults = 2, Skip = 1 }, ct).ConfigureAwait(false);
                Check.Equal("ppp1,ppp2", JoinNames(page.Objects), "page");
                Check.Equal(5L, page.TotalRecords, "total");
                Check.Equal(2L, page.RecordsRemaining, "remaining");
                Check.False(page.EndOfResults, "more to come");
                Check.True(page.ContinuationToken == null, "no token for name ordering");
            }));

            cases.Add(Case("T-MMD-09", "Container enumeration continuation", async (env, ct) =>
            {
                for (int i = 0; i < 5; i++) await env.Driver.Containers.CreateAsync(new Container { Name = "qqq" + i }, ct).ConfigureAwait(false);
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                EnumerationQuery query = new EnumerationQuery { MaxResults = 2 };
                int pages = 0;
                while (true)
                {
                    EnumerationResult<Container> page = await env.Driver.Containers.EnumerateAsync(query, ct).ConfigureAwait(false);
                    pages++;
                    foreach (Container c in page.Objects) Check.True(seen.Add(c.Id), "no repeats");
                    if (page.EndOfResults) break;
                    Check.NotNull(page.ContinuationToken, "token while not at end");
                    query.ContinuationToken = page.ContinuationToken;
                }
                Check.Equal(5, seen.Count, "every container once");
                Check.Equal(3, pages, "three pages");
            }));

            cases.Add(Case("T-MMD-10", "Container enumeration filters by name and creation time; tags are not a container filter (as on PostgreSQL)", async (env, ct) =>
            {
                await env.Driver.Containers.CreateAsync(new Container { Name = "logs-a", Tags = new Dictionary<string, string> { { "env", "prod" } } }, ct).ConfigureAwait(false);
                await env.Driver.Containers.CreateAsync(new Container { Name = "logs-b" }, ct).ConfigureAwait(false);
                await env.Driver.Containers.CreateAsync(new Container { Name = "data-b" }, ct).ConfigureAwait(false);
                Check.Equal("logs-a,logs-b", JoinNames((await env.Driver.Containers.EnumerateAsync(new EnumerationQuery { Prefix = "logs", Ordering = EnumerationOrderEnum.KeyAscending }, ct).ConfigureAwait(false)).Objects), "prefix");
                Check.Equal("data-b,logs-b", JoinNames((await env.Driver.Containers.EnumerateAsync(new EnumerationQuery { Suffix = "-b", Ordering = EnumerationOrderEnum.KeyAscending }, ct).ConfigureAwait(false)).Objects), "suffix");
                Check.Equal(0, (await env.Driver.Containers.EnumerateAsync(new EnumerationQuery { CreatedAfterUtc = DateTime.UtcNow.AddMinutes(1) }, ct).ConfigureAwait(false)).Objects.Count, "created after");
                Check.Equal(3, (await env.Driver.Containers.EnumerateAsync(new EnumerationQuery { Tags = new Dictionary<string, string> { { "env", "prod" } } }, ct).ConfigureAwait(false)).Objects.Count, "tags ignored");
            }));

            cases.Add(Case("T-MMD-11", "UpdateTagsAsync replaces tags; missing container is null", async (env, ct) =>
            {
                Container c = await env.Driver.Containers.CreateAsync(new Container { Name = "tags", Tags = new Dictionary<string, string> { { "a", "1" } } }, ct).ConfigureAwait(false);
                Container? updated = await env.Driver.Containers.UpdateTagsAsync(c.Id, new Dictionary<string, string> { { "b", "2" } }, ct).ConfigureAwait(false);
                Check.False(updated!.Tags.ContainsKey("a"), "old tag gone");
                Check.Equal("2", (await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false))!.Tags["b"], "new tag kept");
                Check.True(await env.Driver.Containers.UpdateTagsAsync("ctr_missing", new Dictionary<string, string>(), ct).ConfigureAwait(false) == null, "missing");
            }));

            cases.Add(Case("T-MMD-12", "UpdateMultipartExpiryAsync sets and clears", async (env, ct) =>
            {
                Container c = await env.Driver.Containers.CreateAsync(new Container { Name = "mpu" }, ct).ConfigureAwait(false);
                Check.Equal(5, (await env.Driver.Containers.UpdateMultipartExpiryAsync(c.Id, 5, ct).ConfigureAwait(false))!.MultipartUploadExpiryDays!.Value, "set");
                Check.True((await env.Driver.Containers.UpdateMultipartExpiryAsync(c.Id, null, ct).ConfigureAwait(false))!.MultipartUploadExpiryDays == null, "cleared");
                Check.True(await env.Driver.Containers.UpdateMultipartExpiryAsync("ctr_missing", 1, ct).ConfigureAwait(false) == null, "missing");
            }));

            cases.Add(Case("T-MMD-13", "UpdateDefaultTtlAsync sets and clears", async (env, ct) =>
            {
                Container c = await env.Driver.Containers.CreateAsync(new Container { Name = "ttl" }, ct).ConfigureAwait(false);
                Check.Equal(60L, (await env.Driver.Containers.UpdateDefaultTtlAsync(c.Id, 60, ct).ConfigureAwait(false))!.DefaultTtlSeconds!.Value, "set");
                Check.Equal(60L, (await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false))!.DefaultTtlSeconds!.Value, "read back");
                Check.True((await env.Driver.Containers.UpdateDefaultTtlAsync(c.Id, null, ct).ConfigureAwait(false))!.DefaultTtlSeconds == null, "cleared");
                Check.True(await env.Driver.Containers.UpdateDefaultTtlAsync("ctr_missing", 1, ct).ConfigureAwait(false) == null, "missing");
            }));

            cases.Add(Case("T-MMD-14", "UpdateCacheSettingsAsync persists a copy", async (env, ct) =>
            {
                Container c = await env.Driver.Containers.CreateAsync(new Container { Name = "cache" }, ct).ConfigureAwait(false);
                ContainerCacheSettings settings = new ContainerCacheSettings { Enabled = true, Policy = CacheEvictionPolicyEnum.FIFO, MaxObjects = 9 };
                await env.Driver.Containers.UpdateCacheSettingsAsync(c.Id, settings, ct).ConfigureAwait(false);
                settings.MaxObjects = 99;
                Container? read = await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false);
                Check.True(read!.Cache.Enabled, "enabled");
                Check.Equal(9, read.Cache.MaxObjects, "copy kept");
                Check.True(await env.Driver.Containers.UpdateCacheSettingsAsync("ctr_missing", settings, ct).ConfigureAwait(false) == null, "missing");
            }));

            cases.Add(Case("T-MMD-15", "Container counters exact under 64 parallel adjusters", async (env, ct) =>
            {
                Container c = await env.Driver.Containers.CreateAsync(new Container { Name = "counters" }, ct).ConfigureAwait(false);
                List<Task> tasks = new List<Task>();
                for (int t = 0; t < 64; t++)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        for (int i = 0; i < 100; i++) await env.Driver.Containers.AdjustCountersAsync(c.Id, 1, 10, ct).ConfigureAwait(false);
                        for (int i = 0; i < 40; i++) await env.Driver.Containers.AdjustCountersAsync(c.Id, -1, -10, ct).ConfigureAwait(false);
                    }, ct));
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
                Container? read = await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false);
                Check.Equal(64L * 60, read!.ObjectCount, "objects");
                Check.Equal(64L * 600, read.TotalBytes, "bytes");
            }));

            cases.Add(Case("T-MMD-16", "Statistics by name, reflecting extents and deletes", async (env, ct) =>
            {
                Container z = await env.Driver.Containers.CreateAsync(new Container { Name = "zzz" }, ct).ConfigureAwait(false);
                Container a = await env.Driver.Containers.CreateAsync(new Container { Name = "aaa" }, ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(z.Id, "k1", 100), ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(z.Id, "k2", 50), ct).ConfigureAwait(false);
                IReadOnlyList<ContainerStatistics> stats = await env.Driver.Containers.ReadAllStatisticsAsync(ct).ConfigureAwait(false);
                Check.Equal(2, stats.Count, "two containers");
                Check.Equal("aaa", stats[0].Name, "ordered by name");
                Check.Equal(0L, stats[0].ObjectCount, "empty container");
                Check.Equal(2L, stats[1].ObjectCount, "objects");
                Check.Equal(150L, stats[1].TotalBytes, "bytes");
                Check.True(await env.Driver.Containers.DeleteAsync(a.Id, ct).ConfigureAwait(false), "deleted");
                Check.Equal(1, (await env.Driver.Containers.ReadAllStatisticsAsync(ct).ConfigureAwait(false)).Count, "one left");
                Check.False(await env.Driver.Containers.DeleteAsync(a.Id, ct).ConfigureAwait(false), "second delete");
            }));

            #endregion

            #region Extents

            cases.Add(Case("T-MMD-17", "Extent create and read with labels, tags, and version", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                Extent extent = DbTest.MakeExtent(c.Id, "k", 100, new List<string> { "x", "y" }, new Dictionary<string, string> { { "t", "v" } });
                await env.Driver.Extents.CreateAsync(extent, ct).ConfigureAwait(false);
                Check.True(extent.Version > 0, "version assigned");
                Extent? read = await env.Driver.Extents.ReadActiveAsync(c.Id, "k", ct).ConfigureAwait(false);
                Check.Equal(extent.Id, read!.Id, "id");
                Check.Equal(2, read.Labels.Count, "labels");
                Check.Equal("v", read.Tags["t"], "tags");
                Check.Equal(ExtentStateEnum.Active, read.State, "active");
                Check.Equal(extent.Id, (await env.Driver.Extents.ReadByIdAsync(extent.Id, ct).ConfigureAwait(false))!.Id, "by id");
                Container? counters = await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false);
                Check.Equal(1L, counters!.ObjectCount, "count");
                Check.Equal(100L, counters.TotalBytes, "bytes");
            }));

            cases.Add(Case("T-MMD-18", "Create over a live key conflicts; over an expired key it succeeds and reports the expiry once", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                ConcurrentQueue<MemoryEntryRemovedEventArgs> removed = Watch(env);
                Extent first = DbTest.MakeExtent(c.Id, "k", 10);
                first.ExpiresUtc = env.Clock.UtcNow.AddSeconds(10);
                await env.Driver.Extents.CreateAsync(first, ct).ConfigureAwait(false);
                await Check.ThrowsAsync<ObjectAlreadyExistsException>(() => env.Driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k", 10), ct), "live conflict").ConfigureAwait(false);

                env.Clock.Advance(TimeSpan.FromSeconds(11));
                Extent second = DbTest.MakeExtent(c.Id, "k", 20);
                await env.Driver.Extents.CreateAsync(second, ct).ConfigureAwait(false);
                Check.Equal(second.Id, (await env.Driver.Extents.ReadActiveAsync(c.Id, "k", ct).ConfigureAwait(false))!.Id, "new extent live");
                Check.Equal(1, removed.Count, "one removal event");
                MemoryEntryRemovedEventArgs args;
                removed.TryDequeue(out args!);
                Check.Equal(MemoryRemovalReasonEnum.Expired, args.Reason, "reported as expired");
                Container? counters = await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false);
                Check.Equal(1L, counters!.ObjectCount, "count");
                Check.Equal(20L, counters.TotalBytes, "bytes");
            }));

            cases.Add(Case("T-MMD-19", "Replace returns the prior id and nets the counters", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                Extent first = DbTest.MakeExtent(c.Id, "k", 100);
                Check.True(await env.Driver.Extents.ReplaceAsync(first, ct).ConfigureAwait(false) == null, "no prior");
                Extent second = DbTest.MakeExtent(c.Id, "k", 30);
                Check.Equal(first.Id, await env.Driver.Extents.ReplaceAsync(second, ct).ConfigureAwait(false), "prior id");
                Check.True(second.Version > first.Version, "version advanced");
                Check.Equal(ExtentStateEnum.Deleting, (await env.Driver.Extents.ReadByIdAsync(first.Id, ct).ConfigureAwait(false))!.State, "prior tombstoned");
                Container? counters = await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false);
                Check.Equal(1L, counters!.ObjectCount, "count");
                Check.Equal(30L, counters.TotalBytes, "bytes");
            }));

            cases.Add(Case("T-MMD-20", "Replace over an expired extent tombstones it and reports the expiry", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                ConcurrentQueue<MemoryEntryRemovedEventArgs> removed = Watch(env);
                Extent first = DbTest.MakeExtent(c.Id, "k", 100);
                first.ExpiresUtc = env.Clock.UtcNow.AddSeconds(1);
                await env.Driver.Extents.CreateAsync(first, ct).ConfigureAwait(false);
                env.Clock.Advance(TimeSpan.FromSeconds(2));
                Extent second = DbTest.MakeExtent(c.Id, "k", 40);
                Check.Equal(first.Id, await env.Driver.Extents.ReplaceAsync(second, ct).ConfigureAwait(false), "prior id returned");
                Check.Equal(1, removed.Count, "expiry reported");
                Check.Equal(1L, (await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false))!.ObjectCount, "count");
            }));

            cases.Add(Case("T-MMD-21", "MarkDeleting with liveOnly on a live extent tombstones it", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                Extent extent = DbTest.MakeExtent(c.Id, "k", 10);
                await env.Driver.Extents.CreateAsync(extent, ct).ConfigureAwait(false);
                Extent? tomb = await env.Driver.Extents.MarkDeletingAsync(c.Id, "k", true, ct).ConfigureAwait(false);
                Check.Equal(extent.Id, tomb!.Id, "tombstoned");
                Check.Equal(ExtentStateEnum.Deleting, tomb.State, "deleting");
                Check.True(await env.Driver.Extents.ReadActiveAsync(c.Id, "k", ct).ConfigureAwait(false) == null, "gone");
                Check.Equal(0L, (await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false))!.ObjectCount, "count");
                Check.True(await env.Driver.Extents.MarkDeletingAsync(c.Id, "k", true, ct).ConfigureAwait(false) == null, "second delete");
            }));

            cases.Add(Case("T-MMD-22", "MarkDeleting on an expired extent: liveOnly expires it, otherwise it is tombstoned", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                ConcurrentQueue<MemoryEntryRemovedEventArgs> removed = Watch(env);
                Extent a = DbTest.MakeExtent(c.Id, "a", 10);
                a.ExpiresUtc = env.Clock.UtcNow.AddSeconds(1);
                Extent b = DbTest.MakeExtent(c.Id, "b", 10);
                b.ExpiresUtc = env.Clock.UtcNow.AddSeconds(1);
                await env.Driver.Extents.CreateAsync(a, ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(b, ct).ConfigureAwait(false);
                env.Clock.Advance(TimeSpan.FromSeconds(2));

                Check.True(await env.Driver.Extents.MarkDeletingAsync(c.Id, "a", true, ct).ConfigureAwait(false) == null, "liveOnly returns null");
                Check.Equal(1, removed.Count, "expiry reported");
                Check.True(await env.Driver.Extents.ReadByIdAsync(a.Id, ct).ConfigureAwait(false) == null, "expired entry removed outright");

                Extent? tomb = await env.Driver.Extents.MarkDeletingAsync(c.Id, "b", false, ct).ConfigureAwait(false);
                Check.Equal(b.Id, tomb!.Id, "tombstoned without liveOnly");
                Check.Equal(1, removed.Count, "a client delete reports no event");
                Check.Equal(0L, (await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false))!.ObjectCount, "count");
            }));

            cases.Add(Case("T-MMD-23", "Purge removes a tombstone or an active extent without touching counters", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                Extent a = DbTest.MakeExtent(c.Id, "a", 10);
                Extent b = DbTest.MakeExtent(c.Id, "b", 10);
                await env.Driver.Extents.CreateAsync(a, ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(b, ct).ConfigureAwait(false);
                await env.Driver.Extents.MarkDeletingAsync(c.Id, "a", ct).ConfigureAwait(false);
                await env.Driver.Extents.PurgeAsync(a.Id, ct).ConfigureAwait(false);
                Check.True(await env.Driver.Extents.ReadByIdAsync(a.Id, ct).ConfigureAwait(false) == null, "tombstone purged");
                Check.Equal(0, (await env.Driver.Extents.ListDeletingAsync(10, ct).ConfigureAwait(false)).Count, "no tombstones");

                await env.Driver.Extents.PurgeAsync(b.Id, ct).ConfigureAwait(false);
                Check.True(await env.Driver.Extents.ReadActiveAsync(c.Id, "b", ct).ConfigureAwait(false) == null, "active purged");
                Check.Equal(1L, (await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false))!.ObjectCount, "counters untouched");
                await env.Driver.Extents.PurgeAsync("ext_missing", ct).ConfigureAwait(false);
            }));

            cases.Add(Case("T-MMD-24", "Exists for live, expired, and missing keys; includeExpired enumeration", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                Extent live = DbTest.MakeExtent(c.Id, "live", 10);
                Extent dying = DbTest.MakeExtent(c.Id, "dying", 10);
                dying.ExpiresUtc = env.Clock.UtcNow.AddSeconds(1);
                await env.Driver.Extents.CreateAsync(live, ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(dying, ct).ConfigureAwait(false);
                env.Clock.Advance(TimeSpan.FromSeconds(2));

                Check.Equal(1, (await env.Driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery(), ct).ConfigureAwait(false)).Objects.Count, "expired hidden");
                Check.Equal(2, (await env.Driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery(), true, ct).ConfigureAwait(false)).Objects.Count, "includeExpired");
                Check.True(await env.Driver.Extents.ExistsActiveAsync(c.Id, "live", ct).ConfigureAwait(false), "live");
                Check.False(await env.Driver.Extents.ExistsActiveAsync(c.Id, "dying", ct).ConfigureAwait(false), "expired");
                Check.False(await env.Driver.Extents.ExistsActiveAsync(c.Id, "none", ct).ConfigureAwait(false), "missing");
                Check.False(await env.Driver.Extents.ExistsActiveAsync("ctr_missing", "live", ct).ConfigureAwait(false), "missing container");
            }));

            #endregion

            #region Enumeration

            cases.Add(EnumCase("T-MMD-25", "Prefix", new EnumerationQuery { Prefix = "a/" }, "a/1,a/2"));
            cases.Add(EnumCase("T-MMD-26", "Suffix", new EnumerationQuery { Suffix = ".txt" }, "a/2,c/3.txt"));
            cases.Add(Case("T-MMD-27", "Enumeration by CreatedAfterUtc and CreatedBeforeUtc (strict)", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                for (int i = 0; i < 3; i++)
                {
                    Extent e = DbTest.MakeExtent(c.Id, "k" + i, 1);
                    e.CreatedUtc = t0.AddMinutes(i);
                    await env.Driver.Extents.CreateAsync(e, ct).ConfigureAwait(false);
                }
                Check.Equal("k1,k2", JoinKeys((await KeyOrderedAsync(env, c.Id, new EnumerationQuery { CreatedAfterUtc = t0 }, ct).ConfigureAwait(false)).Objects), "after is strict");
                Check.Equal("k0,k1", JoinKeys((await KeyOrderedAsync(env, c.Id, new EnumerationQuery { CreatedBeforeUtc = t0.AddMinutes(2) }, ct).ConfigureAwait(false)).Objects), "before is strict");
            }));
            cases.Add(EnumCase("T-MMD-28", "Labels (every label required)", new EnumerationQuery { Labels = new List<string> { "red", "big" } }, "a/1"));
            cases.Add(EnumCase("T-MMD-29", "Labels, case-insensitive", new EnumerationQuery { Labels = new List<string> { "RED" }, CaseInsensitive = true }, "a/1,b/1"));
            cases.Add(EnumCase("T-MMD-30", "Tags (every tag required)", new EnumerationQuery { Tags = new Dictionary<string, string> { { "env", "prod" }, { "tier", "1" } } }, "a/2"));
            cases.Add(EnumCase("T-MMD-31", "Tags, case-insensitive", new EnumerationQuery { Tags = new Dictionary<string, string> { { "ENV", "PROD" } }, CaseInsensitive = true }, "a/2,c/3.txt"));
            cases.Add(Case("T-MMD-32", "Enumeration across containers by name", async (env, ct) =>
            {
                Container one = await env.Driver.Containers.CreateAsync(new Container { Name = "one" }, ct).ConfigureAwait(false);
                Container two = await env.Driver.Containers.CreateAsync(new Container { Name = "two" }, ct).ConfigureAwait(false);
                Container three = await env.Driver.Containers.CreateAsync(new Container { Name = "three" }, ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(one.Id, "a", 1), ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(two.Id, "b", 1), ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(three.Id, "c", 1), ct).ConfigureAwait(false);
                EnumerationQuery named = new EnumerationQuery { Containers = new List<string> { "one", "three", "nope" }, Ordering = EnumerationOrderEnum.KeyAscending };
                Check.Equal("a,c", JoinKeys((await env.Driver.Extents.EnumerateAsync(null, named, ct).ConfigureAwait(false)).Objects), "named containers");
                Check.Equal(3, (await env.Driver.Extents.EnumerateAsync(null, new EnumerationQuery(), ct).ConfigureAwait(false)).Objects.Count, "all containers");
                Check.Equal("b", JoinKeys((await env.Driver.Extents.EnumerateAsync(two.Id, named, ct).ConfigureAwait(false)).Objects), "container id wins over names");
            }));
            cases.Add(Case("T-MMD-33", "Enumeration by ValueTypes", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                ValueTypeEnum[] types = new ValueTypeEnum[] { ValueTypeEnum.String, ValueTypeEnum.Hash, ValueTypeEnum.List, ValueTypeEnum.SortedSet };
                foreach (ValueTypeEnum type in types)
                {
                    Extent e = DbTest.MakeExtent(c.Id, type.ToString(), 0);
                    e.ValueType = type;
                    await env.Driver.Extents.CreateAsync(e, ct).ConfigureAwait(false);
                }
                EnumerationResult<Extent> result = await KeyOrderedAsync(env, c.Id, new EnumerationQuery { ValueTypes = new List<ValueTypeEnum> { ValueTypeEnum.Hash, ValueTypeEnum.SortedSet } }, ct).ConfigureAwait(false);
                Check.Equal("Hash,SortedSet", JoinKeys(result.Objects), "filtered");
                Check.Equal(ValueTypeEnum.Hash, result.Objects[0].ValueType, "type carried");
                Check.Equal(4, (await env.Driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { ValueTypes = new List<ValueTypeEnum>() }, ct).ConfigureAwait(false)).Objects.Count, "empty list does not filter");
            }));
            cases.Add(Case("T-MMD-34", "Enumeration ordering: created and key, both directions", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                List<string> ids = new List<string>();
                foreach (string key in new string[] { "m", "b", "z", "a" })
                {
                    Extent e = DbTest.MakeExtent(c.Id, key, 1);
                    await env.Driver.Extents.CreateAsync(e, ct).ConfigureAwait(false);
                    ids.Add(e.Id);
                }
                ids.Sort(StringComparer.Ordinal);
                Check.Equal("a,b,m,z", JoinKeys((await env.Driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { Ordering = EnumerationOrderEnum.KeyAscending }, ct).ConfigureAwait(false)).Objects), "key ascending");
                Check.Equal("z,m,b,a", JoinKeys((await env.Driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { Ordering = EnumerationOrderEnum.KeyDescending }, ct).ConfigureAwait(false)).Objects), "key descending");
                Check.Equal(String.Join(",", ids), JoinIds((await env.Driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { Ordering = EnumerationOrderEnum.CreatedAscending }, ct).ConfigureAwait(false)).Objects), "created ascending");
                ids.Reverse();
                Check.Equal(String.Join(",", ids), JoinIds((await env.Driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery(), ct).ConfigureAwait(false)).Objects), "created descending");
            }));
            cases.Add(Case("T-MMD-35", "Enumeration Skip and MaxResults", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                for (int i = 0; i < 7; i++) await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k" + i, 1), ct).ConfigureAwait(false);
                EnumerationResult<Extent> page = await env.Driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { Ordering = EnumerationOrderEnum.KeyAscending, Skip = 2, MaxResults = 3 }, ct).ConfigureAwait(false);
                Check.Equal("k2,k3,k4", JoinKeys(page.Objects), "window");
                Check.Equal(7L, page.TotalRecords, "total");
                Check.Equal(2L, page.RecordsRemaining, "remaining");
                Check.False(page.EndOfResults, "not at end");
                EnumerationResult<Extent> last = await env.Driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { Ordering = EnumerationOrderEnum.KeyAscending, Skip = 5, MaxResults = 3 }, ct).ConfigureAwait(false);
                Check.True(last.EndOfResults, "at end");
                Check.Equal(0L, last.RecordsRemaining, "nothing remaining");
            }));
            cases.Add(Case("T-MMD-36", "Enumeration continuation tokens page by id", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                for (int i = 0; i < 7; i++) await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k" + i, 1), ct).ConfigureAwait(false);
                EnumerationQuery query = new EnumerationQuery { MaxResults = 3, Ordering = EnumerationOrderEnum.CreatedAscending };
                List<string> seen = new List<string>();
                while (true)
                {
                    EnumerationResult<Extent> page = await env.Driver.Extents.EnumerateAsync(c.Id, query, ct).ConfigureAwait(false);
                    foreach (Extent e in page.Objects) seen.Add(e.Id);
                    if (page.EndOfResults) break;
                    query.ContinuationToken = page.ContinuationToken;
                }
                List<string> sorted = new List<string>(seen);
                sorted.Sort(StringComparer.Ordinal);
                Check.Equal(7, seen.Count, "every extent once");
                Check.Equal(String.Join(",", sorted), String.Join(",", seen), "ascending across pages");
            }));
            cases.Add(Case("T-MMD-37", "Enumeration is stable under 32 concurrent writers", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                for (int i = 0; i < 200; i++) await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "base" + i.ToString("D4"), 1), ct).ConfigureAwait(false);
                int stop = 0;
                List<Task> writers = new List<Task>();
                for (int w = 0; w < 32; w++)
                {
                    int writer = w;
                    writers.Add(Task.Run(async () =>
                    {
                        int n = 0;
                        while (Volatile.Read(ref stop) == 0)
                        {
                            string key = "w" + writer + "/" + (n % 20);
                            await env.Driver.Extents.ReplaceAsync(DbTest.MakeExtent(c.Id, key, 1), ct).ConfigureAwait(false);
                            if (n % 3 == 0) await env.Driver.Extents.MarkDeletingAsync(c.Id, key, ct).ConfigureAwait(false);
                            n++;
                        }
                    }, ct));
                }

                try
                {
                    for (int round = 0; round < 20; round++)
                    {
                        EnumerationResult<Extent> all = await env.Driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { MaxResults = 1000, Prefix = "base" }, ct).ConfigureAwait(false);
                        Check.Equal(200, all.Objects.Count, "the untouched keys are always listed");
                        HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                        EnumerationResult<Extent> mixed = await env.Driver.Extents.EnumerateAsync(c.Id, new EnumerationQuery { MaxResults = 1000, Ordering = EnumerationOrderEnum.KeyAscending }, ct).ConfigureAwait(false);
                        foreach (Extent e in mixed.Objects) Check.True(keys.Add(e.Key), "a key appears once per page");
                    }
                }
                finally
                {
                    Volatile.Write(ref stop, 1);
                    await Task.WhenAll(writers).ConfigureAwait(false);
                }

                long active = await env.Driver.Extents.CountActiveAsync(c.Id, ct).ConfigureAwait(false);
                Container? counters = await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false);
                Check.Equal(active, counters!.ObjectCount, "counters match the live set");
            }));

            #endregion

            #region Expiry

            cases.Add(ExpiryCase("T-MMD-38", "Always without an expiry", ExpiryConditionEnum.Always, false, 60, true));
            cases.Add(ExpiryCase("T-MMD-39", "Always with an expiry (and clearing it)", ExpiryConditionEnum.Always, true, null, true));
            cases.Add(ExpiryCase("T-MMD-40", "IfNoExpiry without an expiry", ExpiryConditionEnum.IfNoExpiry, false, 60, true));
            cases.Add(ExpiryCase("T-MMD-41", "IfNoExpiry with an expiry", ExpiryConditionEnum.IfNoExpiry, true, 60, false));
            cases.Add(ExpiryCase("T-MMD-42", "IfHasExpiry without an expiry", ExpiryConditionEnum.IfHasExpiry, false, 60, false));
            cases.Add(ExpiryCase("T-MMD-43", "IfHasExpiry with an expiry", ExpiryConditionEnum.IfHasExpiry, true, 60, true));
            cases.Add(ExpiryCase("T-MMD-44", "IfGreater without an expiry never applies", ExpiryConditionEnum.IfGreater, false, 60, false));
            cases.Add(Case("T-MMD-45", "UpdateExpiry IfGreater with an expiry: greater applies, lesser does not", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                await CreateWithExpiryAsync(env, c.Id, "k", 100, ct).ConfigureAwait(false);
                Check.False((await env.Driver.Extents.UpdateExpiryAsync(c.Id, "k", env.Clock.UtcNow.AddSeconds(50), ExpiryConditionEnum.IfGreater, null, ct).ConfigureAwait(false)).Applied, "lesser refused");
                ExpiryUpdateResult result = await env.Driver.Extents.UpdateExpiryAsync(c.Id, "k", env.Clock.UtcNow.AddSeconds(200), ExpiryConditionEnum.IfGreater, null, ct).ConfigureAwait(false);
                Check.True(result.Applied, "greater applied");
                Check.Equal(env.Clock.UtcNow.AddSeconds(100), result.PreviousExpiresUtc!.Value, "previous expiry reported");
            }));
            cases.Add(ExpiryCase("T-MMD-46", "IfLess without an expiry applies", ExpiryConditionEnum.IfLess, false, 60, true));
            cases.Add(Case("T-MMD-47", "UpdateExpiry IfLess with an expiry: lesser applies, greater does not", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                await CreateWithExpiryAsync(env, c.Id, "k", 100, ct).ConfigureAwait(false);
                Check.False((await env.Driver.Extents.UpdateExpiryAsync(c.Id, "k", env.Clock.UtcNow.AddSeconds(200), ExpiryConditionEnum.IfLess, null, ct).ConfigureAwait(false)).Applied, "greater refused");
                Check.False((await env.Driver.Extents.UpdateExpiryAsync(c.Id, "k", null, ExpiryConditionEnum.IfLess, null, ct).ConfigureAwait(false)).Applied, "clearing is not less");
                Check.True((await env.Driver.Extents.UpdateExpiryAsync(c.Id, "k", env.Clock.UtcNow.AddSeconds(50), ExpiryConditionEnum.IfLess, null, ct).ConfigureAwait(false)).Applied, "lesser applied");
                Check.Equal(env.Clock.UtcNow.AddSeconds(50), (await env.Driver.Extents.ReadActiveAsync(c.Id, "k", ct).ConfigureAwait(false))!.ExpiresUtc!.Value, "stored");
            }));

            cases.Add(Case("T-MMD-48", "beforeCommit runs after the change, before it is final, while overwrites of the key wait", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                Extent extent = DbTest.MakeExtent(c.Id, "k", 10);
                await env.Driver.Extents.CreateAsync(extent, ct).ConfigureAwait(false);
                DateTime target = env.Clock.UtcNow.AddSeconds(30);
                Task<string?>? overwrite = null;
                bool overwriteDoneDuringCallback = true;
                ExpiryUpdateResult result = await env.Driver.Extents.UpdateExpiryAsync(c.Id, "k", target, ExpiryConditionEnum.Always, async (e, expires, token) =>
                {
                    Check.Equal(extent.Id, e.Id, "callback sees the extent");
                    Check.Equal(target, expires!.Value, "callback sees the new expiry");
                    // Another client, not this caller, so it does not count as holding the container.
                    overwrite = Task.Run(() =>
                    {
                        MemoryGateAudit.Detach();
                        return env.Driver.Extents.ReplaceAsync(DbTest.MakeExtent(c.Id, "k", 20), token);
                    }, token);
                    await Task.Delay(100, token).ConfigureAwait(false);
                    overwriteDoneDuringCallback = overwrite.IsCompleted;
                }, ct).ConfigureAwait(false);
                Check.True(result.Applied, "applied");
                Check.False(overwriteDoneDuringCallback, "the overwrite waited for the stripe");
                Check.Equal(extent.Id, await overwrite!.ConfigureAwait(false), "overwrite replaced the updated extent afterwards");
            }));

            cases.Add(Case("T-MMD-49", "beforeCommit failure rolls the expiry back and propagates", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                await CreateWithExpiryAsync(env, c.Id, "k", 100, ct).ConfigureAwait(false);
                DateTime original = env.Clock.UtcNow.AddSeconds(100);
                await Check.ThrowsAsync<InvalidOperationException>(() => env.Driver.Extents.UpdateExpiryAsync(c.Id, "k", null, ExpiryConditionEnum.Always,
                    (e, expires, token) => throw new InvalidOperationException("veto"), ct), "propagates").ConfigureAwait(false);
                Check.Equal(original, (await env.Driver.Extents.ReadActiveAsync(c.Id, "k", ct).ConfigureAwait(false))!.ExpiresUtc!.Value, "expiry restored");
                env.Clock.Advance(TimeSpan.FromSeconds(101));
                Check.Equal(1L, await env.Driver.Extents.CountExpiredAsync(c.Id, ct).ConfigureAwait(false), "still tracked as expiring");
                ExpiryUpdateResult missing = await env.Driver.Extents.UpdateExpiryAsync(c.Id, "nope", null, ExpiryConditionEnum.Always, null, ct).ConfigureAwait(false);
                Check.False(missing.Found, "missing key not found");
            }));

            cases.Add(Case("T-MMD-50", "ClaimExpired under 8 parallel claimers claims each entry once, earliest first", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                for (int i = 0; i < 200; i++)
                {
                    Extent e = DbTest.MakeExtent(c.Id, "k" + i, 5);
                    e.ExpiresUtc = env.Clock.UtcNow.AddSeconds(1 + i);
                    await env.Driver.Extents.CreateAsync(e, ct).ConfigureAwait(false);
                }
                env.Clock.Advance(TimeSpan.FromSeconds(1000));

                IReadOnlyList<Extent> firstBatch = await env.Driver.Extents.ClaimExpiredAsync(3, ct).ConfigureAwait(false);
                Check.Equal("k0,k1,k2", JoinKeys(firstBatch), "earliest expiry first");

                ConcurrentDictionary<string, int> claimed = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
                foreach (Extent e in firstBatch) claimed[e.Id] = 1;
                List<Task> claimers = new List<Task>();
                for (int t = 0; t < 8; t++)
                {
                    claimers.Add(Task.Run(async () =>
                    {
                        while (true)
                        {
                            IReadOnlyList<Extent> batch = await env.Driver.Extents.ClaimExpiredAsync(7, ct).ConfigureAwait(false);
                            if (batch.Count == 0 && await env.Driver.Extents.CountExpiredAsync(null, ct).ConfigureAwait(false) == 0) break;
                            foreach (Extent e in batch) claimed.AddOrUpdate(e.Id, 1, (k, v) => v + 1);
                        }
                    }, ct));
                }
                await Task.WhenAll(claimers).ConfigureAwait(false);

                Check.Equal(200, claimed.Count, "every entry claimed");
                foreach (KeyValuePair<string, int> pair in claimed) Check.Equal(1, pair.Value, "claimed once");
                Container? counters = await env.Driver.Containers.ReadByIdAsync(c.Id, ct).ConfigureAwait(false);
                Check.Equal(0L, counters!.ObjectCount, "count released");
                Check.Equal(0L, counters.TotalBytes, "bytes released");
            }));

            cases.Add(Case("T-MMD-51", "CountExpired and CountActive per container and overall", async (env, ct) =>
            {
                Container a = await NewContainerAsync(env, ct).ConfigureAwait(false);
                Container b = await NewContainerAsync(env, ct).ConfigureAwait(false);
                await CreateWithExpiryAsync(env, a.Id, "x", 5, ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(a.Id, "y", 1), ct).ConfigureAwait(false);
                await CreateWithExpiryAsync(env, b.Id, "z", 50, ct).ConfigureAwait(false);
                env.Clock.Advance(TimeSpan.FromSeconds(10));
                Check.Equal(1L, await env.Driver.Extents.CountExpiredAsync(a.Id, ct).ConfigureAwait(false), "expired in a");
                Check.Equal(0L, await env.Driver.Extents.CountExpiredAsync(b.Id, ct).ConfigureAwait(false), "none in b");
                Check.Equal(1L, await env.Driver.Extents.CountExpiredAsync(null, ct).ConfigureAwait(false), "overall");
                Check.Equal(1L, await env.Driver.Extents.CountActiveAsync(a.Id, ct).ConfigureAwait(false), "live in a");
                Check.Equal(2L, await env.Driver.Extents.CountActiveAsync(null, ct).ConfigureAwait(false), "live overall");
            }));

            cases.Add(Case("T-MMD-52", "ListDeleting in id order with a limit", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                List<string> ids = new List<string>();
                for (int i = 0; i < 5; i++)
                {
                    Extent e = DbTest.MakeExtent(c.Id, "k" + i, 1);
                    await env.Driver.Extents.CreateAsync(e, ct).ConfigureAwait(false);
                    await env.Driver.Extents.MarkDeletingAsync(c.Id, "k" + i, ct).ConfigureAwait(false);
                    ids.Add(e.Id);
                }
                ids.Sort(StringComparer.Ordinal);
                IReadOnlyList<Extent> list = await env.Driver.Extents.ListDeletingAsync(3, ct).ConfigureAwait(false);
                Check.Equal(String.Join(",", ids.GetRange(0, 3)), JoinIds(list), "first three by id");
                foreach (Extent e in list) Check.Equal(ExtentStateEnum.Deleting, e.State, "deleting state");
            }));

            #endregion

            #region Leases-Nodes-History-Events

            cases.Add(Case("T-MMD-53", "Leases are no-ops (D16)", async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                Extent extent = DbTest.MakeExtent(c.Id, "k", 1);
                await env.Driver.Extents.CreateAsync(extent, ct).ConfigureAwait(false);
                LeaseAcquisition? lease = await env.Driver.ReadLeases.AcquireForActiveExtentAsync(c.Id, "k", "node", 30, ct).ConfigureAwait(false);
                Check.Equal(extent.Id, lease!.Extent.Id, "extent resolved");
                Check.True(lease.LeaseId.Length > 0, "lease id issued");
                Check.Equal(0L, await env.Driver.ReadLeases.CountActiveForExtentAsync(extent.Id, ct).ConfigureAwait(false), "nothing tracked");
                Check.True(await env.Driver.ReadLeases.RenewAsync(lease.LeaseId, 30, ct).ConfigureAwait(false), "renew");
                await env.Driver.ReadLeases.ReleaseAsync(lease.LeaseId, ct).ConfigureAwait(false);
                Check.Equal(0, await env.Driver.ReadLeases.PurgeExpiredAsync(ct).ConfigureAwait(false), "purge expired");
                Check.Equal(0, await env.Driver.ReadLeases.PurgeForNodeAsync("node", ct).ConfigureAwait(false), "purge node");
                Check.True(await env.Driver.ReadLeases.AcquireForActiveExtentAsync(c.Id, "none", "node", 30, ct).ConfigureAwait(false) == null, "no live extent");
                Check.True(await env.Driver.Extents.MarkDeletingAsync(c.Id, "k", ct).ConfigureAwait(false) != null, "delete never waits on readers");
            }));

            cases.Add(Case("T-MMD-54", "One-row nodes table", async (env, ct) =>
            {
                await env.Driver.Nodes.UpsertHeartbeatAsync(new NodeRecord { Id = "n1", Hostname = "h1", LastHeartbeatUtc = env.Clock.UtcNow }, ct).ConfigureAwait(false);
                await env.Driver.Nodes.UpsertHeartbeatAsync(new NodeRecord { Id = "n1", Hostname = "h1b", LastHeartbeatUtc = env.Clock.UtcNow }, ct).ConfigureAwait(false);
                IReadOnlyList<NodeRecord> list = await env.Driver.Nodes.ListAsync(ct).ConfigureAwait(false);
                Check.Equal(1, list.Count, "one row");
                Check.Equal("h1b", list[0].Hostname, "refreshed");
                Check.Equal(0, (await env.Driver.Nodes.ListDeadAsync(30, ct).ConfigureAwait(false)).Count, "alive");
                env.Clock.Advance(TimeSpan.FromSeconds(60));
                Check.Equal(1, (await env.Driver.Nodes.ListDeadAsync(30, ct).ConfigureAwait(false)).Count, "dead after the threshold");
                await env.Driver.Nodes.UpsertHeartbeatAsync(new NodeRecord { Id = "n2", LastHeartbeatUtc = env.Clock.UtcNow }, ct).ConfigureAwait(false);
                list = await env.Driver.Nodes.ListAsync(ct).ConfigureAwait(false);
                Check.Equal(1, list.Count, "still one row");
                Check.Equal("n2", list[0].Id, "replaced by the new node");
                await env.Driver.Nodes.DeleteAsync("n2", ct).ConfigureAwait(false);
                Check.Equal(0, (await env.Driver.Nodes.ListAsync(ct).ConfigureAwait(false)).Count, "deleted");
            }));

            cases.Add(Case("T-MMD-55", "Request history create and read with headers and bodies", async (env, ct) =>
            {
                RequestHistoryEntry entry = History("GET", "/a", 200, DateTime.UtcNow);
                entry.RequestHeaders["h"] = "v";
                entry.RequestBody = "body";
                await env.Driver.RequestHistory.CreateAsync(entry, ct).ConfigureAwait(false);
                RequestHistoryEntry? read = await env.Driver.RequestHistory.ReadAsync(entry.Id, ct).ConfigureAwait(false);
                Check.Equal("v", read!.RequestHeaders["h"], "headers");
                Check.Equal("body", read.RequestBody, "body");
                Check.True(await env.Driver.RequestHistory.ReadAsync("missing", ct).ConfigureAwait(false) == null, "missing");
            }));

            cases.Add(Case("T-MMD-56", "Request history filters and pages newest first, without bodies", async (env, ct) =>
            {
                DateTime t0 = DateTime.UtcNow.AddMinutes(-30);
                for (int i = 0; i < 10; i++)
                {
                    RequestHistoryEntry e = History(i % 2 == 0 ? "GET" : "PUT", "/obj/" + i, i < 8 ? 200 : 500, t0.AddMinutes(i));
                    e.RequestBody = "b";
                    await env.Driver.RequestHistory.CreateAsync(e, ct).ConfigureAwait(false);
                }
                RequestHistoryPage page = await env.Driver.RequestHistory.EnumerateAsync(new RequestHistoryFilter { Method = "get", PageSize = 2, PageNumber = 2 }, ct).ConfigureAwait(false);
                Check.Equal(5L, page.TotalCount, "five GETs");
                Check.Equal(2, page.Entries.Count, "page size");
                Check.Equal("/obj/4", page.Entries[0].Path, "newest first, second page");
                Check.True(page.Entries[0].RequestBody == null, "no bodies in lists");
                Check.Equal(2L, (await env.Driver.RequestHistory.EnumerateAsync(new RequestHistoryFilter { StatusCode = 500 }, ct).ConfigureAwait(false)).TotalCount, "status");
                Check.Equal(1L, (await env.Driver.RequestHistory.EnumerateAsync(new RequestHistoryFilter { PathContains = "/obj/7" }, ct).ConfigureAwait(false)).TotalCount, "path");
                Check.Equal(3L, (await env.Driver.RequestHistory.EnumerateAsync(new RequestHistoryFilter { FromUtc = t0.AddMinutes(2), ToUtc = t0.AddMinutes(4) }, ct).ConfigureAwait(false)).TotalCount, "inclusive range");
            }));

            cases.Add(Case("T-MMD-57", "Request history summary totals and gap-filled buckets", async (env, ct) =>
            {
                DateTime from = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
                await env.Driver.RequestHistory.CreateAsync(History("GET", "/", 200, from.AddMinutes(1), 10), ct).ConfigureAwait(false);
                await env.Driver.RequestHistory.CreateAsync(History("GET", "/", 404, from.AddMinutes(2), 30), ct).ConfigureAwait(false);
                await env.Driver.RequestHistory.CreateAsync(History("GET", "/", 200, from.AddMinutes(40), 20), ct).ConfigureAwait(false);
                await env.Driver.RequestHistory.CreateAsync(History("GET", "/", 200, from.AddMinutes(60), 20), ct).ConfigureAwait(false);
                RequestHistorySummary summary = await env.Driver.RequestHistory.SummarizeAsync(new RequestHistoryFilter { FromUtc = from, ToUtc = from.AddMinutes(60), BucketMinutes = 15 }, ct).ConfigureAwait(false);
                Check.Equal(3L, summary.TotalCount, "to is exclusive");
                Check.Equal(2L, summary.TotalSuccess, "success");
                Check.Equal(1L, summary.TotalFailure, "failure");
                Check.Equal(20.0, summary.AverageDurationMs, "average");
                Check.Equal(4, summary.Buckets.Count, "four buckets");
                Check.Equal(1L, summary.Buckets[0].SuccessCount, "first bucket success");
                Check.Equal(1L, summary.Buckets[0].FailureCount, "first bucket failure");
                Check.Equal(0L, summary.Buckets[1].SuccessCount + summary.Buckets[1].FailureCount, "empty bucket present");
                Check.Equal(from.AddMinutes(15), summary.Buckets[0].BucketEndUtc, "bucket end");
            }));

            cases.Add(Case("T-MMD-58", "Request history delete, delete many, and prune", async (env, ct) =>
            {
                DateTime t0 = DateTime.UtcNow.AddHours(-2);
                List<string> ids = new List<string>();
                for (int i = 0; i < 6; i++)
                {
                    RequestHistoryEntry e = History(i < 3 ? "GET" : "DELETE", "/", 200, t0.AddMinutes(i * 20));
                    ids.Add(e.Id);
                    await env.Driver.RequestHistory.CreateAsync(e, ct).ConfigureAwait(false);
                }
                Check.True(await env.Driver.RequestHistory.DeleteAsync(ids[5], ct).ConfigureAwait(false), "deleted");
                Check.False(await env.Driver.RequestHistory.DeleteAsync(ids[5], ct).ConfigureAwait(false), "second delete");
                Check.Equal(2, await env.Driver.RequestHistory.DeleteManyAsync(new RequestHistoryFilter { Method = "DELETE" }, ct).ConfigureAwait(false), "delete many");
                Check.Equal(2, await env.Driver.RequestHistory.PruneAsync(t0.AddMinutes(30), ct).ConfigureAwait(false), "pruned older");
                Check.Equal(1L, (await env.Driver.RequestHistory.EnumerateAsync(new RequestHistoryFilter(), ct).ConfigureAwait(false)).TotalCount, "one left");
            }));

            cases.Add(Case("T-MMD-59", "Request history ring drops the oldest beyond capacity (D24)", async (env, ct) =>
            {
                env.Store.RequestHistoryCapacity = 5;
                DateTime t0 = DateTime.UtcNow.AddMinutes(-10);
                List<string> ids = new List<string>();
                for (int i = 0; i < 8; i++)
                {
                    RequestHistoryEntry e = History("GET", "/" + i, 200, t0.AddSeconds(i));
                    ids.Add(e.Id);
                    await env.Driver.RequestHistory.CreateAsync(e, ct).ConfigureAwait(false);
                }
                RequestHistoryPage page = await env.Driver.RequestHistory.EnumerateAsync(new RequestHistoryFilter { PageSize = 100 }, ct).ConfigureAwait(false);
                Check.Equal(5L, page.TotalCount, "capacity held");
                Check.True(await env.Driver.RequestHistory.ReadAsync(ids[2], ct).ConfigureAwait(false) == null, "oldest dropped");
                Check.NotNull(await env.Driver.RequestHistory.ReadAsync(ids[3], ct).ConfigureAwait(false), "newer kept");
                Check.Equal(0L, env.Store.Accountant.UsedBytes, "history is not counted against the limit");
            }));

            cases.Add(Case("T-MMD-60", "Event channels: fan-out, validation, and payload limit", async (env, ct) =>
            {
                ConcurrentQueue<string> one = new ConcurrentQueue<string>();
                ConcurrentQueue<string> two = new ConcurrentQueue<string>();
                using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    TaskCompletionSource<bool> ready1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    TaskCompletionSource<bool> ready2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    Task l1 = env.Driver.Events.ListenAsync("chan_1", p => one.Enqueue(p), () => ready1.TrySetResult(true), stop.Token);
                    Task l2 = env.Driver.Events.ListenAsync("chan_1", p => two.Enqueue(p), () => ready2.TrySetResult(true), stop.Token);
                    await ready1.Task.ConfigureAwait(false);
                    await ready2.Task.ConfigureAwait(false);
                    await env.Driver.Events.PublishAsync("chan_1", "hello", ct).ConfigureAwait(false);
                    await env.Driver.Events.PublishAsync("other", "ignored", ct).ConfigureAwait(false);
                    Check.Equal(1, one.Count, "first listener");
                    Check.Equal(1, two.Count, "second listener");
                    await Check.ThrowsAsync<ArgumentException>(() => env.Driver.Events.PublishAsync("bad-channel", "x", ct), "channel validated").ConfigureAwait(false);
                    await Check.ThrowsAsync<ArgumentException>(() => env.Driver.Events.PublishAsync("chan_1", new string('x', 7901), ct), "payload limit").ConfigureAwait(false);
                    stop.Cancel();
                    await Task.WhenAll(l1, l2).ConfigureAwait(false);
                }
                await env.Driver.Events.PublishAsync("chan_1", "after", ct).ConfigureAwait(false);
                Check.Equal(1, one.Count, "unsubscribed on cancel");
            }));

            #endregion

            return new TestSuiteDescriptor(Suite, "Memory metadata driver (T-MMD)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<Env, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, async ct =>
            {
                using (Env env = new Env())
                {
                    await body(env, ct).ConfigureAwait(false);
                }
            });
        }

        private static TestCaseDescriptor EnumCase(string id, string field, EnumerationQuery query, string expectedKeys)
        {
            return Case(id, "Enumeration by " + field, async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "a/1", 1, new List<string> { "red", "big" }, new Dictionary<string, string> { { "env", "dev" } }), ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "a/2.txt", 1, new List<string> { "blue" }, new Dictionary<string, string> { { "env", "prod" }, { "tier", "1" } }), ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "b/1", 1, new List<string> { "Red" }, new Dictionary<string, string> { { "Env", "dev" } }), ct).ConfigureAwait(false);
                await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "c/3.txt", 1, new List<string> { "big" }, new Dictionary<string, string> { { "Env", "Prod" } }), ct).ConfigureAwait(false);
                EnumerationResult<Extent> result = await KeyOrderedAsync(env, c.Id, query, ct).ConfigureAwait(false);
                Check.Equal(expectedKeys, JoinKeys(result.Objects).Replace("a/2.txt", "a/2"), field);
            });
        }

        private static TestCaseDescriptor ExpiryCase(string id, string name, ExpiryConditionEnum condition, bool hasExpiry, int? newSeconds, bool expectApplied)
        {
            return Case(id, "UpdateExpiry " + name, async (env, ct) =>
            {
                Container c = await NewContainerAsync(env, ct).ConfigureAwait(false);
                if (hasExpiry) await CreateWithExpiryAsync(env, c.Id, "k", 100, ct).ConfigureAwait(false);
                else await env.Driver.Extents.CreateAsync(DbTest.MakeExtent(c.Id, "k", 1), ct).ConfigureAwait(false);
                DateTime? before = hasExpiry ? env.Clock.UtcNow.AddSeconds(100) : (DateTime?)null;
                DateTime? requested = newSeconds.HasValue ? env.Clock.UtcNow.AddSeconds(newSeconds.Value) : (DateTime?)null;

                ExpiryUpdateResult result = await env.Driver.Extents.UpdateExpiryAsync(c.Id, "k", requested, condition, null, ct).ConfigureAwait(false);
                Check.True(result.Found, "found");
                Check.Equal(expectApplied, result.Applied, "applied");
                Check.True(result.PreviousExpiresUtc == before, "previous expiry");
                Extent? read = await env.Driver.Extents.ReadActiveAsync(c.Id, "k", ct).ConfigureAwait(false);
                DateTime? expected = expectApplied ? requested : before;
                Check.True(read!.ExpiresUtc == expected, "stored expiry");
                Check.True(result.ExpiresUtc == expected, "result expiry");

                env.Clock.Advance(TimeSpan.FromSeconds(1000));
                Check.Equal(expected.HasValue ? 1L : 0L, await env.Driver.Extents.CountExpiredAsync(c.Id, ct).ConfigureAwait(false), "expiry index follows the change");
            });
        }

        private static async Task CreateWithExpiryAsync(Env env, string containerId, string key, int seconds, CancellationToken ct)
        {
            Extent e = DbTest.MakeExtent(containerId, key, 1);
            e.ExpiresUtc = env.Clock.UtcNow.AddSeconds(seconds);
            await env.Driver.Extents.CreateAsync(e, ct).ConfigureAwait(false);
        }

        private static Task<EnumerationResult<Extent>> KeyOrderedAsync(Env env, string containerId, EnumerationQuery query, CancellationToken ct)
        {
            query.Ordering = EnumerationOrderEnum.KeyAscending;
            return env.Driver.Extents.EnumerateAsync(containerId, query, ct);
        }

        private static Task<Container> NewContainerAsync(Env env, CancellationToken ct)
        {
            return env.Driver.Containers.CreateAsync(new Container { Name = DbTest.NewContainerName() }, ct);
        }

        private static ConcurrentQueue<MemoryEntryRemovedEventArgs> Watch(Env env)
        {
            ConcurrentQueue<MemoryEntryRemovedEventArgs> queue = new ConcurrentQueue<MemoryEntryRemovedEventArgs>();
            env.Store.EntryRemoved += (sender, args) => queue.Enqueue(args);
            return queue;
        }

        private static async Task ExpectStatusAsync(int status, Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (PepperXException ex)
            {
                Check.Equal(status, ex.StatusCode, "status code");
                return;
            }

            throw new Exception("Assertion failed: expected a PepperXException with status " + status);
        }

        private static RequestHistoryEntry History(string method, string path, int status, DateTime createdUtc, double durationMs = 5)
        {
            return new RequestHistoryEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                Method = method,
                Path = path,
                Url = "http://localhost" + path,
                StatusCode = status,
                DurationMs = durationMs,
                CreatedUtc = createdUtc
            };
        }

        private static string JoinNames(List<Container> items)
        {
            List<string> names = new List<string>();
            foreach (Container c in items) names.Add(c.Name);
            return String.Join(",", names);
        }

        private static string JoinIds(List<Container> items)
        {
            List<string> ids = new List<string>();
            foreach (Container c in items) ids.Add(c.Id);
            return String.Join(",", ids);
        }

        private static string JoinKeys(IEnumerable<Extent> items)
        {
            List<string> keys = new List<string>();
            foreach (Extent e in items) keys.Add(e.Key);
            return String.Join(",", keys);
        }

        private static string JoinIds(IEnumerable<Extent> items)
        {
            List<string> ids = new List<string>();
            foreach (Extent e in items) ids.Add(e.Id);
            return String.Join(",", ids);
        }

        #endregion

        #region Private-Classes

        private sealed class Env : IDisposable
        {
            public ManualMemoryClock Clock { get; }

            public MemoryStore Store { get; }

            public MemoryMetadataDatabaseDriver Driver { get; }

            public Env()
            {
                Clock = new ManualMemoryClock(new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));
                Store = TestTarget.NewStore(clock: Clock);
                Driver = TestTarget.NewMemoryMetadata(Store);
            }

            public void Dispose()
            {
                Driver.Dispose();
            }
        }

        #endregion
    }
}
