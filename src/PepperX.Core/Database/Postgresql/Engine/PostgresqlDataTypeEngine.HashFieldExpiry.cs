namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Hash field expiry operations of the Durable engine (<c>HGETEX</c>, <c>HSETEX</c>, <c>HEXPIRE</c> and its
    /// variants, <c>HPERSIST</c>, <c>HTTL</c> and its variants). Every decision uses the command clock; a time at
    /// or before it deletes the field at once, as Redis does. Expiries are kept to the millisecond.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Hash-Field-Expiry

        /// <inheritdoc/>
        public Task<HashValuesResult> HashGetExAsync(DataTypeContext context, HashGetExRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                long? ms = request.Expiration.HasTime ? HashFieldExpiryMs(request.Expiration, s.NowMs, "hgetex") : null;
                HashValuesResult result = new HashValuesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                extent = await HashExpireNamedOnceAsync(s, context.Container, extent, request.Fields, token).ConfigureAwait(false);
                if (extent == null)
                {
                    foreach (byte[] f in request.Fields) result.Values.Add(null);
                    return result;
                }

                Dictionary<byte[], HashFieldEntry> rows = await s.Pg.Hashes.ReadRowsAsync(s.Connection, s.Transaction, extent.Id, request.Fields, token).ConfigureAwait(false);
                bool deleting = ms.HasValue && ms.Value <= s.NowMs;
                HashSet<byte[]> seen = new HashSet<byte[]>(ByteOrder.Instance);
                foreach (byte[] field in request.Fields)
                {
                    bool first = seen.Add(field);
                    result.Values.Add(first || !deleting ? HashLiveValue(s, rows, field) : null);
                }

                List<HashFieldEntry> live = HashLiveRows(s, rows);
                if (live.Count == 0) return result;

                if (request.Expiration.Kind == ExpirationKindEnum.Persist)
                {
                    List<byte[]> persist = new List<byte[]>();
                    foreach (HashFieldEntry row in live)
                    {
                        if (row.ExpiresUtc.HasValue) persist.Add(row.Field);
                    }
                    if (persist.Count == 0) return result;
                    await s.Pg.Hashes.SetExpiryManyAsync(s.Connection, s.Transaction, extent.Id, persist, null, token).ConfigureAwait(false);
                    s.ChangedInPlace(context.Container, extent, 0, 0, "hpersist");
                }
                else if (deleting)
                {
                    await HashDeleteRowsAsync(s, context.Container, extent, live, "hdel", token).ConfigureAwait(false);
                }
                else if (ms.HasValue)
                {
                    await s.Pg.Hashes.SetExpiryManyAsync(s.Connection, s.Transaction, extent.Id, HashFieldsOf(live), HashFromUnixMs(ms.Value), token).ConfigureAwait(false);
                    s.ChangedInPlace(context.Container, extent, 0, 0, "hexpire");
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> HashSetExAsync(DataTypeContext context, HashSetExRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                long? ms = request.Expiration.HasTime ? HashFieldExpiryMs(request.Expiration, s.NowMs, "hsetex") : null;
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                List<HashFieldEntry> wanted = HashLastWins(request.Fields);
                Dictionary<byte[], HashFieldEntry> rows = extent == null
                    ? new Dictionary<byte[], HashFieldEntry>(ByteOrder.Instance)
                    : await s.Pg.Hashes.ReadRowsAsync(s.Connection, s.Transaction, extent.Id, HashFieldsOf(wanted), token).ConfigureAwait(false);

                foreach (HashFieldEntry e in wanted)
                {
                    HashFieldEntry? row;
                    bool live = rows.TryGetValue(e.Field, out row) && HashIsLive(s, row!);
                    if (request.Condition == HashFieldSetConditionEnum.IfNoneExist && live) return new BooleanResult { Value = false };
                    if (request.Condition == HashFieldSetConditionEnum.IfAllExist && !live) return new BooleanResult { Value = false };
                }

                if (ms.HasValue && ms.Value <= s.NowMs)
                {
                    // Set and expired at once: the fields are deleted, and a missing key is not created.
                    if (extent != null) await HashDeleteRowsAsync(s, context.Container, extent, new List<HashFieldEntry>(rows.Values), "hexpired", token).ConfigureAwait(false);
                    return new BooleanResult { Value = true };
                }

                DateTime? expiry = ms.HasValue ? HashFromUnixMs(ms.Value) : null;
                List<HashFieldEntry> entries = new List<HashFieldEntry>(wanted.Count);
                foreach (HashFieldEntry e in wanted)
                {
                    DateTime? exp = expiry;
                    HashFieldEntry? row;
                    if (request.Expiration.Kind == ExpirationKindEnum.KeepTtl && rows.TryGetValue(e.Field, out row) && HashIsLive(s, row!)) exp = row!.ExpiresUtc;
                    entries.Add(new HashFieldEntry(e.Field, e.Value, exp));
                }

                if (extent == null) extent = await s.CreateAsync(context.Container, request.Key, ValueTypeEnum.Hash, null, true, token).ConfigureAwait(false);
                await HashWriteFieldsAsync(s, context.Container, extent, entries, rows, "hset", token).ConfigureAwait(false);
                // HSETEX with a time notifies "hexpire" after "hset", as Redis does.
                if (ms.HasValue) s.FollowChange(extent, "hexpire");
                return new BooleanResult { Value = true };
            }, token);
        }

        /// <inheritdoc/>
        public Task<HashFieldCodesResult> HashFieldExpireAsync(DataTypeContext context, HashFieldExpireRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                long ms = HashFieldExpiryMs(request.Expiration, s.NowMs, HashExpireCommandName(request.Expiration.Kind));
                HashFieldCodesResult result = new HashFieldCodesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                if (extent == null)
                {
                    foreach (byte[] f in request.Fields) result.Codes.Add(-2);
                    return result;
                }

                Dictionary<byte[], HashFieldEntry> rows = await s.Pg.Hashes.ReadRowsAsync(s.Connection, s.Transaction, extent.Id, request.Fields, token).ConfigureAwait(false);
                // Rows whose expiry has passed count as present, as in Redis 8.12.1: the HEXPIRE family can give
                // such a field a new expiry (reviving it) or delete it, and NX, XX, GT, LT compare its past expiry.
                Dictionary<byte[], HashFieldEntry> state = new Dictionary<byte[], HashFieldEntry>(rows, ByteOrder.Instance);

                bool past = ms <= s.NowMs;
                DateTime at = HashFromUnixMs(ms);
                HashSet<byte[]> setFields = new HashSet<byte[]>(ByteOrder.Instance);
                List<HashFieldEntry> deleteRows = new List<HashFieldEntry>();
                foreach (byte[] field in request.Fields)
                {
                    HashFieldEntry? row;
                    if (!state.TryGetValue(field, out row))
                    {
                        result.Codes.Add(-2);
                        continue;
                    }

                    long? current = row.ExpiresUtc.HasValue ? HashToUnixMs(row.ExpiresUtc.Value) : null;
                    if (!HashExpiryConditionMet(request.Condition, current, ms))
                    {
                        result.Codes.Add(0);
                        continue;
                    }

                    if (past)
                    {
                        state.Remove(field);
                        deleteRows.Add(rows[field]);
                        result.Codes.Add(2);
                    }
                    else
                    {
                        state[field] = new HashFieldEntry(row.Field, row.Value, at);
                        setFields.Add(field);
                        result.Codes.Add(1);
                    }
                }

                if (deleteRows.Count > 0)
                {
                    await HashDeleteRowsAsync(s, context.Container, extent, deleteRows, "hdel", token, true).ConfigureAwait(false);
                }
                if (setFields.Count > 0)
                {
                    await s.Pg.Hashes.SetExpiryManyAsync(s.Connection, s.Transaction, extent.Id, new List<byte[]>(setFields), at, token).ConfigureAwait(false);
                    s.ChangedInPlace(context.Container, extent, 0, 0, "hexpire");
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<HashFieldCodesResult> HashFieldPersistAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                HashFieldCodesResult result = new HashFieldCodesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                if (extent == null)
                {
                    foreach (byte[] f in request.Fields) result.Codes.Add(-2);
                    return result;
                }

                Dictionary<byte[], HashFieldEntry> rows = await s.Pg.Hashes.ReadRowsAsync(s.Connection, s.Transaction, extent.Id, request.Fields, token).ConfigureAwait(false);
                HashSet<byte[]> persisted = new HashSet<byte[]>(ByteOrder.Instance);
                foreach (byte[] field in request.Fields)
                {
                    HashFieldEntry? row;
                    if (!rows.TryGetValue(field, out row) || !HashIsLive(s, row)) result.Codes.Add(-2);
                    else if (!row.ExpiresUtc.HasValue || persisted.Contains(field)) result.Codes.Add(-1);
                    else
                    {
                        persisted.Add(field);
                        result.Codes.Add(1);
                    }
                }

                if (persisted.Count > 0)
                {
                    await s.Pg.Hashes.SetExpiryManyAsync(s.Connection, s.Transaction, extent.Id, new List<byte[]>(persisted), null, token).ConfigureAwait(false);
                    s.ChangedInPlace(context.Container, extent, 0, 0, "hpersist");
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<HashFieldExpiryResult> HashFieldExpiryAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                HashFieldExpiryResult result = new HashFieldExpiryResult { NowUnixMs = s.NowMs };
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Hash, token).ConfigureAwait(false);
                Dictionary<byte[], HashFieldEntry> rows = extent == null
                    ? new Dictionary<byte[], HashFieldEntry>(ByteOrder.Instance)
                    : await s.Pg.Hashes.ReadRowsAsync(s.Connection, s.Transaction, extent.Id, request.Fields, token).ConfigureAwait(false);
                foreach (byte[] field in request.Fields)
                {
                    HashFieldEntry? row;
                    HashFieldExpiry item = new HashFieldExpiry();
                    if (rows.TryGetValue(field, out row) && HashIsLive(s, row))
                    {
                        item.Exists = true;
                        item.ExpiresUnixMs = row.ExpiresUtc.HasValue ? HashToUnixMs(row.ExpiresUtc.Value) : null;
                    }
                    result.Fields.Add(item);
                }
                return result;
            }, token);
        }

        #endregion

        #region Private-Methods-Hash-Field-Expiry

        /// <summary>
        /// The absolute field expiry in Unix milliseconds, refusing overflow and times past Redis's field ceiling
        /// (<see cref="HashCommandParser.MaxFieldExpiryUnixMs"/>) with <c>ERR invalid expire time in '&lt;command&gt;'
        /// command</c>.
        /// </summary>
        private static long HashFieldExpiryMs(ExpirationSpec spec, long nowMs, string command)
        {
            long ms;
            if (!spec.TryGetUnixMs(nowMs, out ms) || ms > HashCommandParser.MaxFieldExpiryUnixMs) throw new CommandException(RedisErrors.InvalidExpireTime(command));
            return ms;
        }

        private static string HashExpireCommandName(ExpirationKindEnum kind)
        {
            switch (kind)
            {
                case ExpirationKindEnum.Seconds: return "hexpire";
                case ExpirationKindEnum.Milliseconds: return "hpexpire";
                case ExpirationKindEnum.UnixSeconds: return "hexpireat";
                default: return "hpexpireat";
            }
        }

        /// <summary>
        /// Redis's <c>NX</c>, <c>XX</c>, <c>GT</c>, <c>LT</c> rules; a field without an expiry counts as infinite
        /// for <c>GT</c> and <c>LT</c>.
        /// </summary>
        private static bool HashExpiryConditionMet(ExpiryConditionEnum condition, long? current, long next)
        {
            switch (condition)
            {
                case ExpiryConditionEnum.IfNoExpiry: return !current.HasValue;
                case ExpiryConditionEnum.IfHasExpiry: return current.HasValue;
                case ExpiryConditionEnum.IfGreater: return current.HasValue && next > current.Value;
                case ExpiryConditionEnum.IfLess: return !current.HasValue || next < current.Value;
                default: return true;
            }
        }

        private static List<HashFieldEntry> HashLiveRows(PostgresqlEngineSession s, Dictionary<byte[], HashFieldEntry> rows)
        {
            List<HashFieldEntry> live = new List<HashFieldEntry>(rows.Count);
            foreach (HashFieldEntry row in rows.Values)
            {
                if (HashIsLive(s, row)) live.Add(row);
            }
            return live;
        }

        private static DateTime HashFromUnixMs(long ms)
        {
            return DateTime.SpecifyKind(DateTime.UnixEpoch.AddTicks(ms * TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
        }

        private static long HashToUnixMs(DateTime utc)
        {
            return (DateTime.SpecifyKind(utc, DateTimeKind.Utc).Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond;
        }

        #endregion
    }
}
