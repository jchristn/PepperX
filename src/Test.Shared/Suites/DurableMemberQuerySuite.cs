namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// M7-03: the member-table queries (hash, list, set, sorted set, stream) and the change record on the
    /// extents row, exercised directly on the Durable schema.
    /// </summary>
    public static class DurableMemberQuerySuite
    {
        private const string SuiteId = "DurableMemberQuery";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Durable member-table queries",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.Case(SuiteId, "HashFields", "Hash upsert, get, delete, field expiry, purge, counters", async (driver, ct) =>
                    {
                        PostgresqlMetadataDatabaseDriver pg = DurableTestHelper.Pg(driver);
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent h = await DurableTestHelper.SeedAsync(driver, c.Id, "h", DurableTestHelper.Hash("a", "1", "b", "22"), ct);
                        Check.Equal(2L, h.MemberCount, "two fields");
                        Check.Equal(5L, h.MemberBytes, "field plus value bytes");
                        Check.Equal(5L, (await driver.Extents.ReadByIdAsync(h.Id, ct))!.SizeBytes, "size_bytes follows member_bytes");

                        await using (NpgsqlConnection conn = await pg.DataSource.OpenConnectionAsync(ct))
                        await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct))
                        {
                            Check.True(DurableTestHelper.Same(DurableTestHelper.B("22"), (await pg.Hashes.GetAsync(conn, tx, h.Id, DurableTestHelper.B("b"), ct))!), "get");
                            MemberChangeResult over = await pg.Hashes.UpsertAsync(conn, tx, h.Id, DurableTestHelper.B("b"), DurableTestHelper.B("x"), null, ct);
                            Check.True(over.Existed && over.WasLive && over.PreviousBytes == 3, "overwrite reports the prior field");
                            Check.True(await pg.Hashes.SetExpiryAsync(conn, tx, h.Id, DurableTestHelper.B("a"), DateTime.UtcNow.AddSeconds(-1), ct), "expiry set");
                            Check.True(await pg.Hashes.GetAsync(conn, tx, h.Id, DurableTestHelper.B("a"), ct) == null, "expired field invisible");
                            Check.Equal(1L, await pg.Hashes.CountLiveAsync(conn, tx, h.Id, ct), "one live field");
                            Check.Equal(2, (await pg.Hashes.ReadAllAsync(conn, tx, h.Id, true, ct)).Count, "expired row still stored");
                            MemberChangeResult reuse = await pg.Hashes.UpsertAsync(conn, tx, h.Id, DurableTestHelper.B("a"), DurableTestHelper.B("2"), null, ct);
                            Check.True(reuse.Existed && !reuse.WasLive, "writing over an expired field reports it was not live");
                            await pg.Hashes.SetExpiryAsync(conn, tx, h.Id, DurableTestHelper.B("a"), DateTime.UtcNow.AddSeconds(-1), ct);
                            MemberCountResult purged = await pg.Hashes.PurgeExpiredAsync(conn, tx, h.Id, ct);
                            Check.Equal(1L, purged.Count, "one expired field purged");
                            Check.Equal(2L, purged.Bytes, "its bytes");
                            MemberChangeResult del = await pg.Hashes.DeleteAsync(conn, tx, h.Id, DurableTestHelper.B("b"), ct);
                            Check.True(del.Existed && del.WasLive && del.PreviousBytes == 2, "delete reports the field");
                            Check.False((await pg.Hashes.DeleteAsync(conn, tx, h.Id, DurableTestHelper.B("b"), ct)).Existed, "second delete finds nothing");
                            StructuredValueCounters after = await pg.Structured.TouchAsync(conn, tx, h.Id, -2, -5, ct);
                            Check.Equal(h.Version + 1, after.Version, "touch bumps the version");
                            Check.Equal(0L, after.MemberCount, "member count");
                            await tx.CommitAsync(ct);
                        }
                        Check.Equal(0L, (await driver.Containers.ReadByIdAsync(c.Id, ct))!.TotalBytes, "container bytes follow the member deltas");
                    }),

                    DbTest.Case(SuiteId, "ListPositions", "List pushes at both ends, midpoint insert, renumbering keeps order", async (driver, ct) =>
                    {
                        PostgresqlMetadataDatabaseDriver pg = DurableTestHelper.Pg(driver);
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent l = await DurableTestHelper.SeedAsync(driver, c.Id, "l", DurableTestHelper.List("b", "c"), ct);
                        await using (NpgsqlConnection conn = await pg.DataSource.OpenConnectionAsync(ct))
                        await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct))
                        {
                            ListPositionBounds b = await pg.Lists.GetBoundsAsync(conn, tx, l.Id, ct);
                            await pg.Lists.InsertAsync(conn, tx, l.Id, b.Head!.Value - pg.Lists.PositionGap, DurableTestHelper.B("a"), ct);
                            await pg.Lists.InsertAsync(conn, tx, l.Id, b.Tail!.Value + pg.Lists.PositionGap, DurableTestHelper.B("e"), ct);
                            ListItem c1 = (await pg.Lists.GetAtAsync(conn, tx, l.Id, 2, false, ct))!;
                            ListItem e1 = (await pg.Lists.GetNeighborAsync(conn, tx, l.Id, c1.Position, true, ct))!;
                            await pg.Lists.InsertAsync(conn, tx, l.Id, c1.Position + (e1.Position - c1.Position) / 2, DurableTestHelper.B("d"), ct);

                            // Exhaust a gap: keep inserting just after "a" until no integer is left, as LINSERT would.
                            for (int i = 0; i < 25; i++)
                            {
                                ListItem a = (await pg.Lists.GetAtAsync(conn, tx, l.Id, 0, false, ct))!;
                                ListItem next = (await pg.Lists.GetNeighborAsync(conn, tx, l.Id, a.Position, true, ct))!;
                                if (next.Position - a.Position < 2) await pg.Lists.RenumberAsync(conn, tx, l.Id, ct);
                                a = (await pg.Lists.GetAtAsync(conn, tx, l.Id, 0, false, ct))!;
                                next = (await pg.Lists.GetNeighborAsync(conn, tx, l.Id, a.Position, true, ct))!;
                                await pg.Lists.InsertAsync(conn, tx, l.Id, a.Position + (next.Position - a.Position) / 2, DurableTestHelper.B("m" + (24 - i).ToString("D2")), ct);
                            }
                            ListPositionBounds renumbered = await pg.Lists.RenumberAsync(conn, tx, l.Id, ct);
                            List<byte[]> all = await pg.Lists.ReadAllAsync(conn, tx, l.Id, ct);
                            List<string> text = new List<string>();
                            foreach (byte[] v in all) text.Add(System.Text.Encoding.UTF8.GetString(v));
                            List<string> expected = new List<string> { "a" };
                            for (int i = 0; i < 25; i++) expected.Add("m" + i.ToString("D2"));
                            expected.AddRange(new string[] { "b", "c", "d", "e" });
                            Check.Equal(String.Join(",", expected), String.Join(",", text), "order preserved through renumbering");
                            Check.Equal(30L, renumbered.Count, "count");
                            Check.Equal(pg.Lists.PositionGap * 29, renumbered.Tail!.Value - renumbered.Head!.Value, "even gaps");
                            List<ListItem> tail = await pg.Lists.RangeAsync(conn, tx, l.Id, 0, 2, true, ct);
                            Check.Equal("e", System.Text.Encoding.UTF8.GetString(tail[0].Value), "range from the tail");
                            Check.Equal(1L, await pg.Lists.SetValueAsync(conn, tx, l.Id, tail[0].Position, DurableTestHelper.B("E!"), ct) ?? -1, "set returns prior bytes");
                            Check.Equal("E!", System.Text.Encoding.UTF8.GetString((await pg.Lists.DeleteAtAsync(conn, tx, l.Id, tail[0].Position, ct))!), "delete returns the element");
                            await tx.RollbackAsync(ct);
                        }
                    }),

                    DbTest.Case(SuiteId, "SetMembers", "Set add, contains, remove, binary members", async (driver, ct) =>
                    {
                        PostgresqlMetadataDatabaseDriver pg = DurableTestHelper.Pg(driver);
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent s = await DurableTestHelper.CreateEmptyAsync(driver, c.Id, "s", ValueTypeEnum.Set, ct);
                        byte[] binary = new byte[] { 0, 255, 1, 0 };
                        await using (NpgsqlConnection conn = await pg.DataSource.OpenConnectionAsync(ct))
                        {
                            Check.True(await pg.Sets.AddAsync(conn, null, s.Id, binary, ct), "added");
                            Check.False(await pg.Sets.AddAsync(conn, null, s.Id, binary, ct), "duplicate not added");
                            Check.True(await pg.Sets.AddAsync(conn, null, s.Id, new byte[0], ct), "empty member");
                            Check.True(await pg.Sets.ContainsAsync(conn, null, s.Id, binary, ct), "contains");
                            Check.Equal(2L, await pg.Sets.CountAsync(conn, null, s.Id, ct), "count");
                            Check.True(await pg.Sets.RemoveAsync(conn, null, s.Id, binary, ct), "removed");
                            Check.False(await pg.Sets.ContainsAsync(conn, null, s.Id, binary, ct), "gone");
                        }
                    }),

                    DbTest.Case(SuiteId, "SortedSetRanks", "Sorted-set rank with ties orders members bytewise", async (driver, ct) =>
                    {
                        PostgresqlMetadataDatabaseDriver pg = DurableTestHelper.Pg(driver);
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent z = await DurableTestHelper.SeedAsync(driver, c.Id, "z",
                            DurableTestHelper.SortedSet(new string[] { "b", "a", "c", "B", "low", "inf" }, new double[] { 1, 1, 1, 1, -5, Double.PositiveInfinity }), ct);
                        await using (NpgsqlConnection conn = await pg.DataSource.OpenConnectionAsync(ct))
                        {
                            Check.Equal(0L, await pg.SortedSets.RankAsync(conn, null, z.Id, DurableTestHelper.B("low"), false, ct) ?? -1, "lowest score first");
                            Check.Equal(1L, await pg.SortedSets.RankAsync(conn, null, z.Id, DurableTestHelper.B("B"), false, ct) ?? -1, "uppercase sorts before lowercase in a tie");
                            Check.Equal(2L, await pg.SortedSets.RankAsync(conn, null, z.Id, DurableTestHelper.B("a"), false, ct) ?? -1, "a");
                            Check.Equal(4L, await pg.SortedSets.RankAsync(conn, null, z.Id, DurableTestHelper.B("c"), false, ct) ?? -1, "c");
                            Check.Equal(0L, await pg.SortedSets.RankAsync(conn, null, z.Id, DurableTestHelper.B("inf"), true, ct) ?? -1, "reverse rank");
                            Check.True(await pg.SortedSets.RankAsync(conn, null, z.Id, DurableTestHelper.B("zz"), false, ct) == null, "absent member has no rank");
                            List<SortedSetEntry> top = await pg.SortedSets.RangeByRankAsync(conn, null, z.Id, 0, 2, true, ct);
                            Check.Equal("inf,c", System.Text.Encoding.UTF8.GetString(top[0].Member) + "," + System.Text.Encoding.UTF8.GetString(top[1].Member), "reverse range");
                            Check.Equal(1.0, await pg.SortedSets.UpsertAsync(conn, null, z.Id, DurableTestHelper.B("a"), 10, ct) ?? -1, "rescore returns the prior score");
                            Check.Equal(10.0, await pg.SortedSets.RemoveAsync(conn, null, z.Id, DurableTestHelper.B("a"), ct) ?? -1, "remove returns the score");
                        }
                    }),

                    DbTest.Case(SuiteId, "StreamIds", "Stream ids above 2^63 keep Redis order; groups, consumers, pending", async (driver, ct) =>
                    {
                        PostgresqlMetadataDatabaseDriver pg = DurableTestHelper.Pg(driver);
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        StreamEnvelope x = new StreamEnvelope();
                        x.Entries.Add(new StreamEntry(new StreamId(5, 0), new byte[][] { DurableTestHelper.B("f"), DurableTestHelper.B("1") }));
                        x.Entries.Add(new StreamEntry(new StreamId(5, UInt64.MaxValue), new byte[][] { DurableTestHelper.B("f"), DurableTestHelper.B("2") }));
                        x.Entries.Add(new StreamEntry(new StreamId(UInt64.MaxValue - 1, 0), new byte[][] { DurableTestHelper.B("f"), DurableTestHelper.B("3") }));
                        Extent s = await DurableTestHelper.SeedAsync(driver, c.Id, "x", x, ct);
                        await using (NpgsqlConnection conn = await pg.DataSource.OpenConnectionAsync(ct))
                        {
                            List<StreamEntry> asc = await pg.Streams.RangeAsync(conn, null, s.Id, StreamId.Min, StreamId.Max, null, false, ct);
                            Check.Equal(3, asc.Count, "three entries");
                            Check.True(asc[0].Id < asc[1].Id && asc[1].Id < asc[2].Id, "ascending order across the sign bit");
                            List<StreamEntry> desc = await pg.Streams.RangeAsync(conn, null, s.Id, new StreamId(5, 1), StreamId.Max, 1, true, ct);
                            Check.Equal(new StreamId(UInt64.MaxValue - 1, 0), desc[0].Id, "descending with a limit");
                            StreamMeta meta = (await pg.Streams.GetMetaAsync(conn, null, s.Id, ct))!;
                            Check.Equal(new StreamId(UInt64.MaxValue - 1, 0), meta.LastId, "last id");

                            byte[] g = DurableTestHelper.B("g1");
                            byte[] alice = DurableTestHelper.B("alice");
                            await pg.Streams.UpsertGroupAsync(conn, null, s.Id, g, new StreamId(5, 0), 1, ct);
                            await pg.Streams.UpsertConsumerAsync(conn, null, s.Id, g, alice, DateTime.UtcNow, DateTime.UtcNow, ct);
                            await pg.Streams.UpsertPendingAsync(conn, null, s.Id, g, new StreamPendingEntry { Id = new StreamId(5, 0), Consumer = alice, DeliveredUnixMs = 1000, DeliveryCount = 1 }, ct);
                            List<StreamGroupSnapshot> groups = await pg.Streams.ReadGroupsAsync(conn, null, s.Id, ct);
                            Check.Equal(1, groups.Count, "one group");
                            Check.Equal(1L, groups[0].Pending, "one pending");
                            Check.True(await pg.Streams.DeleteConsumerAsync(conn, null, s.Id, g, alice, ct), "consumer deleted");
                            Check.Equal(0, (await pg.Streams.ReadPendingAsync(conn, null, s.Id, g, ct)).Count, "its pending entries cascade");
                            Check.Equal(18L, await pg.Streams.DeleteEntryAsync(conn, null, s.Id, new StreamId(5, 0), ct) ?? -1, "delete returns entry bytes");
                            Check.True(await pg.Streams.DeleteGroupAsync(conn, null, s.Id, g, ct), "group deleted");
                        }
                    }),

                    DbTest.Case(SuiteId, "PurgeCascades", "Purging the extents row removes every member row", async (driver, ct) =>
                    {
                        Container c = await DbTest.NewContainerAsync(driver, ct);
                        Extent h = await DurableTestHelper.SeedAsync(driver, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        Extent z = await DurableTestHelper.SeedAsync(driver, c.Id, "z", DurableTestHelper.SortedSet(new string[] { "m" }, new double[] { 1 }), ct);
                        await driver.Extents.MarkDeletingAsync(c.Id, "h", ct);
                        await driver.Extents.PurgeAsync(h.Id, ct);
                        await driver.Extents.MarkDeletingAsync(c.Id, "z", ct);
                        await driver.Extents.PurgeAsync(z.Id, ct);
                        Check.Equal(0L, (long)(await DurableTestHelper.ScalarAsync(driver, "SELECT count(*) FROM hash_fields WHERE extent_id = @p0;", ct, h.Id))!, "hash rows gone");
                        Check.Equal(0L, (long)(await DurableTestHelper.ScalarAsync(driver, "SELECT count(*) FROM zset_members WHERE extent_id = @p0;", ct, z.Id))!, "zset rows gone");
                        Container after = (await driver.Containers.ReadByIdAsync(c.Id, ct))!;
                        Check.Equal(0L, after.ObjectCount, "object count back to zero");
                        Check.Equal(0L, after.TotalBytes, "bytes back to zero");
                    })
                });
        }
    }
}
