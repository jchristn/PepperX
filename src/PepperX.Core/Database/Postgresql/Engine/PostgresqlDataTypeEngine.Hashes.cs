namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Hash operations of the Durable engine. Fields are rows of <c>hash_fields</c>; a field whose expiry is at or
    /// before the command clock is absent to every command (lazy expiry) until a command that names it, a write
    /// that meets it, or the expiry sweeper removes it. Commands that name a field remove it and notify as Redis
    /// 8.12.1 does (<see cref="HashExpireNamedAsync"/>); whole-hash reads leave expired rows in place and notify
    /// nothing.
    /// <para>
    /// Accounting: the value's <c>member_count</c> and <c>member_bytes</c> count every stored row, expired or
    /// not, so <c>HLEN</c> may count expired fields not yet swept, as Redis's does. A write that meets an expired
    /// row reuses it and leaves the count unchanged; <c>HSET</c> does not count it as new, as Redis 8.12.1 does
    /// (<c>HSETNX</c> removes it first and so counts it); a delete of an expired row (by a write or by the
    /// sweeper) decrements it. A value whose count reaches 0 is deleted.
    /// </para>
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Members

        /// <summary>
        /// Redis's <c>hash-max-listpack-entries</c> default (512 in Redis 8): a hash this small and without the
        /// sticky <c>hashtable</c> hint is scanned in one page, as Redis returns a listpack-encoded hash whole.
        /// </summary>
        private static readonly long _HashSmallScanEntries = 512;

        /// <summary>
        /// Redis's <c>hash-max-listpack-value</c> default: a longer field or value converts a hash to a hashtable.
        /// </summary>
        private static readonly int _HashListpackValue = 64;

        #endregion

        #region Public-Methods-Hashes

        /// <inheritdoc/>
        public Task<CountResult> HashSetAsync(DataTypeContext context, HashSetRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                List<HashFieldEntry> wanted = HashLastWins(request.Fields);
                Dictionary<byte[], HashFieldEntry> rows = extent == null
                    ? new Dictionary<byte[], HashFieldEntry>(ByteOrder.Instance)
                    : await s.Pg.Hashes.ReadRowsAsync(s.Connection, s.Transaction, extent.Id, HashFieldsOf(wanted), token).ConfigureAwait(false);

                if (request.OnlyIfNew)
                {
                    extent = await HashExpireNamedAsync(s, context.Container, extent, rows, HashFieldsOf(wanted), token).ConfigureAwait(false);
                    List<HashFieldEntry> fresh = new List<HashFieldEntry>();
                    foreach (HashFieldEntry e in wanted)
                    {
                        HashFieldEntry? row;
                        if (rows.TryGetValue(e.Field, out row) && HashIsLive(s, row)) continue;
                        fresh.Add(e);
                    }
                    wanted = fresh;
                }
                if (wanted.Count == 0) return new CountResult { Count = 0 };

                if (extent == null) extent = await s.CreateAsync(context.Container, request.Key, ValueTypeEnum.Hash, null, true, token).ConfigureAwait(false);
                long added = await HashWriteFieldsAsync(s, context.Container, extent, wanted, rows, "hset", token).ConfigureAwait(false);
                return new CountResult { Count = added };
            }, token);
        }

        /// <inheritdoc/>
        public Task<HashValuesResult> HashGetAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                HashValuesResult result = new HashValuesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                Dictionary<byte[], HashFieldEntry> rows = extent == null
                    ? new Dictionary<byte[], HashFieldEntry>(ByteOrder.Instance)
                    : await s.Pg.Hashes.ReadRowsAsync(s.Connection, s.Transaction, extent.Id, request.Fields, token).ConfigureAwait(false);
                foreach (byte[] field in request.Fields) result.Values.Add(HashLiveValue(s, rows, field));
                await HashExpireNamedAsync(s, context.Container, extent, rows, request.Fields, token).ConfigureAwait(false);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<HashEntriesResult> HashGetAllAsync(DataTypeContext context, HashGetAllRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                HashEntriesResult result = new HashEntriesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                if (extent == null) return result;
                result.Entries = await s.Pg.Hashes.ReadLiveAtAsync(s.Connection, s.Transaction, extent.Id, s.Now, request.IncludeValues, token).ConfigureAwait(false);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> HashDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                if (extent == null) return new CountResult { Count = 0 };
                Dictionary<byte[], HashFieldEntry> rows = await s.Pg.Hashes.ReadRowsAsync(s.Connection, s.Transaction, extent.Id, request.Fields, token).ConfigureAwait(false);
                // Redis deletes a named expired field as an ordinary one: counted in the reply and notified as hdel.
                long deleted = await HashDeleteRowsAsync(s, context.Container, extent, new List<HashFieldEntry>(rows.Values), "hdel", token, true).ConfigureAwait(false);
                return new CountResult { Count = deleted };
            }, token);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> HashExistsAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                byte[]? value = await HashReadLiveValueAsync(s, context, request.Key, request.Field, token).ConfigureAwait(false);
                return new BooleanResult { Value = value != null };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> HashLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                return new CountResult { Count = extent == null ? 0 : Math.Max(0, extent.MemberCount) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> HashStringLengthAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                byte[]? value = await HashReadLiveValueAsync(s, context, request.Key, request.Field, token).ConfigureAwait(false);
                return new CountResult { Count = value == null ? 0 : value.Length };
            }, token);
        }

        /// <inheritdoc/>
        public Task<HashIncrementResult> HashIncrementAsync(DataTypeContext context, HashIncrementRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                HashFieldEntry? row = await HashReadRowAsync(s, extent, request.Field, token).ConfigureAwait(false);
                if (row != null && !HashIsLive(s, row))
                {
                    extent = await HashExpireNamedAsync(s, context.Container, extent, HashRowMap(row), new byte[][] { request.Field }, token).ConfigureAwait(false);
                    row = null;
                }
                bool live = row != null;
                long current = 0;
                if (live && !CommandArguments.TryParseLong(row!.Value, out current)) throw new CommandException(RedisErrors.HashValueNotInteger);
                if ((request.Delta < 0 && current < 0 && request.Delta < Int64.MinValue - current)
                    || (request.Delta > 0 && current > 0 && request.Delta > Int64.MaxValue - current))
                {
                    throw new CommandException(RedisErrors.IncrementOverflow);
                }

                long next = current + request.Delta;
                byte[] text = Encoding.ASCII.GetBytes(next.ToString(CultureInfo.InvariantCulture));
                await HashStoreIncrementAsync(s, context, request.Key, extent, row, live, request.Field, text, "hincrby", token).ConfigureAwait(false);
                return new HashIncrementResult { Value = next };
            }, token);
        }

        /// <inheritdoc/>
        public Task<HashIncrementFloatResult> HashIncrementFloatAsync(DataTypeContext context, HashIncrementFloatRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                HashFieldEntry? row = await HashReadRowAsync(s, extent, request.Field, token).ConfigureAwait(false);
                if (row != null && !HashIsLive(s, row))
                {
                    extent = await HashExpireNamedAsync(s, context.Container, extent, HashRowMap(row), new byte[][] { request.Field }, token).ConfigureAwait(false);
                    row = null;
                }
                bool live = row != null;
                double current = 0;
                if (live && !RedisDouble.TryParseStrict(row!.Value, out current)) throw new CommandException(RedisErrors.HashValueNotFloat);

                string formatted = HashFormatFloatSum(live ? row!.Value : null, current, request.Delta, out double next);
                byte[] text = Encoding.ASCII.GetBytes(formatted);
                await HashStoreIncrementAsync(s, context, request.Key, extent, row, live, request.Field, text, "hincrbyfloat", token).ConfigureAwait(false);
                return new HashIncrementFloatResult { Value = next, Text = text };
            }, token);
        }

        /// <inheritdoc/>
        public Task<HashEntriesResult> HashRandomFieldAsync(DataTypeContext context, HashRandomFieldRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                HashEntriesResult result = new HashEntriesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                if (extent != null) extent = await s.ExpireHashFieldsAsync(context.Container, extent, token).ConfigureAwait(false);
                if (extent == null) return result;
                long count = request.Count ?? 1;
                if (count == 0) return result;

                if (count > 0)
                {
                    result.Entries = await s.Pg.Hashes.RandomLiveAtAsync(s.Connection, s.Transaction, extent.Id, s.Now, count, token).ConfigureAwait(false);
                    return result;
                }

                if (count < -(long)Int32.MaxValue) throw new CommandException(RedisErrors.NotInteger);
                List<HashFieldEntry> all = await s.Pg.Hashes.ReadLiveAtAsync(s.Connection, s.Transaction, extent.Id, s.Now, true, token).ConfigureAwait(false);
                if (all.Count == 0) return result;
                int wanted = (int)(-count);
                List<HashFieldEntry> picks = new List<HashFieldEntry>(Math.Min(wanted, 1 << 20));
                for (int i = 0; i < wanted; i++) picks.Add(all[Random.Shared.Next(all.Count)]);
                result.Entries = picks;
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<HashScanResult> HashScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                HashScanResult result = new HashScanResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                if (extent == null) return result;

                List<HashFieldEntry> page;
                if (extent.MemberCount <= _HashSmallScanEntries && !String.Equals(extent.EncodingHint, ValueEncodingHints.Hashtable, StringComparison.Ordinal))
                {
                    // A listpack-encoded hash comes back whole whatever the cursor, as in Redis.
                    page = await s.Pg.Hashes.ReadLiveAtAsync(s.Connection, s.Transaction, extent.Id, s.Now, true, token).ConfigureAwait(false);
                    result.NextCursor = 0;
                }
                else if (request.Cursor > UInt32.MaxValue)
                {
                    page = new List<HashFieldEntry>();
                    result.NextCursor = 0;
                }
                else
                {
                    int limit = (int)Math.Min(Math.Max(request.Count, 1), 100000);
                    HashScanPage scanned = await s.Pg.Hashes.ScanAsync(s.Connection, s.Transaction, extent.Id, s.Now, (long)request.Cursor, limit, token).ConfigureAwait(false);
                    page = scanned.Entries;
                    result.NextCursor = scanned.NextHash > UInt32.MaxValue ? 0 : (ulong)scanned.NextHash;
                }

                foreach (HashFieldEntry e in page)
                {
                    if (request.Pattern != null && !GlobPattern.IsMatch(request.Pattern, e.Field)) continue;
                    result.Entries.Add(e);
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<HashValuesResult> HashGetDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                HashValuesResult result = new HashValuesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                extent = await HashExpireNamedOnceAsync(s, context.Container, extent, request.Fields, token).ConfigureAwait(false);
                if (extent == null)
                {
                    foreach (byte[] f in request.Fields) result.Values.Add(null);
                    return result;
                }

                Dictionary<byte[], HashFieldEntry> rows = await s.Pg.Hashes.ReadRowsAsync(s.Connection, s.Transaction, extent.Id, request.Fields, token).ConfigureAwait(false);
                HashSet<byte[]> seen = new HashSet<byte[]>(ByteOrder.Instance);
                foreach (byte[] field in request.Fields)
                {
                    // A field named twice is returned once; it is gone by its second mention, as in Redis.
                    result.Values.Add(seen.Add(field) ? HashLiveValue(s, rows, field) : null);
                }
                await HashDeleteRowsAsync(s, context.Container, extent, new List<HashFieldEntry>(rows.Values), "hdel", token).ConfigureAwait(false);
                return result;
            }, token);
        }

        #endregion

        #region Private-Methods-Hashes

        /// <summary>
        /// Whether a stored field is live at the command clock.
        /// </summary>
        private static bool HashIsLive(PostgresqlEngineSession s, HashFieldEntry row)
        {
            return !row.ExpiresUtc.HasValue || row.ExpiresUtc.Value > s.Now;
        }

        private static byte[]? HashLiveValue(PostgresqlEngineSession s, Dictionary<byte[], HashFieldEntry> rows, byte[] field)
        {
            HashFieldEntry? row;
            if (!rows.TryGetValue(field, out row) || !HashIsLive(s, row)) return null;
            return row.Value;
        }

        private static List<byte[]> HashFieldsOf(List<HashFieldEntry> entries)
        {
            List<byte[]> fields = new List<byte[]>(entries.Count);
            foreach (HashFieldEntry e in entries) fields.Add(e.Field);
            return fields;
        }

        /// <summary>
        /// Distinct entries in first-mention order, each holding the value of its last mention (Redis applies
        /// <c>HSET</c> pairs in order).
        /// </summary>
        private static List<HashFieldEntry> HashLastWins(List<HashFieldEntry> entries)
        {
            Dictionary<byte[], int> index = new Dictionary<byte[], int>(ByteOrder.Instance);
            List<HashFieldEntry> result = new List<HashFieldEntry>(entries.Count);
            foreach (HashFieldEntry e in entries)
            {
                int at;
                if (index.TryGetValue(e.Field, out at))
                {
                    result[at] = e;
                }
                else
                {
                    index[e.Field] = result.Count;
                    result.Add(e);
                }
            }
            return result;
        }

        private static async Task<HashFieldEntry?> HashReadRowAsync(PostgresqlEngineSession s, Extent? extent, byte[] field, CancellationToken token)
        {
            if (extent == null) return null;
            Dictionary<byte[], HashFieldEntry> rows = await s.Pg.Hashes.ReadRowsAsync(s.Connection, s.Transaction, extent.Id, new List<byte[]> { field }, token).ConfigureAwait(false);
            HashFieldEntry? row;
            return rows.TryGetValue(field, out row) ? row : null;
        }

        private static async Task<byte[]?> HashReadLiveValueAsync(PostgresqlEngineSession s, DataTypeContext context, string key, byte[] field, CancellationToken token)
        {
            Extent? extent = await s.GetTypedAsync(context.Container, key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
            HashFieldEntry? row = await HashReadRowAsync(s, extent, field, token).ConfigureAwait(false);
            if (row == null) return null;
            if (HashIsLive(s, row)) return row.Value;
            await HashExpireNamedAsync(s, context.Container, extent, HashRowMap(row), new byte[][] { field }, token).ConfigureAwait(false);
            return null;
        }

        private static Dictionary<byte[], HashFieldEntry> HashRowMap(HashFieldEntry row)
        {
            Dictionary<byte[], HashFieldEntry> rows = new Dictionary<byte[], HashFieldEntry>(ByteOrder.Instance);
            rows[row.Field] = row;
            return rows;
        }

        /// <summary>
        /// Lazy expiry of the fields a single-field command names (<c>HGET</c>, <c>HMGET</c>, <c>HEXISTS</c>,
        /// <c>HSTRLEN</c>, <c>HINCRBY</c>, <c>HINCRBYFLOAT</c>, <c>HSETNX</c>), as Redis 8.12.1 does: each named field
        /// whose row has expired is deleted in turn; the one that leaves the hash with no row deletes the hash and
        /// publishes <c>del</c>, and the others publish one <c>hexpired</c> for the command (before the command's
        /// own event). Deleted rows leave <paramref name="rows"/>.
        /// </summary>
        /// <returns>The row of the hash, or null when it was deleted (or was missing).</returns>
        private static async Task<Extent?> HashExpireNamedAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent? extent, Dictionary<byte[], HashFieldEntry> rows, IEnumerable<byte[]> fields, CancellationToken token)
        {
            if (extent == null || rows.Count == 0) return extent;
            bool expiredNoted = false;
            foreach (byte[] field in fields)
            {
                HashFieldEntry? row;
                if (!rows.TryGetValue(field, out row) || HashIsLive(s, row)) continue;
                rows.Remove(field);
                int gone = await s.Pg.Hashes.DeleteManyAsync(s.Connection, s.Transaction, extent.Id, new List<byte[]> { row.Field }, token).ConfigureAwait(false);
                if (gone == 0) continue;
                s.ChangedInPlace(container, extent, -gone, -PostgresqlMemberBytes.HashField(row.Field, row.Value), null);
                if (s.PendingCount(extent) <= 0)
                {
                    if (expiredNoted) s.QueueEvent(ObjectEventTypeEnum.Modified, container, extent, "hexpired");
                    await s.DeleteAsync(container, extent, true, "del", token).ConfigureAwait(false);
                    return null;
                }

                if (!expiredNoted)
                {
                    s.ChangedInPlace(container, extent, 0, 0, "hexpired");
                    expiredNoted = true;
                }
            }

            return extent;
        }

        /// <summary>
        /// Lazy expiry of the fields an <c>HGETDEL</c> or <c>HGETEX</c> names, as Redis 8.12.1 does: every named
        /// field whose row has expired is deleted, publishing one <c>hexpired</c>; when that leaves the hash with no
        /// row, the hash is deleted (<c>hexpired</c> then <c>del</c>). Expired fields the command does not name stay.
        /// </summary>
        /// <returns>The row of the hash, or null when it was deleted (or was missing).</returns>
        internal static async Task<Extent?> HashExpireNamedOnceAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent? extent, List<byte[]> fields, CancellationToken token)
        {
            if (extent == null) return null;
            Dictionary<byte[], HashFieldEntry> rows = await s.Pg.Hashes.ReadRowsAsync(s.Connection, s.Transaction, extent.Id, fields, token).ConfigureAwait(false);
            List<byte[]> expired = new List<byte[]>();
            long bytes = 0;
            foreach (HashFieldEntry row in rows.Values)
            {
                if (HashIsLive(s, row)) continue;
                expired.Add(row.Field);
                bytes += PostgresqlMemberBytes.HashField(row.Field, row.Value);
            }

            if (expired.Count == 0) return extent;
            int gone = await s.Pg.Hashes.DeleteManyAsync(s.Connection, s.Transaction, extent.Id, expired, token).ConfigureAwait(false);
            s.ChangedInPlace(container, extent, -gone, -bytes, "hexpired");
            if (s.PendingCount(extent) > 0) return extent;
            s.QueueEvent(ObjectEventTypeEnum.Modified, container, extent, "hexpired");
            await s.DeleteAsync(container, extent, true, "del", token).ConfigureAwait(false);
            return null;
        }

        /// <summary>
        /// Write distinct entries (with the expiries they carry) over the stored rows, record the change, and
        /// return how many fields were new (no stored row). A row whose expiry has passed is not new: Redis 8.12.1's
        /// <c>HSET</c> overwrites such a field and replies 0 for it.
        /// </summary>
        private static async Task<long> HashWriteFieldsAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent extent, List<HashFieldEntry> entries, Dictionary<byte[], HashFieldEntry> rows, string command, CancellationToken token)
        {
            long added = 0;
            long countDelta = 0;
            long bytesDelta = 0;
            foreach (HashFieldEntry e in entries)
            {
                HashFieldEntry? row;
                bool stored = rows.TryGetValue(e.Field, out row);
                if (!stored)
                {
                    added++;
                    countDelta++;
                }
                bytesDelta += PostgresqlMemberBytes.HashField(e.Field, e.Value);
                if (stored) bytesDelta -= PostgresqlMemberBytes.HashField(row!.Field, row.Value);
            }
            await s.PrepareChangeAsync(container, extent, token).ConfigureAwait(false);
            await s.Pg.Hashes.UpsertManyAsync(s.Connection, s.Transaction, extent.Id, entries, token).ConfigureAwait(false);
            s.Changed(container, extent, countDelta, bytesDelta, command);
            await HashMarkHashtableAsync(s, extent, entries, token).ConfigureAwait(false);
            return added;
        }

        /// <summary>
        /// Delete stored rows (live or expired), record the change, and return how many were live (or how many went,
        /// with <paramref name="countExpired"/>, as <c>HDEL</c> counts them). The event is raised only when a counted
        /// field went.
        /// </summary>
        private static async Task<long> HashDeleteRowsAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent extent, List<HashFieldEntry> rows, string command, CancellationToken token, bool countExpired = false)
        {
            if (rows.Count == 0) return 0;
            long live = 0;
            long bytes = 0;
            List<byte[]> fields = new List<byte[]>(rows.Count);
            foreach (HashFieldEntry row in rows)
            {
                if (countExpired || HashIsLive(s, row)) live++;
                bytes += PostgresqlMemberBytes.HashField(row.Field, row.Value);
                fields.Add(row.Field);
            }
            await s.PrepareChangeAsync(container, extent, token).ConfigureAwait(false);
            int gone = await s.Pg.Hashes.DeleteManyAsync(s.Connection, s.Transaction, extent.Id, fields, token).ConfigureAwait(false);
            s.Changed(container, extent, -gone, -bytes, live > 0 ? command : null);
            return live;
        }

        private static async Task HashStoreIncrementAsync(PostgresqlEngineSession s, DataTypeContext context, string key, Extent? extent, HashFieldEntry? row, bool live, byte[] field, byte[] text, string command, CancellationToken token)
        {
            if (extent == null) extent = await s.CreateAsync(context.Container, key, ValueTypeEnum.Hash, null, true, token).ConfigureAwait(false);
            DateTime? keep = live ? row!.ExpiresUtc : null;
            HashFieldEntry entry = new HashFieldEntry(field, text, keep);
            long countDelta = row == null ? 1 : 0;
            long bytesDelta = PostgresqlMemberBytes.HashField(field, text) - (row == null ? 0 : PostgresqlMemberBytes.HashField(row.Field, row.Value));
            await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
            await s.Pg.Hashes.UpsertManyAsync(s.Connection, s.Transaction, extent.Id, new List<HashFieldEntry> { entry }, token).ConfigureAwait(false);
            s.Changed(context.Container, extent, countDelta, bytesDelta, command);
            await HashMarkHashtableAsync(s, extent, new List<HashFieldEntry> { entry }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Give a hash the sticky <c>hashtable</c> hint once a write takes it past Redis's listpack limits (more than
        /// 512 fields, or a field or value longer than 64 bytes). Redis never converts a hash back, so
        /// <c>OBJECT ENCODING</c> and <c>HSCAN</c> keep treating it as a hashtable after it shrinks.
        /// </summary>
        private static async Task HashMarkHashtableAsync(PostgresqlEngineSession s, Extent extent, List<HashFieldEntry> written, CancellationToken token)
        {
            if (String.Equals(extent.EncodingHint, ValueEncodingHints.Hashtable, StringComparison.Ordinal)) return;
            bool convert = s.PendingCount(extent) > _HashSmallScanEntries;
            for (int i = 0; !convert && i < written.Count; i++)
            {
                convert = written[i].Field.Length > _HashListpackValue || written[i].Value.Length > _HashListpackValue;
            }
            if (!convert) return;
            await using (NpgsqlCommand cmd = s.Command(HashQueries.MarkHashtable))
            {
                cmd.Parameters.AddWithValue("id", extent.Id);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            extent.EncodingHint = ValueEncodingHints.Hashtable;
        }

        /// <summary>
        /// The sum of an <c>HINCRBYFLOAT</c>, formatted as Redis's long-double <c>%.17Lf</c> with trailing zeros
        /// trimmed. Decimal arithmetic over the stored text stands in for the long double when both operands fit,
        /// so <c>0.1 + 0.2</c> gives <c>0.3</c> as in Redis; otherwise the double sum is formatted.
        /// </summary>
        private static string HashFormatFloatSum(byte[]? stored, double current, double delta, out double next)
        {
            next = current + delta;
            if (Double.IsNaN(next) || Double.IsInfinity(next)) throw new CommandException(RedisErrors.IncrementNanOrInfinity);

            decimal a = 0;
            bool exact = stored == null || Decimal.TryParse(Encoding.ASCII.GetString(stored), NumberStyles.Float, CultureInfo.InvariantCulture, out a);
            if (exact && Math.Abs(delta) < 1e27 && Math.Abs(current) < 1e27 && (delta == 0 || Math.Abs(delta) >= 1e-17))
            {
                try
                {
                    decimal sum = Math.Round(a + (decimal)delta, 17, MidpointRounding.ToEven);
                    if (sum == 0) return "0";
                    string text = sum.ToString("0.#################", CultureInfo.InvariantCulture);
                    next = (double)sum;
                    return text;
                }
                catch (OverflowException)
                {
                    // Fall through to the double sum.
                }
            }
            return RedisDouble.Format(next);
        }

        #endregion
    }
}
