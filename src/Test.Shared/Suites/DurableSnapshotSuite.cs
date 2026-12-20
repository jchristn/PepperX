namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Memory;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Storage.Memory;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-DSN: structured snapshots (M8-06) and rehydration of version 2 extents (M8-07). Values are seeded
    /// directly through the member-table methods; cases that need commands run the Durable engine.
    /// Every case runs on a fresh database and storage root, since pickup and rehydration scan everything.
    /// </summary>
    public static class DurableSnapshotSuite
    {
        private const string SuiteId = "DurableSnapshot";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Durable structured snapshots and rehydration",
                cases: new List<TestCaseDescriptor>
                {
                    Case("T-DSN-01", "A snapshot is written within the delay after a change", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 1))
                        {
                            // Mark before the timer starts so "not written at once" holds however slow the read is.
                            await writer.NotifyChangedAsync(h.Id, ct);
                            Check.Equal(1, writer.PendingCount, "marked dirty, not yet written");
                            Check.True(String.IsNullOrEmpty((await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!.StorageLocation), "not written at once");
                            writer.Start();
                            Check.True(await TestWait.UntilAsync(() => writer.SnapshotsWritten == 1, ct), "written by the background writer");
                            Check.True(writer.LastSnapshotLag >= TimeSpan.FromSeconds(1), "written no sooner than the delay: " + writer.LastSnapshotLag);
                        }
                        Extent after = (await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!;
                        ExtentHeader header = await stack.Storage.ReadHeaderAsync(after.StorageLocation, ct);
                        Check.Equal(ValueTypeEnum.Hash, header.ValueType, "header value type");
                        Check.Equal(after.Version, header.Version, "header version");
                        Check.Equal(1L, header.MemberCount, "header member count");
                        Check.Equal(2, header.FormatVersion, "format version 2");
                    }),

                    Case("T-DSN-02", "Synchronous snapshot with delay 0", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent l = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "l", DurableTestHelper.List("x", "y"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                        {
                            await writer.NotifyChangedAsync(l.Id, ct);
                            Check.Equal(1L, writer.SnapshotsWritten, "written before the call returned");
                            Check.Equal(0, writer.PendingCount, "nothing pending");
                        }
                        Extent after = (await stack.Db.Extents.ReadByIdAsync(l.Id, ct))!;
                        Check.True(after.SnapshotUtc.HasValue && after.SnapshotUtc.Value >= after.LastUpdateUtc, "snapshot_utc recorded");
                        byte[] payload = await StorageTestHelper.ReadAllAsync(stack.Storage, after.StorageLocation, true, ct);
                        ListEnvelope decoded = (ListEnvelope)ValueSnapshotCodec.Decode(payload);
                        Check.Equal("x,y", Encoding.UTF8.GetString(decoded.Elements[0]) + "," + Encoding.UTF8.GetString(decoded.Elements[1]), "payload holds the list");
                    }),

                    Case("T-DSN-03", "Repeated changes within the delay produce one write", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent s = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "s", DurableTestHelper.Set("m0"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 2))
                        {
                            // All ten changes land before the timer starts, so they fall within one delay window
                            // however slowly the seeding runs; the coalescing (one dirty mark) is what is proven.
                            for (int i = 1; i <= 10; i++)
                            {
                                await DurableTestHelper.SeedAsync(stack.Db, c.Id, "s", DurableTestHelper.Set("m" + i), ct);
                                await writer.NotifyChangedAsync(s.Id, ct);
                            }
                            Check.Equal(1, writer.PendingCount, "ten changes, one pending value");
                            writer.Start();
                            Check.True(await TestWait.UntilAsync(() => writer.SnapshotsWritten >= 1, ct), "written");
                            Check.Equal(0, writer.PendingCount, "nothing left to write");
                            Check.Equal(1L, writer.SnapshotsWritten, "exactly one write");
                        }
                        Extent after = (await stack.Db.Extents.ReadByIdAsync(s.Id, ct))!;
                        Check.Equal(11L, (await stack.Storage.ReadHeaderAsync(after.StorageLocation, ct)).MemberCount, "the write holds every change");
                    }),

                    Case("T-DSN-04", "Dirty values left by a killed node are picked up by another", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent z = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "z", DurableTestHelper.SortedSet(new string[] { "a", "b" }, new double[] { 1, 2 }), ct);
                        StructuredSnapshotWriter dead = DurableTestHelper.Writer(stack, 30);
                        await dead.NotifyChangedAsync(z.Id, ct);
                        dead.Dispose();

                        using (StructuredSnapshotWriter survivor = DurableTestHelper.Writer(stack, 30))
                        {
                            survivor.PickupGrace = TimeSpan.Zero;
                            Check.Equal(1, await survivor.PickupStaleAsync(ct), "picked up");
                        }
                        Check.Equal(0L, await stack.Db.StructuredValues!.CountStaleSnapshotsAsync(ct), "no stale values left");
                    }),

                    Case("T-DSN-05", "snapshot_utc tracks changes", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        Check.Equal(1L, await stack.Db.StructuredValues!.CountStaleSnapshotsAsync(ct), "new value is stale");
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                        {
                            await writer.WriteSnapshotAsync(h.Id, ct);
                            Check.Equal(0L, await stack.Db.StructuredValues!.CountStaleSnapshotsAsync(ct), "current after the write");
                            Check.False(await writer.WriteSnapshotAsync(h.Id, ct), "a current value is not written again");
                            await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("b", "2"), ct);
                            Check.Equal(1L, await stack.Db.StructuredValues!.CountStaleSnapshotsAsync(ct), "stale after a change");
                            await stack.Db.StructuredValues!.MarkSnapshotWrittenAsync(h.Id, 1, "stale/version.pxe", ct);
                            Check.Equal(1L, await stack.Db.StructuredValues!.CountStaleSnapshotsAsync(ct), "a mark for an older version is refused");
                        }
                    }),

                    Case("T-DSN-06", "rehydrate Verify reports stale snapshots", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        await DurableTestHelper.SeedAsync(stack.Db, c.Id, "never", DurableTestHelper.Set("x"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0)) await writer.WriteSnapshotAsync(h.Id, ct);
                        await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("b", "2"), ct);

                        RehydrationReport report = await stack.Rehydration.RehydrateAsync(RehydrationModeEnum.Verify, ct);
                        Check.Equal(2L, report.StaleSnapshots, "two stale values");
                        Check.True(report.Drift.Exists(d => d.Contains("(h)") && d.Contains("stale snapshot")), "changed value listed");
                        Check.True(report.Drift.Exists(d => d.Contains("(never)") && d.Contains("never written")), "never-written value listed");
                        Check.Equal(0L, report.RowsRemoved, "verify changes nothing");
                        Check.True(await stack.Db.Extents.ReadActiveAsync(c.Id, "never", ct) != null, "a value without a snapshot file is not an orphan");
                    }),

                    RebuildCase("T-DSN-07", "Rebuild restores a hash as of its snapshot", DurableTestHelper.Hash("f1", "v1", "f2", "v2")),
                    RebuildCase("T-DSN-08", "Rebuild restores a hash with field TTLs", HashWithTtl()),
                    RebuildCase("T-DSN-09", "Rebuild restores a list as of its snapshot", DurableTestHelper.List("a", "b", "a", "")),
                    RebuildCase("T-DSN-10", "Rebuild restores a set as of its snapshot", DurableTestHelper.Set("x", "y", "z")),
                    RebuildCase("T-DSN-11", "Rebuild restores a sorted set as of its snapshot", DurableTestHelper.SortedSet(new string[] { "a", "b", "c" }, new double[] { 1.5, Double.NegativeInfinity, 1.5 })),
                    RebuildCase("T-DSN-12", "Rebuild restores a stream with groups and pending entries", StreamWithGroups()),
                    RebuildCase("T-DSN-25", "Rebuild restores a set with member expiries (snapshot codec version 2)", SetWithTtl()),

                    Case("T-DSN-13", "Rebuild with a mix of strings and structured values", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        await stack.Writes.WriteAsync(c.Name, "s1", new MemoryStream(Encoding.UTF8.GetBytes("hello")), "text/plain", null, null, null, false, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        Extent l = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "l", DurableTestHelper.List("x"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                        {
                            await writer.WriteSnapshotAsync(h.Id, ct);
                            await writer.WriteSnapshotAsync(l.Id, ct);
                        }
                        Container source = (await stack.Db.Containers.ReadByIdAsync(c.Id, ct))!;

                        await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                        {
                            RehydrationReport report = await new RehydrationService(fresh, stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                            Check.Equal(3L, report.RowsAdded, "three rows added");
                            Check.Equal(2L, report.StructuredRestored, "two structured values restored");
                            Container rebuilt = (await fresh.Containers.ReadByIdAsync(c.Id, ct))!;
                            Check.Equal(source.ObjectCount, rebuilt.ObjectCount, "object count");
                            Check.Equal(source.TotalBytes, rebuilt.TotalBytes, "total bytes");
                            Check.Equal(ValueTypeEnum.String, (await fresh.Extents.ReadActiveAsync(c.Id, "s1", ct))!.ValueType, "string restored");
                            Check.Equal(0L, report.StaleSnapshots, "restored values are current");

                            RehydrationReport again = await new RehydrationService(fresh, stack.Storage).RehydrateAsync(RehydrationModeEnum.Verify, ct);
                            Check.Equal(0, again.Drift.Count, "no drift after the rebuild: " + String.Join(" | ", again.Drift));
                        }, ct);
                    }),

                    Case("T-DSN-14", "Strings have format version 1, and structured values version 2", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        ObjectWriteResponse s = await stack.Writes.WriteAsync(c.Name, "s", new MemoryStream(Encoding.UTF8.GetBytes("v")), "text/plain", null, null, null, false, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0)) await writer.WriteSnapshotAsync(h.Id, ct);

                        // The reader of a value goes by this version.
                        Check.Equal(1, (await stack.Storage.ReadHeaderAsync((await stack.Db.Extents.ReadByIdAsync(s.ExtentId, ct))!.StorageLocation, ct)).FormatVersion, "strings stay version 1");
                        Check.Equal(2, (await stack.Storage.ReadHeaderAsync((await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!.StorageLocation, ct)).FormatVersion, "structured snapshots are version 2");
                    }),

                    Case("T-DSN-15", "Deleting a value removes its snapshot", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0)) await writer.WriteSnapshotAsync(h.Id, ct);
                        string location = (await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!.StorageLocation;
                        Check.True(await stack.Deletes.DeleteAsync(c.Name, "h", ct), "deleted");
                        Check.False(await stack.Storage.ExistsAsync(location, ct), "snapshot removed");
                        Check.Equal(0L, (long)(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM hash_fields WHERE extent_id = @p0;", ct, h.Id))!, "member rows removed");
                        Check.Equal(0L, (await stack.Db.Containers.ReadByIdAsync(c.Id, ct))!.ObjectCount, "count released");
                        Check.Equal(0L, (await stack.Db.Containers.ReadByIdAsync(c.Id, ct))!.TotalBytes, "bytes released");
                    }),

                    Case("T-DSN-16", "A snapshot written for a value deleted meanwhile is removed", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        Check.True(await stack.Deletes.DeleteAsync(c.Name, "h", ct), "deleted before any snapshot");
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                        {
                            Check.False(await writer.WriteSnapshotAsync(h.Id, ct), "nothing to write");
                        }
                        int files = 0;
                        await foreach (string _ in stack.Storage.EnumerateExtentLocationsAsync(ct)) files++;
                        Check.Equal(0, files, "no extent files");
                    }),

                    Case("T-DSN-17", "Snapshot corruption is detected by checksum", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("field", "value"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0)) await writer.WriteSnapshotAsync(h.Id, ct);
                        string path = PathOf(root, (await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!.StorageLocation);
                        byte[] file = File.ReadAllBytes(path);
                        int at = file.AsSpan().IndexOf("value"u8);
                        Check.True(at > 0, "the value is in the file");
                        file[at] ^= 0xFF;
                        File.WriteAllBytes(path, file);

                        await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                        {
                            RehydrationReport report = await new RehydrationService(fresh, stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                            Check.Equal(0L, report.StructuredRestored, "corrupt snapshot not restored");
                            Check.True(report.Drift.Exists(d => d.Contains("could not be decoded")), "reported: " + String.Join(" | ", report.Drift));
                            Check.True(await fresh.Extents.ReadByIdAsync(h.Id, ct) == null, "no row");
                        }, ct);
                    }),

                    Case("T-DSN-18", "A truncated snapshot is detected", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent z = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "z", DurableTestHelper.SortedSet(new string[] { "a" }, new double[] { 1 }), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0)) await writer.WriteSnapshotAsync(z.Id, ct);
                        string path = PathOf(root, (await stack.Db.Extents.ReadByIdAsync(z.Id, ct))!.StorageLocation);
                        byte[] file = File.ReadAllBytes(path);
                        File.WriteAllBytes(path, file.AsSpan(0, file.Length - 20).ToArray());

                        await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                        {
                            RehydrationReport report = await new RehydrationService(fresh, stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                            Check.Equal(0L, report.StructuredRestored, "truncated snapshot not restored");
                            Check.True(report.Drift.Count > 0, "reported");
                        }, ct);
                    }),

                    Case("T-DSN-19", "Snapshots survive a writer restart", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        using (StructuredSnapshotWriter first = DurableTestHelper.Writer(stack, 0)) await first.WriteSnapshotAsync(h.Id, ct);
                        using (StructuredSnapshotWriter second = DurableTestHelper.Writer(stack, 0))
                        {
                            second.PickupGrace = TimeSpan.Zero;
                            Check.Equal(0, await second.PickupStaleAsync(ct), "nothing to redo after restart");
                        }
                        Extent after = (await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!;
                        Check.True(await stack.Storage.ExistsAsync(after.StorageLocation, ct), "file intact");
                    }),

                    Case("T-DSN-20", "Container delete removes snapshots", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0)) await writer.WriteSnapshotAsync(h.Id, ct);
                        string location = (await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!.StorageLocation;
                        await stack.Containers.DeleteAsync(c.Name, true, ct);
                        Check.False(await stack.Storage.ExistsAsync(location, ct), "snapshot removed");
                        Check.Equal(0L, (long)(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM hash_fields;", ct))!, "member rows removed");
                    }),

                    Case("T-DSN-21", "Expiry removes snapshots", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0)) await writer.WriteSnapshotAsync(h.Id, ct);
                        string location = (await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!.StorageLocation;
                        await stack.Expiry.SetExpiryAsync(c.Name, "h", DateTime.UtcNow.AddMilliseconds(50), ExpiryConditionEnum.Always, ct);
                        // The sweeper compares with the PostgreSQL clock: sweep until the row is claimed.
                        Check.True(await TestWait.UntilAsync(async () =>
                        {
                            await stack.Sweeper.RunOnceAsync(ct);
                            return await stack.Db.Extents.ReadByIdAsync(h.Id, ct) == null;
                        }, ct), "row gone");
                        Check.False(await stack.Storage.ExistsAsync(location, ct), "snapshot removed");
                        Check.Equal(0L, (long)(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM hash_fields;", ct))!, "member rows removed");
                    }),

                    Case("T-DSN-22", "An empty value never gets a snapshot", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.CreateEmptyAsync(stack.Db, c.Id, "h", ValueTypeEnum.Hash, ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                        {
                            Check.False(await writer.WriteSnapshotAsync(h.Id, ct), "not written");
                            Check.Equal(1L, writer.SnapshotsSkipped, "counted as skipped");
                        }
                        Check.Equal("", (await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!.StorageLocation, "no file recorded");
                    }),

                    Case("T-DSN-23", "Snapshot metrics count writes, skips, and supersessions", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                        {
                            await writer.WriteSnapshotAsync(h.Id, ct);
                            await writer.WriteSnapshotAsync(h.Id, ct);
                            Check.Equal(1L, writer.SnapshotsWritten, "one write");
                            Check.Equal(1L, writer.SnapshotsSkipped, "one skip (already current)");
                            Check.Equal(0L, writer.SnapshotsFailed, "no failures");
                        }
                    }),

                    Case("T-DSN-24", "Only one node writes a value at a time", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        IAsyncDisposable? held = await stack.Db.StructuredValues!.TryClaimSnapshotAsync(h.Id, ct);
                        Check.NotNull(held, "claim taken");
                        Check.True(await stack.Db.StructuredValues!.TryClaimSnapshotAsync(h.Id, ct) == null, "second claim refused");
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                        {
                            Check.False(await writer.WriteSnapshotAsync(h.Id, ct), "writer skips a claimed value");
                            await held!.DisposeAsync();
                            Check.True(await writer.WriteSnapshotAsync(h.Id, ct), "written once released");
                        }
                    }),

                    Case("T-DSN-29", "More snapshots at once than the pool has connections do not wait for each other", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 3600))
                        {
                            writer.WriteConcurrency = 64;
                            for (int i = 0; i < 64; i++)
                            {
                                Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h" + i, DurableTestHelper.Hash("a", "1"), ct);
                                await writer.NotifyChangedAsync(h.Id, ct);
                            }
                            Stopwatch elapsed = Stopwatch.StartNew();
                            Check.Equal(64, await writer.FlushAsync(ct), "written");
                            Check.Equal(0L, writer.SnapshotsFailed, "no failures");
                            Check.True(elapsed.Elapsed < TimeSpan.FromSeconds(10), "no wait for a connection: " + elapsed.Elapsed);
                        }
                    }),

                    HugeCase(),
                    LagCase(),
                    MemoryCase(),
                    Kill2NCase()
                });
        }

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<ServiceStack, string, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }
            return new TestCaseDescriptor(SuiteId, caseId, displayName, ct => DurableTestHelper.WithFreshStackAsync((stack, root) => body(stack, root, ct), ct));
        }

        private static TestCaseDescriptor HugeCase()
        {
            return Case("T-DSN-Huge", "Snapshot of a 1,000,000-member value does not block commands on that key beyond its read", async (stack, root, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
                PostgresqlDataTypeEngine engine = stack.CreateEngine();
                HashEnvelope big = new HashEnvelope();
                for (int i = 0; i < 1000000; i++) big.Fields.Add(new HashFieldEntry(DurableTestHelper.B("f" + i), DurableTestHelper.B("v")));
                ValueReplaceResult replaced = await engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "h", Envelope = big }, ct);

                using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                {
                    Task<bool> snapshot = Task.Run(() => writer.WriteSnapshotAsync(replaced.ExtentId!, ct), ct);
                    int during = 0;
                    TimeSpan slowest = TimeSpan.Zero;
                    while (!snapshot.IsCompleted)
                    {
                        Stopwatch sw = Stopwatch.StartNew();
                        string reply = await EngineScript.ExecuteAsync(engine, context, new[] { "HSET", "h", "n" + during, "v" }, ct);
                        if (sw.Elapsed > slowest) slowest = sw.Elapsed;
                        Check.Equal(":1\r\n", reply, "HSET during the snapshot");
                        during++;
                    }
                    await snapshot;
                    Check.True(during > 0, "commands ran while the snapshot was being written");
                    Check.True(slowest < TimeSpan.FromSeconds(2), "no command waited on the snapshot: slowest " + slowest);
                    Check.Equal(0L, writer.SnapshotsFailed, "no failure");
                    // The changes made during the write supersede it; the next write is current.
                    if (writer.SnapshotsWritten == 0) Check.True(await writer.WriteSnapshotAsync(replaced.ExtentId!, ct), "a current snapshot follows");
                    Extent row = (await stack.Db.Extents.ReadByIdAsync(replaced.ExtentId!, ct))!;
                    ExtentHeader header = await stack.Storage.ReadHeaderAsync(row.StorageLocation, ct);
                    Check.Equal(row.Version, header.Version, "the recorded snapshot is the current version");
                    Check.Equal(1000000L + during, header.MemberCount, "every member in the snapshot");
                }
            });
        }

        private static TestCaseDescriptor LagCase()
        {
            return Case("T-DSN-Lag", "Snapshot lag metric", async (stack, root, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
                using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 1))
                {
                    PostgresqlDataTypeEngine engine = stack.CreateEngine(writer);
                    Check.Equal(TimeSpan.Zero, writer.SnapshotLag, "no lag before any change");
                    Stopwatch sinceChange = Stopwatch.StartNew();
                    Check.Equal(":1\r\n", await EngineScript.ExecuteAsync(engine, context, new[] { "HSET", "h", "f", "v" }, ct), "HSET");

                    // The timer is not running yet, so the value stays pending however long this takes.
                    await Task.Delay(300, ct);
                    Check.Equal(1, writer.PendingCount, "pending until the writer runs");
                    TimeSpan pending = writer.SnapshotLag;
                    Check.True(pending >= TimeSpan.FromMilliseconds(250) && pending <= sinceChange.Elapsed, "pending lag grows with time: " + pending);

                    writer.Start();
                    // The writer counts the file just before it takes the mark away and records the lag.
                    Check.True(await TestWait.UntilAsync(() => writer.SnapshotsWritten == 1 && writer.PendingCount == 0 && writer.LastSnapshotLag > TimeSpan.Zero, ct), "written by the background writer");
                    TimeSpan upperBound = sinceChange.Elapsed;
                    Check.Equal(TimeSpan.Zero, writer.SnapshotLag, "no lag once written");
                    Check.True(writer.LastSnapshotLag >= TimeSpan.FromSeconds(1), "written no sooner than the delay: " + writer.LastSnapshotLag);
                    Check.True(writer.LastSnapshotLag <= upperBound, "lag is the mark-to-record time (at most " + upperBound + "): " + writer.LastSnapshotLag);
                    Check.Equal(writer.LastSnapshotLag, writer.MaxSnapshotLag, "one write: the maximum is the last");
                }
            });
        }

        private static TestCaseDescriptor MemoryCase()
        {
            return new TestCaseDescriptor(SuiteId, "T-DSN-Memory", "Snapshot writer absent in Memory mode", async ct =>
            {
                using (MemoryStore store = TestTarget.NewStore())
                {
                    MemoryMetadataDatabaseDriver meta = new MemoryMetadataDatabaseDriver(store);
                    MemoryExtentStorageDriver storage = await TestTarget.NewMemoryStorageAsync(store, ct);
                    Check.True(((IMetadataDatabaseDriver)meta).StructuredValues == null, "the Memory driver has no member tables");
                    bool refused = false;
                    try
                    {
                        using (StructuredSnapshotWriter writer = new StructuredSnapshotWriter(meta, storage, new StorageSettings()))
                        {
                        }
                    }
                    catch (ArgumentException)
                    {
                        refused = true;
                    }
                    Check.True(refused, "a snapshot writer cannot be built over the Memory driver");
                }
            });
        }

        private static TestCaseDescriptor Kill2NCase()
        {
            const string caseId = "T-DSN-Kill2N";
            const string displayName = "Dirty values left by a killed node are picked up by the other, two real nodes";
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }
            return new TestCaseDescriptor(SuiteId, caseId, displayName, async ct =>
            {
                string dbName = await PostgresTestFixture.CreateDatabaseAsync(ct);
                string root = StorageTestHelper.NewRoot();
                try
                {
                    await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct))
                    using (ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node1", ct))
                    using (ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node2", ct))
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(node1, ct);
                        DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));

                        // Node 1 changes three values under a long delay, then dies before writing any of them.
                        StructuredSnapshotWriter writer1 = DurableTestHelper.Writer(node1, 3600);
                        writer1.Start();
                        PostgresqlDataTypeEngine engine1 = node1.CreateEngine(writer1);
                        await EngineScript.ExecuteAsync(engine1, context, new[] { "HSET", "h", "f", "v" }, ct);
                        await EngineScript.ExecuteAsync(engine1, context, new[] { "RPUSH", "l", "a", "b" }, ct);
                        await EngineScript.ExecuteAsync(engine1, context, new[] { "ZADD", "z", "1", "m" }, ct);
                        Check.Equal(3, writer1.PendingCount, "three dirty values on node 1");
                        writer1.Dispose();

                        // Node 2 never saw these changes; its stale pickup finds them.
                        using (StructuredSnapshotWriter writer2 = DurableTestHelper.Writer(node2, 1))
                        {
                            writer2.PickupGrace = TimeSpan.FromMilliseconds(500);
                            await Task.Delay(700, ct);

                            // Staleness is judged on the PostgreSQL clock: pick up until all three are written.
                            int picked = 0;
                            await TestWait.UntilAsync(async () =>
                            {
                                picked += await writer2.PickupStaleAsync(ct);
                                return picked >= 3;
                            }, ct);
                            Check.Equal(3, picked, "node 2 writes all three");
                        }
                        foreach (string key in new[] { "h", "l", "z" })
                        {
                            Extent row = (await node2.Db.Extents.ReadActiveAsync(c.Id, key, ct))!;
                            Check.False(String.IsNullOrEmpty(row.StorageLocation), key + " has a snapshot");
                            ExtentHeader header = await node2.Storage.ReadHeaderAsync(row.StorageLocation, ct);
                            Check.Equal(row.Version, header.Version, key + " snapshot is current");
                        }
                    }
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                    await PostgresTestFixture.DropDatabaseAsync(dbName, ct);
                }
            });
        }

        private static TestCaseDescriptor RebuildCase(string caseId, string displayName, ValueEnvelope value)
        {
            return Case(caseId, displayName, async (stack, root, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                Extent seeded = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "v", value, ct);
                await stack.Db.Extents.UpdateExpiryAsync(c.Id, "v", DateTime.UtcNow.AddDays(3), ExpiryConditionEnum.Always, null, ct);
                using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                {
                    Check.True(await writer.WriteSnapshotAsync(seeded.Id, ct), "snapshot written");
                }
                Extent source = (await stack.Db.Extents.ReadByIdAsync(seeded.Id, ct))!;
                byte[] expected = (await DurableTestHelper.EncodedAsync(stack.Db, seeded.Id, ct))!;

                // A change after the snapshot is not in it: the rebuild restores the value as of the snapshot.
                await DurableTestHelper.SeedAsync(stack.Db, c.Id, "v", Extra(value.ValueType), ct);

                await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                {
                    RehydrationReport report = await new RehydrationService(fresh, stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                    Check.Equal(1L, report.StructuredRestored, "restored: " + String.Join(" | ", report.Drift));
                    Extent restored = (await fresh.Extents.ReadByIdAsync(seeded.Id, ct))!;
                    Check.Equal(value.ValueType, restored.ValueType, "value type");
                    Check.Equal(source.Version, restored.Version, "version as of the snapshot");
                    Check.Equal(source.MemberCount, restored.MemberCount, "member count");
                    Check.Equal(source.MemberBytes, restored.MemberBytes, "member bytes");
                    Check.Equal(source.MemberBytes, restored.SizeBytes, "size follows member bytes");
                    Check.True(restored.ExpiresUtc.HasValue && Math.Abs((restored.ExpiresUtc.Value - source.ExpiresUtc!.Value).TotalSeconds) < 1, "key expiry restored");
                    byte[] actual = (await DurableTestHelper.EncodedAsync(fresh, seeded.Id, ct))!;
                    Check.True(DurableTestHelper.Same(expected, actual), "members identical to the snapshot");
                    SetEnvelope? timedSet = value as SetEnvelope;
                    if (timedSet != null && timedSet.MemberExpiries.Count > 0)
                    {
                        SetEnvelope back = (SetEnvelope)ValueSnapshotCodec.Decode(actual);
                        Check.Equal(timedSet.MemberExpiries.Count, back.MemberExpiries.Count, "member expiries restored");
                        foreach (SetMemberExpiry e in timedSet.MemberExpiries) Check.Equal(e.ExpiresUtc, back.GetExpiry(e.Member) ?? DateTime.MinValue, "member expiry");
                    }
                    Container container = (await fresh.Containers.ReadByIdAsync(c.Id, ct))!;
                    Check.Equal(1L, container.ObjectCount, "object count");
                    Check.Equal(source.MemberBytes, container.TotalBytes, "container bytes");
                }, ct);
            });
        }

        private static ValueEnvelope Extra(ValueTypeEnum type)
        {
            switch (type)
            {
                case ValueTypeEnum.Hash: return DurableTestHelper.Hash("later", "x");
                case ValueTypeEnum.List: return DurableTestHelper.List("later");
                case ValueTypeEnum.Set: return DurableTestHelper.Set("later");
                case ValueTypeEnum.SortedSet: return DurableTestHelper.SortedSet(new string[] { "later" }, new double[] { 9 });
                default:
                    StreamEnvelope s = new StreamEnvelope();
                    s.Entries.Add(new StreamEntry(new StreamId(9000, 0), new byte[][] { DurableTestHelper.B("later"), DurableTestHelper.B("x") }));
                    return s;
            }
        }

        private static HashEnvelope HashWithTtl()
        {
            HashEnvelope h = new HashEnvelope();
            h.Fields.Add(new HashFieldEntry(DurableTestHelper.B("keep"), DurableTestHelper.B("1")));
            h.Fields.Add(new HashFieldEntry(DurableTestHelper.B("ttl"), DurableTestHelper.B("2"), new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
            return h;
        }

        private static SetEnvelope SetWithTtl()
        {
            SetEnvelope s = DurableTestHelper.Set("keep", "ttl", "other");
            s.MemberExpiries.Add(new SetMemberExpiry(DurableTestHelper.B("ttl"), new DateTime(2099, 1, 1, 0, 0, 0, 250, DateTimeKind.Utc)));
            return s;
        }

        private static StreamEnvelope StreamWithGroups()
        {
            StreamEnvelope s = new StreamEnvelope();
            s.Entries.Add(new StreamEntry(new StreamId(1000, 0), new byte[][] { DurableTestHelper.B("f"), DurableTestHelper.B("1") }));
            s.Entries.Add(new StreamEntry(new StreamId(1000, 1), new byte[][] { DurableTestHelper.B("f"), DurableTestHelper.B("2"), DurableTestHelper.B("g"), DurableTestHelper.B("") }));
            s.Entries.Add(new StreamEntry(new StreamId(2000, 0), new byte[][] { DurableTestHelper.B("f"), DurableTestHelper.B("3") }));
            s.LastId = new StreamId(2000, 0);
            s.EntriesAdded = 4;
            s.MaxDeletedId = new StreamId(1500, 0);
            StreamGroupSnapshot g = new StreamGroupSnapshot { Name = DurableTestHelper.B("workers"), LastDeliveredId = new StreamId(1000, 1), EntriesRead = 2 };
            g.Consumers.Add(DurableTestHelper.B("alice"));
            g.Consumers.Add(DurableTestHelper.B("bob"));
            g.PendingEntries.Add(new StreamPendingEntry { Id = new StreamId(1000, 0), Consumer = DurableTestHelper.B("alice"), DeliveredUnixMs = 1700000000000, DeliveryCount = 3 });
            g.PendingEntries.Add(new StreamPendingEntry { Id = new StreamId(1000, 1), Consumer = DurableTestHelper.B("bob"), DeliveredUnixMs = 1700000000500, DeliveryCount = 1 });
            g.Pending = 2;
            s.Groups.Add(g);
            s.Groups.Add(new StreamGroupSnapshot { Name = DurableTestHelper.B("idle"), LastDeliveredId = StreamId.Min, EntriesRead = null });
            return s;
        }

        private static string PathOf(string root, string location)
        {
            return TestStorage.PathOf(root, location);
        }

        #endregion
    }
}
