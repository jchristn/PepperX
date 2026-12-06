namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Seeds structured values in Durable mode the way the engine will write them (one transaction, the key
    /// lock, member rows, then one change record on the extents row), so the snapshot writer, rehydration, and
    /// janitor can be tested before the engine exists.
    /// </summary>
    public static class DurableTestHelper
    {
        /// <summary>
        /// The PostgreSQL driver behind a test driver.
        /// </summary>
        /// <param name="driver">Driver.</param>
        /// <returns>The PostgreSQL driver.</returns>
        public static PostgresqlMetadataDatabaseDriver Pg(IMetadataDatabaseDriver driver)
        {
            return (PostgresqlMetadataDatabaseDriver)driver;
        }

        /// <summary>
        /// UTF-8 bytes of a string.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <returns>Bytes.</returns>
        public static byte[] B(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        /// <summary>
        /// Create an empty structured value row (no members) inside a transaction of its own.
        /// </summary>
        /// <param name="driver">Driver.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="key">Key.</param>
        /// <param name="type">Value type.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created row.</returns>
        public static async Task<Extent> CreateEmptyAsync(IMetadataDatabaseDriver driver, string containerId, string key, ValueTypeEnum type, CancellationToken token)
        {
            PostgresqlMetadataDatabaseDriver pg = Pg(driver);
            await using (NpgsqlConnection conn = await pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await pg.KeyLocks.AcquireAsync(conn, tx, containerId, key, token).ConfigureAwait(false);
                Extent extent = await pg.Structured.CreateAsync(conn, tx, new Extent { ContainerId = containerId, Key = key, ValueType = type, Sha256 = String.Empty }, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return extent;
            }
        }

        /// <summary>
        /// Create (or extend) a structured value with the members of an envelope, member by member, under the
        /// key lock in one transaction, then record the change once.
        /// </summary>
        /// <param name="driver">Driver.</param>
        /// <param name="containerId">Container id.</param>
        /// <param name="key">Key.</param>
        /// <param name="value">Members to add.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value's row after the change.</returns>
        public static async Task<Extent> SeedAsync(IMetadataDatabaseDriver driver, string containerId, string key, ValueEnvelope value, CancellationToken token)
        {
            PostgresqlMetadataDatabaseDriver pg = Pg(driver);
            await using (NpgsqlConnection conn = await pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await pg.KeyLocks.AcquireAsync(conn, tx, containerId, key, token).ConfigureAwait(false);
                Extent? extent = await pg.Structured.ReadActiveForUpdateAsync(conn, tx, containerId, key, token).ConfigureAwait(false);
                if (extent == null)
                {
                    extent = await pg.Structured.CreateAsync(conn, tx, new Extent { ContainerId = containerId, Key = key, ValueType = value.ValueType, Sha256 = String.Empty }, token).ConfigureAwait(false);
                }

                long count = 0;
                long bytes = 0;
                switch (value)
                {
                    case HashEnvelope h:
                        foreach (HashFieldEntry f in h.Fields)
                        {
                            MemberChangeResult r = await pg.Hashes.UpsertAsync(conn, tx, extent.Id, f.Field, f.Value, f.ExpiresUtc, token).ConfigureAwait(false);
                            if (!r.Existed) count++;
                            bytes += PostgresqlMemberBytes.HashField(f.Field, f.Value) - r.PreviousBytes;
                        }
                        break;
                    case ListEnvelope l:
                        ListPositionBounds bounds = await pg.Lists.GetBoundsAsync(conn, tx, extent.Id, token).ConfigureAwait(false);
                        long position = bounds.Tail.HasValue ? bounds.Tail.Value + pg.Lists.PositionGap : 0;
                        foreach (byte[] e in l.Elements)
                        {
                            await pg.Lists.InsertAsync(conn, tx, extent.Id, position, e, token).ConfigureAwait(false);
                            position += pg.Lists.PositionGap;
                            count++;
                            bytes += PostgresqlMemberBytes.ListElement(e);
                        }
                        break;
                    case SetEnvelope s:
                        foreach (byte[] m in s.Members)
                        {
                            if (await pg.Sets.AddAsync(conn, tx, extent.Id, m, token).ConfigureAwait(false))
                            {
                                count++;
                                bytes += PostgresqlMemberBytes.SetMember(m);
                            }
                        }
                        break;
                    case SortedSetEnvelope z:
                        foreach (SortedSetEntry e in z.Entries)
                        {
                            double? prior = await pg.SortedSets.UpsertAsync(conn, tx, extent.Id, e.Member, e.Score, token).ConfigureAwait(false);
                            if (!prior.HasValue)
                            {
                                count++;
                                bytes += PostgresqlMemberBytes.SortedSetMember(e.Member);
                            }
                        }
                        break;
                    case StreamEnvelope x:
                        StreamMeta meta = await pg.Streams.GetMetaAsync(conn, tx, extent.Id, token).ConfigureAwait(false) ?? new StreamMeta();
                        foreach (StreamEntry e in x.Entries)
                        {
                            bytes += await pg.Streams.AddEntryAsync(conn, tx, extent.Id, e, token).ConfigureAwait(false);
                            count++;
                            meta.EntriesAdded++;
                            if (e.Id > meta.LastId) meta.LastId = e.Id;
                        }
                        if (x.EntriesAdded > meta.EntriesAdded) meta.EntriesAdded = x.EntriesAdded;
                        if (x.LastId > meta.LastId) meta.LastId = x.LastId;
                        if (x.MaxDeletedId > meta.MaxDeletedId) meta.MaxDeletedId = x.MaxDeletedId;
                        await pg.Streams.UpsertMetaAsync(conn, tx, extent.Id, meta, token).ConfigureAwait(false);
                        foreach (StreamGroupSnapshot g in x.Groups)
                        {
                            await pg.Streams.UpsertGroupAsync(conn, tx, extent.Id, g.Name, g.LastDeliveredId, g.EntriesRead, token).ConfigureAwait(false);
                            foreach (byte[] c in g.Consumers) await pg.Streams.UpsertConsumerAsync(conn, tx, extent.Id, g.Name, c, DateTime.UtcNow, null, token).ConfigureAwait(false);
                            foreach (StreamPendingEntry p in g.PendingEntries) await pg.Streams.UpsertPendingAsync(conn, tx, extent.Id, g.Name, p, token).ConfigureAwait(false);
                        }
                        break;
                    default:
                        throw new NotSupportedException(value.ValueType.ToString());
                }

                StructuredValueCounters counters = await pg.Structured.TouchAsync(conn, tx, extent.Id, count, bytes, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                extent.Version = counters.Version;
                extent.MemberCount = counters.MemberCount;
                extent.MemberBytes = counters.MemberBytes;
                return extent;
            }
        }

        /// <summary>
        /// A hash envelope from alternating field and value strings.
        /// </summary>
        /// <param name="pairs">Field, value, field, value, ...</param>
        /// <returns>Envelope.</returns>
        public static HashEnvelope Hash(params string[] pairs)
        {
            HashEnvelope h = new HashEnvelope();
            for (int i = 0; i + 1 < pairs.Length; i += 2) h.Fields.Add(new HashFieldEntry(B(pairs[i]), B(pairs[i + 1])));
            return h;
        }

        /// <summary>
        /// A list envelope.
        /// </summary>
        /// <param name="elements">Elements, head first.</param>
        /// <returns>Envelope.</returns>
        public static ListEnvelope List(params string[] elements)
        {
            ListEnvelope l = new ListEnvelope();
            foreach (string e in elements) l.Elements.Add(B(e));
            return l;
        }

        /// <summary>
        /// A set envelope.
        /// </summary>
        /// <param name="members">Members.</param>
        /// <returns>Envelope.</returns>
        public static SetEnvelope Set(params string[] members)
        {
            SetEnvelope s = new SetEnvelope();
            foreach (string m in members) s.Members.Add(B(m));
            return s;
        }

        /// <summary>
        /// A sorted-set envelope from members and scores.
        /// </summary>
        /// <param name="members">Members.</param>
        /// <param name="scores">Scores, one per member.</param>
        /// <returns>Envelope.</returns>
        public static SortedSetEnvelope SortedSet(string[] members, double[] scores)
        {
            SortedSetEnvelope z = new SortedSetEnvelope();
            for (int i = 0; i < members.Length; i++) z.Entries.Add(new SortedSetEntry(B(members[i]), scores[i]));
            return z;
        }

        /// <summary>
        /// Compare two byte arrays.
        /// </summary>
        /// <param name="a">First.</param>
        /// <param name="b">Second.</param>
        /// <returns>True when equal.</returns>
        public static bool Same(byte[] a, byte[] b)
        {
            return a.AsSpan().SequenceEqual(b);
        }

        /// <summary>
        /// Run a statement against a test database and return the scalar result.
        /// </summary>
        /// <param name="driver">Driver.</param>
        /// <param name="sql">SQL text with parameters <c>@p0</c>, <c>@p1</c>, ...</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="args">Parameter values.</param>
        /// <returns>Scalar result.</returns>
        public static async Task<object?> ScalarAsync(IMetadataDatabaseDriver driver, string sql, CancellationToken token, params object[] args)
        {
            await using (NpgsqlCommand cmd = Pg(driver).DataSource.CreateCommand(sql))
            {
                for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("p" + i, args[i]);
                return await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Run a statement against a test database.
        /// </summary>
        /// <param name="driver">Driver.</param>
        /// <param name="sql">SQL text with parameters <c>@p0</c>, <c>@p1</c>, ...</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="args">Parameter values.</param>
        /// <returns>Rows affected.</returns>
        public static async Task<int> ExecAsync(IMetadataDatabaseDriver driver, string sql, CancellationToken token, params object[] args)
        {
            await using (NpgsqlCommand cmd = Pg(driver).DataSource.CreateCommand(sql))
            {
                for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("p" + i, args[i]);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Lock ids of a list of keys, for tests.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        /// <param name="keys">Keys.</param>
        /// <returns>Lock ids in acquisition order.</returns>
        public static long[] LockIds(string containerId, List<string> keys)
        {
            return KeyLockOrder.LockIds(containerId, keys);
        }
    }
}
