namespace Test.Shared.Suites
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Storage.Format;
    using Touchstone.Core;

    /// <summary>
    /// T-DSN: structured snapshots (M8-06) and rehydration of version 2 extents (M8-07). Values are seeded
    /// directly through the member-table methods; cases that need engine commands are registered as skipped.
    /// Every case runs on a fresh database and storage root, since pickup and rehydration scan everything.
    /// </summary>
    public static class DurableSnapshotSuite
    {
        private const string SuiteId = "DurableSnapshot";
        private const string NeedsEngine = "Needs the Durable engine (M8-02)";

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
                            writer.Start();
                            await writer.NotifyChangedAsync(h.Id, ct);
                            Check.Equal(1, writer.PendingCount, "marked dirty, not yet written");
                            Check.True(String.IsNullOrEmpty((await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!.StorageLocation), "not written at once");
                            Check.True(await WaitAsync(() => writer.SnapshotsWritten == 1, TimeSpan.FromSeconds(5), ct), "written within the delay plus one tick");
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
                            writer.Start();
                            for (int i = 1; i <= 10; i++)
                            {
                                await DurableTestHelper.SeedAsync(stack.Db, c.Id, "s", DurableTestHelper.Set("m" + i), ct);
                                await writer.NotifyChangedAsync(s.Id, ct);
                            }
                            Check.True(await WaitAsync(() => writer.SnapshotsWritten >= 1, TimeSpan.FromSeconds(6), ct), "written");
                            await Task.Delay(1500, ct);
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

                    Case("T-DSN-14", "A version 1 reader (simulated) would skip version 2 files", async (stack, root, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        ObjectWriteResponse s = await stack.Writes.WriteAsync(c.Name, "s", new MemoryStream(Encoding.UTF8.GetBytes("v")), "text/plain", null, null, null, false, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0)) await writer.WriteSnapshotAsync(h.Id, ct);

                        // v0.1.x rejects any prefix version above 1 as unsupported, so it skips (and reports) every
                        // structured snapshot while still reading strings, which stay at version 1.
                        Check.Equal(1, PrefixVersion(root, (await stack.Db.Extents.ReadByIdAsync(s.ExtentId, ct))!.StorageLocation), "strings stay version 1");
                        Check.Equal(2, PrefixVersion(root, (await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!.StorageLocation), "structured snapshots are version 2");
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
                        file[file.Length - 40] ^= 0xFF;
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
                        await Task.Delay(200, ct);
                        await stack.Sweeper.RunOnceAsync(ct);
                        Check.True(await stack.Db.Extents.ReadByIdAsync(h.Id, ct) == null, "row gone");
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

                    Skipped("T-DSN-Huge", "Snapshot of a 1,000,000-member value does not block commands on that key beyond its read (1)", NeedsEngine),
                    Skipped("T-DSN-Lag", "Snapshot lag metric (1)", NeedsEngine),
                    Skipped("T-DSN-Memory", "Snapshot writer absent in Memory mode (1)", "Needs the Memory metadata driver (other branch)"),
                    Skipped("T-DSN-Kill2N", "Dirty values left by a killed node are picked up by the other, two real nodes (1)", NeedsEngine)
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

        private static TestCaseDescriptor Skipped(string caseId, string displayName, string reason)
        {
            return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: reason);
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
            return Path.Combine(root, location.Replace('/', Path.DirectorySeparatorChar));
        }

        private static int PrefixVersion(string root, string location)
        {
            byte[] prefix = new byte[6];
            using (FileStream fs = File.OpenRead(PathOf(root, location)))
            {
                fs.ReadExactly(prefix, 0, 6);
            }
            return BinaryPrimitives.ReadUInt16LittleEndian(prefix.AsSpan(4, 2));
        }

        private static async Task<bool> WaitAsync(Func<bool> condition, TimeSpan timeout, CancellationToken ct)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                if (condition()) return true;
                await Task.Delay(50, ct);
            }
            return condition();
        }

        #endregion
    }
}
