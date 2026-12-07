namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-DHF cases: hash field expiry on the Durable engine (M8-05). Lazy expiry and its member accounting, and
    /// the expiry sweeper's removal of expired fields under the key lock, with its events.
    /// </summary>
    public static class DurableHashFieldExpirySuite
    {
        private const string SuiteId = "DurableHashFieldExpiry";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Durable hash field expiry (lazy expiry, sweeper)",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.StackCase(SuiteId, "T-DHF-01", "An expired field is absent to reads and counted by HLEN until a command names it, a write meets it, or the sweeper removes it", async (stack, ct) =>
                    {
                        DataTypeContext context = await ContextAsync(stack, ct);
                        using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                        {
                            await ExpectAsync(engine, context, ":4\r\n", ct, "HSET", "h", "a", "1", "b", "2", "c", "3", "d", "4");
                            await ExpireSoonAsync(engine, context, "*3\r\n:1\r\n:1\r\n:1\r\n", ct, "h", "a", "b", "d");
                            await WaitExpiredAsync(engine, context, "h", "a", ct);
                            await ExpectAsync(engine, context, "%1\r\n$1\r\nc\r\n$1\r\n3\r\n", ct, "HGETALL", "h");
                            await ExpectAsync(engine, context, ":4\r\n", ct, "HLEN", "h");

                            // A command that names an expired field removes it, as Redis does.
                            await ExpectAsync(engine, context, "_\r\n", ct, "HGET", "h", "a");
                            await ExpectAsync(engine, context, ":3\r\n", ct, "HLEN", "h");
                            await ExpectAsync(engine, context, ":0\r\n", ct, "HEXISTS", "h", "b");
                            await ExpectAsync(engine, context, ":2\r\n", ct, "HLEN", "h");

                            // Overwriting a removed field replies as new; HDEL counts an expired field it names.
                            await ExpectAsync(engine, context, ":1\r\n", ct, "HSET", "h", "a", "9");
                            await ExpectAsync(engine, context, ":3\r\n", ct, "HLEN", "h");
                            await ExpectAsync(engine, context, "*1\r\n:-1\r\n", ct, "HTTL", "h", "FIELDS", "1", "a");
                            await ExpectAsync(engine, context, ":1\r\n", ct, "HDEL", "h", "d");
                            await ExpectAsync(engine, context, ":2\r\n", ct, "HLEN", "h");
                            await ExpectAsync(engine, context, ":1\r\n", ct, "HINCRBY", "h", "n", "1");
                            await ExpectAsync(engine, context, ":3\r\n", ct, "HLEN", "h");
                        }
                    }),

                    DbTest.StackCase(SuiteId, "T-DHF-02", "The sweeper removes expired fields, records the change once, and publishes Modified hexpired", async (stack, ct) =>
                    {
                        DataTypeContext context = await ContextAsync(stack, ct);
                        using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                        using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { context.Container.Name } }))
                        {
                            await ExpectAsync(engine, context, ":3\r\n", ct, "HSET", "h", "a", "1", "b", "22", "c", "3");
                            await ExpireSoonAsync(engine, context, "*2\r\n:1\r\n:1\r\n", ct, "h", "a", "b");
                            Extent before = (await stack.Db.Extents.ReadActiveAsync(context.Container.Id, "h", ct))!;
                            await WaitExpiredAsync(engine, context, "h", "b", ct);

                            long removed = await stack.Sweeper.SweepHashFieldsAsync(ct);
                            Check.True(removed >= 2, "at least the two expired fields were removed");
                            await ExpectAsync(engine, context, ":1\r\n", ct, "HLEN", "h");
                            Extent after = (await stack.Db.Extents.ReadActiveAsync(context.Container.Id, "h", ct))!;
                            Check.Equal(before.Version + 1, after.Version, "one version step for the sweep");
                            Check.Equal(2L, after.MemberBytes, "member bytes of c=3");
                            Check.Equal(2L, after.SizeBytes, "size follows member bytes");

                            ObjectEvent? evt = await NextMatchingAsync(sub, ObjectEventTypeEnum.Modified, "hexpired");
                            Check.NotNull(evt, "Modified hexpired event");
                            Check.Equal("h", evt!.Key, "event key");
                            Check.Equal(after.Version, evt.Version ?? -1, "event version");

                            await stack.Sweeper.SweepHashFieldsAsync(ct);
                            await ExpectAsync(engine, context, ":1\r\n", ct, "HLEN", "h");
                        }
                    }),

                    DbTest.StackCase(SuiteId, "T-DHF-03", "The sweeper deletes a hash whose last field expired and publishes Deleted named del", async (stack, ct) =>
                    {
                        DataTypeContext context = await ContextAsync(stack, ct);
                        using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                        using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { context.Container.Name } }))
                        {
                            await ExpectAsync(engine, context, ":1\r\n", ct, "HSET", "gone", "a", "1");
                            await ExpireSoonAsync(engine, context, "*1\r\n:1\r\n", ct, "gone", "a");
                            await WaitExpiredAsync(engine, context, "gone", "a", ct);
                            await stack.Sweeper.SweepHashFieldsAsync(ct);

                            Check.True(await stack.Db.Extents.ReadActiveAsync(context.Container.Id, "gone", ct) == null, "the key is gone");
                            ObjectEvent? deleted = await NextMatchingAsync(sub, ObjectEventTypeEnum.Deleted, "del");
                            Check.NotNull(deleted, "Deleted event named del");
                            await ExpectAsync(engine, context, ":0\r\n", ct, "HLEN", "gone");
                        }
                    }),

                    DbTest.StackCase(SuiteId, "T-DHF-04", "The sweeper skips a hash whose key lock is held and removes its fields on a later pass", async (stack, ct) =>
                    {
                        DataTypeContext context = await ContextAsync(stack, ct);
                        PostgresqlMetadataDatabaseDriver pg = DurableTestHelper.Pg(stack.Db);
                        using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                        {
                            await ExpectAsync(engine, context, ":2\r\n", ct, "HSET", "busy", "a", "1", "b", "2");
                            await ExpireSoonAsync(engine, context, "*1\r\n:1\r\n", ct, "busy", "a");
                            await WaitExpiredAsync(engine, context, "busy", "a", ct);

                            await using (NpgsqlConnection conn = await pg.DataSource.OpenConnectionAsync(ct))
                            await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct))
                            {
                                await pg.KeyLocks.AcquireAsync(conn, tx, context.Container.Id, "busy", ct);
                                await stack.Sweeper.SweepHashFieldsAsync(ct);
                                Extent held = (await stack.Db.Extents.ReadActiveAsync(context.Container.Id, "busy", ct))!;
                                Check.Equal(2L, held.MemberCount, "nothing removed while the key is locked");
                                await tx.RollbackAsync(ct);
                            }

                            await stack.Sweeper.SweepHashFieldsAsync(ct);
                            await ExpectAsync(engine, context, ":1\r\n", ct, "HLEN", "busy");
                        }
                    }),

                    DbTest.StackCase(SuiteId, "T-DHF-05", "HSCAN pages a large hash by cursor, returning every live field exactly once", async (stack, ct) =>
                    {
                        DataTypeContext context = await ContextAsync(stack, ct);
                        using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                        {
                            List<string> args = new List<string> { "HSET", "big" };
                            for (int i = 0; i < 600; i++)
                            {
                                args.Add("f" + i.ToString(CultureInfo.InvariantCulture));
                                args.Add("v");
                            }
                            await ExpectAsync(engine, context, ":600\r\n", ct, args.ToArray());

                            HashSet<string> seen = new HashSet<string>();
                            int duplicates = 0;
                            int pages = 0;
                            ulong cursor = 0;
                            do
                            {
                                PepperX.Core.DataTypes.Hashes.HashScanResult page = await engine.HashScanAsync(context, new MemberScanRequest { Key = "big", Cursor = cursor, Count = 25 }, ct);
                                foreach (PepperX.Core.DataTypes.Envelopes.HashFieldEntry e in page.Entries)
                                {
                                    if (!seen.Add(System.Text.Encoding.ASCII.GetString(e.Field))) duplicates++;
                                }
                                cursor = page.NextCursor;
                                pages++;
                            }
                            while (cursor != 0 && pages < 1000);

                            Check.Equal(600, seen.Count, "every field returned");
                            Check.Equal(0, duplicates, "no field returned twice");
                            Check.True(pages > 5, "the scan took several pages");
                        }
                    })
                });
        }

        private static async Task<DataTypeContext> ContextAsync(ServiceStack stack, CancellationToken token)
        {
            ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, token).ConfigureAwait(false);
            DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
            context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            return context;
        }

        private static async Task<ObjectEvent?> NextMatchingAsync(ObjectEventSubscription sub, ObjectEventTypeEnum type, string? command)
        {
            for (int i = 0; i < 50; i++)
            {
                ObjectEvent? evt = await ExpiryTestHelper.NextAsync(sub).ConfigureAwait(false);
                if (evt == null) return null;
                if (evt.EventType == type && (command == null || evt.Command == command)) return evt;
            }
            return null;
        }

        /// <summary>
        /// HPEXPIREAT the fields 300 ms ahead. The command runs with its time frozen at the moment the target was
        /// computed, so a slow call cannot turn the target into a past time (which Redis answers with 2, deleted).
        /// </summary>
        private static async Task ExpireSoonAsync(PostgresqlDataTypeEngine engine, DataTypeContext context, string expected, CancellationToken token, string key, params string[] fields)
        {
            DateTime now = DateTime.UtcNow;
            string at = (new DateTimeOffset(now).ToUnixTimeMilliseconds() + 300).ToString(CultureInfo.InvariantCulture);
            List<string> args = new List<string> { "HPEXPIREAT", key, at, "FIELDS", fields.Length.ToString(CultureInfo.InvariantCulture) };
            args.AddRange(fields);
            context.NowUtc = now;
            try
            {
                await ExpectAsync(engine, context, expected, token, args.ToArray()).ConfigureAwait(false);
            }
            finally
            {
                context.NowUtc = null;
            }
        }

        /// <summary>
        /// Wait until a field has expired on the engine's clock (PostgreSQL's), which the sweeper also uses.
        /// </summary>
        private static async Task WaitExpiredAsync(PostgresqlDataTypeEngine engine, DataTypeContext context, string key, string field, CancellationToken token)
        {
            // HTTL reports -2 for an expired field without removing it (HEXISTS names the field, so it would remove it, as
            // Redis does).
            bool expired = await TestWait.UntilAsync(async () => await EngineScript.ExecuteAsync(engine, context, new[] { "HTTL", key, "FIELDS", "1", field }, token).ConfigureAwait(false) == "*1\r\n:-2\r\n", token).ConfigureAwait(false);
            Check.True(expired, key + " field " + field + " expired");
        }

        private static async Task ExpectAsync(PostgresqlDataTypeEngine engine, DataTypeContext context, string expected, CancellationToken token, params string[] args)
        {
            string actual = await EngineScript.ExecuteAsync(engine, context, args, token).ConfigureAwait(false);
            Check.Equal(expected, actual, String.Join(" ", args));
        }
    }
}
