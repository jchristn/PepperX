namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Key-space operations of the Durable engine.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Members-Keys

        private const int _ListpackEntries = 128;
        private const int _HashListpackEntries = 512;
        private const int _EmbeddedKeyAndValue = 41;
        private const int _ListpackValue = 64;
        private const int _SetIntsetEntries = 512;
        private const int _ListListpackBytes = 8192;
        private const int _EmbstrLimit = 44;
        // FLUSHDB of no more keys than this treats them as DEL does.
        private const int _FewKeys = 1000;

        #endregion

        #region Public-Methods-Keys

        /// <inheritdoc/>
        public Task<CountResult> KeyDeleteAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.Keys, async s =>
            {
                long deleted = 0;
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string key in request.Keys)
                {
                    if (!seen.Add(key)) continue;
                    if (await s.DeleteKeyAsync(context.Container, key, true, token).ConfigureAwait(false)) deleted++;
                }
                return new CountResult { Count = deleted };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> KeyExistsAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.Keys, async s =>
            {
                Dictionary<string, Extent> rows = await s.GetManyAsync(context.Container, request.Keys, token).ConfigureAwait(false);
                long count = 0;
                foreach (string key in request.Keys)
                {
                    if (rows.ContainsKey(key)) count++;
                }
                return new CountResult { Count = count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> KeyTouchAsync(DataTypeContext context, KeysRequest request, CancellationToken token = default)
        {
            // Durable mode keeps no access clock (OBJECT IDLETIME is approximated from the last change), so TOUCH
            // only counts.
            return KeyExistsAsync(context, request, token);
        }

        /// <inheritdoc/>
        public Task<KeyTypeResult> KeyTypeAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                if (e == null) return new KeyTypeResult { Exists = false, TypeName = "none" };
                return new KeyTypeResult { Exists = true, ValueType = e.ValueType, TypeName = PostgresqlEngineHelpers.RedisTypeName(e.ValueType) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> KeyRenameAsync(DataTypeContext context, KeyRenameRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? source = await s.GetAsync(context.Container, request.Source, token).ConfigureAwait(false);
                if (source == null) throw new CommandException(RedisErrors.NoSuchKey);
                if (String.Equals(request.Source, request.Destination, StringComparison.Ordinal))
                {
                    return new BooleanResult { Value = !request.OnlyIfDestinationMissing };
                }

                Extent? destination = await s.GetAsync(context.Container, request.Destination, token).ConfigureAwait(false);
                if (destination != null && request.OnlyIfDestinationMissing) return new BooleanResult { Value = false };
                if (source.ValueType == ValueTypeEnum.TimeSeries) await LockSeriesLinksAsync(s, context.Container, request.GetKeys(), token).ConfigureAwait(false);

                await MoveValueAsync(s, context.Container, source, context.Container, request.Destination, destination, false, token).ConfigureAwait(false);
                return new BooleanResult { Value = true };
            }, token);
        }

        /// <inheritdoc/>
        public async Task<BooleanResult> KeyCopyAsync(DataTypeContext context, KeyCopyRequest request, CancellationToken token = default)
        {
            DataTypeContainer target = context.Container;
            if (request.DestinationDatabase.HasValue)
            {
                DataTypeContainer? resolved = context.ContainerResolver == null ? null
                    : await context.ContainerResolver.ResolveDatabaseAsync(request.DestinationDatabase.Value, token).ConfigureAwait(false);
                if (resolved == null) throw new CommandException(RedisErrors.DatabaseIndexOutOfRange);
                target = resolved;
            }
            if (String.Equals(target.Id, context.Container.Id, StringComparison.Ordinal) && String.Equals(request.Source, request.Destination, StringComparison.Ordinal))
            {
                throw new CommandException(RedisErrors.SameObject);
            }

            long[] locks = new long[] { KeyLockOrder.LockId(context.Container.Id, request.Source), KeyLockOrder.LockId(target.Id, request.Destination) };
            return await RunLockedAsync(context, locks, async s =>
            {
                Extent? source = await s.GetAsync(context.Container, request.Source, token).ConfigureAwait(false);
                if (source == null) return new BooleanResult { Value = false };
                Extent? destination = await s.GetAsync(target, request.Destination, token).ConfigureAwait(false);
                if (destination != null && !request.Replace) return new BooleanResult { Value = false };
                // A versioned destination keeps its value as a noncurrent version; the copy is its next version (V11).
                if (destination != null) await s.DeleteAsync(target, destination, false, null, false, token).ConfigureAwait(false);

                await CopyValueAsync(s, context.Container, source, target, request.Destination, "copy_to", token).ConfigureAwait(false);
                return new BooleanResult { Value = true };
            }, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public async Task<BooleanResult> KeyMoveAsync(DataTypeContext context, KeyMoveRequest request, CancellationToken token = default)
        {
            DataTypeContainer? target = context.ContainerResolver == null ? null
                : await context.ContainerResolver.ResolveDatabaseAsync(request.DestinationDatabase, token).ConfigureAwait(false);
            if (target == null) throw new CommandException(RedisErrors.DatabaseIndexOutOfRange);
            if (String.Equals(target.Id, context.Container.Id, StringComparison.Ordinal)) throw new CommandException(RedisErrors.SameObject);

            long[] locks = new long[] { KeyLockOrder.LockId(context.Container.Id, request.Key), KeyLockOrder.LockId(target.Id, request.Key) };
            return await RunLockedAsync(context, locks, async s =>
            {
                Extent? source = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                if (source == null) return new BooleanResult { Value = false };
                Extent? destination = await s.GetAsync(target, request.Key, token).ConfigureAwait(false);
                if (destination != null) return new BooleanResult { Value = false };
                await MoveValueAsync(s, context.Container, source, target, request.Key, null, true, token).ConfigureAwait(false);
                return new BooleanResult { Value = true };
            }, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> KeyExpireAsync(DataTypeContext context, KeyExpireRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                if (e == null) return new BooleanResult { Value = false };
                long targetMs;
                if (!request.Expiration.TryGetUnixMs(s.NowMs, out targetMs)) throw new CommandException(RedisErrors.InvalidExpireTime(ExpireCommandName(request.Expiration.Kind)));

                long? currentMs = e.ExpiresUtc.HasValue ? PostgresqlEngineHelpers.ToUnixMs(e.ExpiresUtc.Value) : (long?)null;
                if (!ExpiryConditionHolds(request.Condition, request.RequireExistingExpiry, currentMs, targetMs)) return new BooleanResult { Value = false };

                await s.SetExpiryAsync(context.Container, e, PostgresqlEngineHelpers.FromUnixMs(targetMs), token).ConfigureAwait(false);
                return new BooleanResult { Value = true };
            }, token);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> KeyPersistAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                if (e == null || !e.ExpiresUtc.HasValue) return new BooleanResult { Value = false };
                await s.SetExpiryAsync(context.Container, e, null, token).ConfigureAwait(false);
                return new BooleanResult { Value = true };
            }, token);
        }

        /// <inheritdoc/>
        public Task<KeyExpiryResult> KeyExpiryAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                KeyExpiryResult result = new KeyExpiryResult { NowUnixMs = s.NowMs, Exists = e != null };
                if (e != null && e.ExpiresUtc.HasValue) result.ExpiresUnixMs = PostgresqlEngineHelpers.ToUnixMs(e.ExpiresUtc.Value);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<KeyScanResult> KeyScanAsync(DataTypeContext context, KeyScanRequest request, CancellationToken token = default)
        {
            return RunAsync(context, Array.Empty<string>(), async s =>
            {
                KeyScanResult result = new KeyScanResult();
                if (request.Cursor > Int64.MaxValue) return result;

                // FP3.7: the cursor is an entry ID, which a rename does not change.
                int count = (int)Math.Clamp(request.Count, 1, 100000);
                List<ScannedKey> page = new List<ScannedKey>();
                await using (NpgsqlCommand cmd = s.Command(EngineQueries.ScanEntries))
                {
                    cmd.Parameters.AddWithValue("cid", context.Container.Id);
                    cmd.Parameters.AddWithValue("from", (long)request.Cursor);
                    cmd.Parameters.AddWithValue("limit", count);
                    s.AddNow(cmd);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            if (reader.IsDBNull(0)) continue;
                            page.Add(new ScannedKey(PostgresqlKeys.Read(reader, 0), (ValueTypeEnum)reader.GetInt16(1), reader.GetInt64(2)));
                        }
                    }
                }

                if (page.Count >= count)
                {
                    long last = page[page.Count - 1].Hash;
                    result.NextCursor = last >= Int64.MaxValue ? 0 : (ulong)(last + 1);
                }

                foreach (ScannedKey k in page)
                {
                    if (request.Pattern != null && !GlobPattern.IsMatch(request.Pattern, PostgresqlEngineHelpers.KeyBytes(k.Key))) continue;
                    if (request.TypeName != null && !String.Equals(request.TypeName, PostgresqlEngineHelpers.RedisTypeName(k.Type), StringComparison.OrdinalIgnoreCase)) continue;
                    result.Keys.Add(k.Key);
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<KeyListResult> KeyListAsync(DataTypeContext context, KeyPatternRequest request, CancellationToken token = default)
        {
            return RunAsync(context, Array.Empty<string>(), async s =>
            {
                KeyListResult result = new KeyListResult();
                bool all = request.Pattern.Length == 1 && request.Pattern[0] == (byte)'*';
                byte[]? after = null;
                // F25: KEYS reads stored keys in order; a move's rename job runs to the end first.
                await PostgresqlRenameCatchUp.EnsureAsync(s.Connection, s.Transaction, context.Container.Id, null, null, token).ConfigureAwait(false);
                while (true)
                {
                    int read = 0;
                    await using (NpgsqlCommand cmd = s.Command(EngineQueries.ListKeys))
                    {
                        cmd.Parameters.AddWithValue("cid", context.Container.Id);
                        cmd.Parameters.Add(PostgresqlKeys.Bytes("after", after));
                        cmd.Parameters.AddWithValue("limit", 10000);
                        s.AddNow(cmd);
                        await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync(token).ConfigureAwait(false))
                            {
                                // The pattern matches the stored bytes; only a matching key is decoded.
                                byte[] bytes = reader.GetFieldValue<byte[]>(0);
                                after = bytes;
                                read++;
                                if (!all && !GlobPattern.IsMatch(request.Pattern, bytes)) continue;
                                CommandBudget.Hold(2 * bytes.Length + 32);
                                result.Keys.Add(RedisKeyCodec.Decode(bytes));
                            }
                        }
                    }
                    if (read < 10000) break;
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<KeyRandomResult> KeyRandomAsync(DataTypeContext context, EmptyRequest request, CancellationToken token = default)
        {
            return RunAsync(context, Array.Empty<string>(), async s =>
            {
                long from = Random.Shared.NextInt64(0, (long)UInt32.MaxValue + 1);
                await PostgresqlRenameCatchUp.EnsureAsync(s.Connection, s.Transaction, context.Container.Id, null, null, token).ConfigureAwait(false);
                string? key = await FirstScanKeyAsync(s, context.Container, from, token).ConfigureAwait(false);
                if (key == null && from > 0) key = await FirstScanKeyAsync(s, context.Container, 0, token).ConfigureAwait(false);
                return new KeyRandomResult { Key = key };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> KeyCountAsync(DataTypeContext context, EmptyRequest request, CancellationToken token = default)
        {
            return RunAsync(context, Array.Empty<string>(), async s =>
            {
                await using (NpgsqlCommand cmd = s.Command(EngineQueries.CountKeys))
                {
                    cmd.Parameters.AddWithValue("cid", context.Container.Id);
                    s.AddNow(cmd);
                    object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    return new CountResult { Count = result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result, CultureInfo.InvariantCulture) };
                }
            }, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> KeyFlushAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token = default)
        {
            return RunAsync(context, Array.Empty<string>(), async s =>
            {
                await FlushContainerAsync(s, context.Container, token).ConfigureAwait(false);
                return new OkResult();
            }, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> KeyFlushAllAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, Array.Empty<string>(), async s =>
            {
                Dictionary<string, DataTypeContainer> byId = new Dictionary<string, DataTypeContainer>(StringComparer.Ordinal);
                if (context.ContainerResolver != null)
                {
                    IReadOnlyList<DataTypeContainer> listed = await context.ContainerResolver.ListDatabasesAsync(token).ConfigureAwait(false);
                    foreach (DataTypeContainer c in listed) byId[c.Id] = c;
                }
                if (byId.Count == 0) byId[context.Container.Id] = context.Container;

                // One transaction purges every container, in the same order the Memory engine takes their gates (D9).
                foreach (string id in KeyLockOrder.OrderContainers(byId.Keys))
                {
                    await FlushContainerAsync(s, byId[id], token).ConfigureAwait(false);
                }
                return new OkResult();
            }, token);
        }

        /// <inheritdoc/>
        public Task<KeyObjectResult> KeyObjectAsync(DataTypeContext context, KeyObjectRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                if (e == null) return new KeyObjectResult { Exists = false };
                KeyObjectResult result = new KeyObjectResult { Exists = true };
                switch (request.Kind)
                {
                    case ObjectInfoKindEnum.Encoding:
                        result.Encoding = await EncodingAsync(s, context.Container, e, token).ConfigureAwait(false);
                        break;
                    case ObjectInfoKindEnum.Frequency:
                        // Durable mode has no eviction and no LFU policy, as Redis without an LFU policy.
                        throw new CommandException(RedisErrors.FrequencyWithoutLfu);
                    case ObjectInfoKindEnum.IdleTime:
                        // Approximation (§6): seconds since the last change; Durable mode keeps no access clock.
                        result.Value = Math.Max(0, (long)(s.Now - Converters.AsUtc(e.LastUpdateUtc)).TotalSeconds);
                        break;
                    default:
                        result.Value = 1;
                        break;
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<KeyMemoryUsageResult> KeyMemoryUsageAsync(DataTypeContext context, KeyMemoryUsageRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? e = await s.GetAsync(context.Container, request.Key, token).ConfigureAwait(false);
                if (e == null) return new KeyMemoryUsageResult();
                // Bytes held: the payload (strings) or member bytes (structured values) plus a fixed per-key cost.
                long bytes = 56 + RedisKeyCodec.GetByteCount(e.Key) + (e.ValueType == ValueTypeEnum.String ? e.SizeBytes : e.MemberBytes + (e.ValueType == ValueTypeEnum.TimeSeries ? 0 : 16 * e.MemberCount));
                return new KeyMemoryUsageResult { Bytes = bytes };
            }, token);
        }

        /// <inheritdoc/>
        public Task<KeySortResult> KeySortAsync(DataTypeContext context, KeySortRequest request, CancellationToken token = default)
        {
            return RunAsync(context, request.GetKeys(), async s =>
            {
                return await SortAsync(s, context.Container, request, token).ConfigureAwait(false);
            }, token);
        }

        #endregion

        #region Private-Methods-Keys

        /// <summary>
        /// Lock the keys compaction rules link to <paramref name="keys"/> (a renamed series re-points them).
        /// </summary>
        private static async Task LockSeriesLinksAsync(PostgresqlEngineSession s, DataTypeContainer container, IReadOnlyList<string> keys, CancellationToken token)
        {
            List<string> linked = await PostgresqlTimeSeriesMethods.LinkedKeysAsync(s.Connection, s.Transaction, container.Id, keys, token).ConfigureAwait(false);
            HashSet<string> held = new HashSet<string>(keys, StringComparer.Ordinal);
            List<string> more = new List<string>();
            foreach (string k in linked)
            {
                if (!held.Contains(k)) more.Add(k);
            }
            if (more.Count == 0) return;
            await s.LockMoreAsync(KeyLockOrder.Order(KeyLockOrder.LockIds(container.Id, more)), token).ConfigureAwait(false);
        }

        private static string ExpireCommandName(ExpirationKindEnum kind)
        {
            switch (kind)
            {
                case ExpirationKindEnum.Milliseconds: return "pexpire";
                case ExpirationKindEnum.UnixSeconds: return "expireat";
                case ExpirationKindEnum.UnixMilliseconds: return "pexpireat";
                default: return "expire";
            }
        }

        private static bool ExpiryConditionHolds(ExpiryConditionEnum condition, bool requireExisting, long? currentMs, long targetMs)
        {
            if (requireExisting && !currentMs.HasValue) return false;
            switch (condition)
            {
                case ExpiryConditionEnum.IfNoExpiry:
                    return !currentMs.HasValue;
                case ExpiryConditionEnum.IfHasExpiry:
                    return currentMs.HasValue;
                case ExpiryConditionEnum.IfGreater:
                    // No expiry is an infinite TTL: nothing is greater.
                    return currentMs.HasValue && targetMs > currentMs.Value;
                case ExpiryConditionEnum.IfLess:
                    return !currentMs.HasValue || targetMs < currentMs.Value;
                default:
                    return true;
            }
        }

        private static async Task<string?> FirstScanKeyAsync(PostgresqlEngineSession s, DataTypeContainer container, long from, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = s.Command(EngineQueries.ScanKeys))
            {
                cmd.Parameters.AddWithValue("cid", container.Id);
                cmd.Parameters.AddWithValue("from", from);
                cmd.Parameters.AddWithValue("limit", 1);
                s.AddNow(cmd);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false)) return PostgresqlKeys.Read(reader, 0);
                }
            }
            return null;
        }

        /// <summary>
        /// Move a value to another key (and container): structured values re-key their row (members stay), and so do strings that
        /// stay in their container (the object keeps its ID, its content, and the clients that have it open; a rename record tells a
        /// rebuild the new key). Other strings are rewritten under the new key: into another container, in a versioned container
        /// (the source key keeps its versions), and one this transaction wrote.
        /// Any destination value is replaced. Publishes <c>Deleted</c> for the source and <c>Written</c> or
        /// <c>Modified</c> for the destination, named <c>rename_from</c> and <c>rename_to</c> (<c>move_from</c> and
        /// <c>move_to</c> for <c>MOVE</c>).
        /// </summary>
        private async Task MoveValueAsync(PostgresqlEngineSession s, DataTypeContainer from, Extent source, DataTypeContainer to, string destinationKey, Extent? destination, bool move, CancellationToken token)
        {
            string fromCommand = move ? "move_from" : "rename_from";
            string toCommand = move ? "move_to" : "rename_to";
            s.EnsureKeyLength(destinationKey);
            if (source.ValueType == ValueTypeEnum.String)
            {
                if (String.Equals(from.Id, to.Id, StringComparison.Ordinal) && !s.IsStaged(source)
                    && !await s.IsVersionedAsync(from, token).ConfigureAwait(false))
                {
                    await s.MoveStringAsync(from, source, destinationKey, destination, fromCommand, toCommand, token).ConfigureAwait(false);
                    return;
                }
                byte[] payload = await s.ReadStringAsync(from, source, token).ConfigureAwait(false);
                await s.DeleteAsync(from, source, true, fromCommand, token).ConfigureAwait(false);
                await s.WriteStringAsync(to, destinationKey, payload, source.ExpiresUtc, source, source.EncodingHint, toCommand, token).ConfigureAwait(false);
                return;
            }

            await s.RequireShareAsync(source, FileShareAccessEnum.Delete, token).ConfigureAwait(false);
            long version = source.Version + 1;
            bool fromVersioned = await s.IsVersionedAsync(from, token).ConfigureAwait(false);
            bool toVersioned = await s.IsVersionedAsync(to, token).ConfigureAwait(false);
            if (toVersioned)
            {
                // A versioned destination keeps its current string as a noncurrent version (V11); the moved row becomes
                // the key's new version.
                List<Extent> superseded = await s.SupersedeKeyAsync(to, destinationKey, token).ConfigureAwait(false);
                foreach (Extent p in superseded) version = Math.Max(version, p.Version + 1);
            }
            else if (destination != null)
            {
                version = Math.Max(version, destination.Version + 1);
                await s.DeleteAsync(to, destination, false, token).ConfigureAwait(false);
                await s.ReleaseLinkNameAsync(to, destination, token).ConfigureAwait(false);
            }
            else
            {
                // A value that has expired but was not swept yet still holds the key.
                foreach (Extent p in await s.SupersedeKeyAsync(to, destinationKey, token).ConfigureAwait(false)) version = Math.Max(version, p.Version + 1);
            }
            s.QueueEvent(ObjectEventTypeEnum.Deleted, from, source, fromCommand);
            // A versioned source key keeps the value it held as a noncurrent version (D10); the row itself moves.
            if (fromVersioned) await s.KeepLeavingVersionAsync(from, source, token).ConfigureAwait(false);

            await using (NpgsqlCommand cmd = s.Command(EngineQueries.MoveRow))
            {
                cmd.Parameters.AddWithValue("id", source.Id);
                cmd.Parameters.AddWithValue("dcid", to.Id);
                cmd.Parameters.Add(PostgresqlKeys.Param("dkey", destinationKey));
                cmd.Parameters.AddWithValue("ver", version);
                object? v = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (v is long nv) source.Version = nv;
            }
            if (toVersioned || fromVersioned)
            {
                // The moved row is a new version at the destination: a new version ID and the next place in the key's
                // version order.
                string versionId = await s.NewVersionIdAsync(to, token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = s.Command("UPDATE extents SET version_id = @vid, version_seq = nextval('extents_version_seq') WHERE id = @id RETURNING version_seq;"))
                {
                    cmd.Parameters.AddWithValue("vid", versionId);
                    cmd.Parameters.AddWithValue("id", source.Id);
                    object? seq = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (seq is long ns) source.VersionSequence = ns;
                }
                source.VersionId = versionId;
            }
            if (fromVersioned)
            {
                // The source key is deleted without a version ID: it gets a delete marker (D2).
                await s.AddDeleteMarkerAsync(from, source.Key, token).ConfigureAwait(false);
            }
            if (!String.Equals(from.Id, to.Id, StringComparison.Ordinal))
            {
                await using (NpgsqlCommand cmd = s.Command(EngineQueries.MoveLabels))
                {
                    cmd.Parameters.AddWithValue("id", source.Id);
                    cmd.Parameters.AddWithValue("dcid", to.Id);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await using (NpgsqlCommand cmd = s.Command(EngineQueries.MoveTags))
                {
                    cmd.Parameters.AddWithValue("id", source.Id);
                    cmd.Parameters.AddWithValue("dcid", to.Id);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await PostgresqlExtentMethods.AdjustCountersAsync(s.Connection, s.Transaction, from.Id, -1, -source.SizeBytes, token).ConfigureAwait(false);
                await PostgresqlExtentMethods.AdjustCountersAsync(s.Connection, s.Transaction, to.Id, 1, source.SizeBytes, token).ConfigureAwait(false);
            }
            if (source.ValueType == ValueTypeEnum.TimeSeries)
            {
                await PostgresqlTimeSeriesMethods.MovedAsync(s.Connection, s.Transaction, source.Id, from.Id, to.Id, source.Key, destinationKey, token).ConfigureAwait(false);
            }
            source.ContainerId = to.Id;
            source.Key = destinationKey;
            s.NoteNewVersion(source);
            s.Changed(to, source, 0, 0, toCommand);
        }

        /// <summary>
        /// Tombstone every key of a container in the session's transaction (<c>FLUSHDB</c>, and each container of
        /// <c>FLUSHALL</c>): release its counters, clear its cache, and queue the events and the destruction.
        /// </summary>
        private async Task FlushContainerAsync(PostgresqlEngineSession s, DataTypeContainer container, CancellationToken token)
        {
            if (!s.IsTransaction) await PostgresqlSearchOperations.FlushAsync(s.Connection, s.Transaction, container.Id, token).ConfigureAwait(false);
            await FlushContainerKeysAsync(s, container, token).ConfigureAwait(false);

            // After the keys, so that the indexes of a flush that this one had to wait for are among them.
            if (s.IsTransaction) s.NoteFlushedIndexes(container.Id, await PostgresqlSearchOperations.IndexIdsAsync(s.Connection, s.Transaction, container.Id, token).ConfigureAwait(false));
        }

        private async Task FlushContainerKeysAsync(PostgresqlEngineSession s, DataTypeContainer container, CancellationToken token)
        {
            if (await s.IsVersionedAsync(container, token).ConfigureAwait(false))
            {
                await FlushVersionedAsync(s, container, token).ConfigureAwait(false);
                return;
            }

            long count = 0;
            long bytes = 0;
            Cache.Get(container.Id)?.Clear();
            List<string> few = new List<string>();
            await using (NpgsqlCommand cmd = s.Command(EngineQueries.InKeyOrder + EngineQueries.FirstActive + EngineQueries.InAnyOrder))
            {
                cmd.Parameters.AddWithValue("cid", container.Id);
                cmd.Parameters.AddWithValue("limit", _FewKeys + 1);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) few.Add(reader.GetString(0));
                }
            }
            if (few.Count == 0) return;
            if (few.Count <= _FewKeys)
            {
                await FlushKeysAsync(s, container, few, token).ConfigureAwait(false);
                return;
            }

            // What this transaction has written itself has no file yet, and nobody will need one.
            List<string> staged = s.StagedIn(container.Id);
            string writer = String.Empty;
            NpgsqlTid first = default;
            NpgsqlTid last = default;
            await s.ExecuteAsync(EngineQueries.InStoredOrder + EngineQueries.EntriesBulkOn, token).ConfigureAwait(false);
            await using (NpgsqlCommand cmd = s.Command(EngineQueries.TombstoneContainer))
            {
                cmd.CommandTimeout = 0;
                cmd.Parameters.AddWithValue("cid", container.Id);
                cmd.Parameters.AddWithValue("staged", staged.ToArray());
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    count = reader.GetInt64(0);
                    bytes = reader.GetInt64(1);
                    if (count > 0)
                    {
                        writer = reader.GetString(2);
                        first = reader.GetFieldValue<NpgsqlTid>(3);
                        last = reader.GetFieldValue<NpgsqlTid>(4);
                    }
                }
            }
            await s.ExecuteAsync(EngineQueries.InAnyOrder + EngineQueries.EntriesBulkOff, token).ConfigureAwait(false);
            if (count > 0)
            {
                // The tombstoned rows skipped the per-row entry triggers; their names go in one pass (FP3.1).
                await using (NpgsqlCommand cmd = s.Command(EngineQueries.SweepEntries))
                {
                    cmd.CommandTimeout = 0;
                    cmd.Parameters.AddWithValue("cid", container.Id);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            if (count > 0)
            {
                s.DeferSweep(container.Id);
                s.VectorGraphs.DropAll();
                if (PublishesEvents) await QueueFlushEventsAsync(s, container, writer, first, last, token).ConfigureAwait(false);
            }
            await FlushKeysAsync(s, container, staged, token).ConfigureAwait(false);
            if (count > 0) await PostgresqlExtentMethods.AdjustCountersAsync(s.Connection, s.Transaction, container.Id, -count, -bytes, token).ConfigureAwait(false);
            Cache.Get(container.Id)?.Clear();
        }

        // Keeps the rows, so these must not be many.
        private async Task FlushKeysAsync(PostgresqlEngineSession s, DataTypeContainer container, List<string> all, CancellationToken token)
        {
            long count = 0;
            long bytes = 0;
            foreach (string[] ids in all.Chunk(500))
            {
                List<Extent> tombs = new List<Extent>();
                await using (NpgsqlCommand cmd = s.Command(EngineQueries.TombstoneManyReturning + PostgresqlExtentMethods.Columns + ";"))
                {
                    cmd.Parameters.AddWithValue("cid", container.Id);
                    cmd.Parameters.AddWithValue("ids", ids);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) tombs.Add(Converters.ReadExtent(reader));
                    }
                }
                foreach (Extent t in tombs)
                {
                    count++;
                    bytes += t.SizeBytes;
                    s.QueueEvent(FlushEvent(t, s.Now), container, t, "flushdb");
                    s.DeferDestroy(t);
                }
            }
            if (count > 0) await PostgresqlExtentMethods.AdjustCountersAsync(s.Connection, s.Transaction, container.Id, -count, -bytes, token).ConfigureAwait(false);
        }

        // There can be millions, so nothing is kept of them here: PostgreSQL has the rows.
        private Task QueueFlushEventsAsync(PostgresqlEngineSession s, DataTypeContainer container, string writer, NpgsqlTid first, NpgsqlTid last, CancellationToken token)
        {
            DateTime now = s.Now;
            NpgsqlTid after = new NpgsqlTid(0, 0);
            return s.ReadBackAsync((cmd, prefix) =>
            {
                cmd.CommandText = prefix + EngineQueries.TombstonedBy;
                cmd.Parameters.AddWithValue("cid", container.Id);
                cmd.Parameters.AddWithValue("writer", writer);
                cmd.Parameters.AddWithValue("first", NpgsqlDbType.Tid, first);
                cmd.Parameters.AddWithValue("last", NpgsqlDbType.Tid, last);
                cmd.Parameters.AddWithValue("after", NpgsqlDbType.Tid, after);
            }, row =>
            {
                Extent gone = new Extent
                {
                    Id = row.GetString(0),
                    ContainerId = container.Id,
                    Key = RedisKeyCodec.Decode((byte[])row.GetValue(1)),
                    SizeBytes = row.GetInt64(2),
                    ValueType = (ValueTypeEnum)row.GetInt16(3),
                    Version = row.GetInt64(4),
                    ExpiresUtc = row.IsDBNull(5) ? null : Converters.AsUtc(row.GetDateTime(5))
                };
                after = row.GetFieldValue<NpgsqlTid>(6);
                Publish(PostgresqlEngineSession.NewEvent(FlushEvent(gone, now), container, gone, "flushdb", null));
            }, token);
        }

        private static ObjectEventTypeEnum FlushEvent(Extent gone, DateTime now)
        {
            return gone.ExpiresUtc.HasValue && gone.ExpiresUtc.Value <= now ? ObjectEventTypeEnum.Expired : ObjectEventTypeEnum.Deleted;
        }

        /// <summary>
        /// Flush a versioned container (D2): every current key is deleted without a version ID, in batches of keys, so
        /// each value, string or structured, becomes a noncurrent version (D10), and each key gets a
        /// delete marker. Expired keys publish <c>Expired</c>; the rest publish <c>Deleted</c>.
        /// </summary>
        private async Task FlushVersionedAsync(PostgresqlEngineSession s, DataTypeContainer container, CancellationToken token)
        {
            const int batchSize = 500;
            long after = 0;
            Cache.Get(container.Id)?.Clear();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                List<Extent> batch = new List<Extent>();
                string sql = "SELECT " + PostgresqlExtentMethods.CurrentKeyColumns + " FROM extents WHERE container_id = @cid AND state = 'Active' AND object_id > @after " +
                    "ORDER BY object_id ASC LIMIT @limit;";
                await using (NpgsqlCommand cmd = s.Command(sql))
                {
                    cmd.Parameters.AddWithValue("cid", container.Id);
                    cmd.Parameters.AddWithValue("limit", batchSize);
                    cmd.Parameters.AddWithValue("after", after);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) batch.Add(Converters.ReadExtent(reader));
                    }
                }

                foreach (Extent row in batch)
                {
                    after = row.ObjectId;
                    bool expired = row.ExpiresUtc.HasValue && row.ExpiresUtc.Value <= s.Now;
                    bool removed = await s.DeleteAsync(container, row, false, null, token).ConfigureAwait(false);
                    if (removed) s.QueueEvent(expired ? ObjectEventTypeEnum.Expired : ObjectEventTypeEnum.Deleted, container, row, "flushdb");
                }

                if (batch.Count < batchSize) break;
            }
        }

        /// <summary>
        /// Copy a value to a missing destination key (the caller deleted any destination): strings are rewritten;
        /// structured values get a new row with the same type, expiry, labels, tags, and members.
        /// </summary>
        private async Task CopyValueAsync(PostgresqlEngineSession s, DataTypeContainer from, Extent source, DataTypeContainer to, string destinationKey, string command, CancellationToken token)
        {
            if (source.ValueType == ValueTypeEnum.String)
            {
                byte[] payload = await s.ReadStringAsync(from, source, token).ConfigureAwait(false);
                await s.WriteStringAsync(to, destinationKey, payload, source.ExpiresUtc, source, source.EncodingHint, command, token).ConfigureAwait(false);
                return;
            }

            // Redis refuses COPY of a vector set or a RedisBloom module type (no copy callback); PepperX copies them with
            // the same SQL a noncurrent version uses. The copy's new extent id has no cached vector graph, so the first
            // VSIM on it rebuilds the graph from the copied rows.
            s.NoteRead(source);
            Extent copy = await s.CreateAsync(to, destinationKey, source.ValueType, source.ExpiresUtc, false, token).ConfigureAwait(false);
            long count = source.MemberCount;
            long bytes = source.MemberBytes;
            if (source.ValueType == ValueTypeEnum.TimeSeries)
            {
                // Samples, options, and labels; not compaction rules or the source link, as in Redis.
                MemberCountResult copied = await PostgresqlTimeSeriesMethods.CopyAsync(s.Connection, s.Transaction, source.Id, copy.Id, to.Id, destinationKey, s.Now, token).ConfigureAwait(false);
                count = copied.Count;
                bytes = copied.Bytes;
            }
            string sql;
            switch (source.ValueType)
            {
                case ValueTypeEnum.Hash: sql = EngineQueries.CopyHashCounted; break;
                case ValueTypeEnum.List: sql = EngineQueries.CopyList; break;
                case ValueTypeEnum.Set: sql = EngineQueries.CopySet; break;
                case ValueTypeEnum.SortedSet: sql = EngineQueries.CopySortedSet; break;
                case ValueTypeEnum.Stream: sql = EngineQueries.CopyStream; break;
                case ValueTypeEnum.Json: sql = JsonQueries.Copy; break;
                case ValueTypeEnum.TimeSeries: sql = String.Empty; break;
                case ValueTypeEnum.VectorSet: sql = VectorSetQueries.Copy; break;
                case ValueTypeEnum.BloomFilter:
                case ValueTypeEnum.CuckooFilter:
                case ValueTypeEnum.CountMinSketch:
                case ValueTypeEnum.TopK:
                case ValueTypeEnum.TDigest: sql = SketchQueries.Copy; break;
                default: throw new CommandException("ERR COPY of a " + source.ValueType + " is not supported yet");
            }
            if (sql.Length > 0)
            {
            await using (NpgsqlCommand cmd = s.Command(sql))
            {
                cmd.Parameters.AddWithValue("src", source.Id);
                cmd.Parameters.AddWithValue("dst", copy.Id);
                s.AddNow(cmd);
                if (source.ValueType == ValueTypeEnum.Hash || source.ValueType == ValueTypeEnum.Set)
                {
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false))
                        {
                            count = reader.GetInt64(0);
                            bytes = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
                        }
                    }
                }
                else
                {
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            }
            await using (NpgsqlCommand cmd = s.Command(EngineQueries.CopyLabelsAndTags))
            {
                cmd.Parameters.AddWithValue("src", source.Id);
                cmd.Parameters.AddWithValue("dst", copy.Id);
                cmd.Parameters.AddWithValue("dcid", to.Id);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            if (source.EncodingHint != null)
            {
                // The copy keeps the source's encoding state (Redis duplicates the encoding, M10-06).
                await Pg.Structured.SetEncodingHintAsync(s.Connection, s.Transaction, copy.Id, source.EncodingHint, token).ConfigureAwait(false);
                copy.EncodingHint = source.EncodingHint;
            }
            s.Changed(to, copy, count, bytes, command);
        }

        private async Task<string> EncodingAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent e, CancellationToken token)
        {
            switch (e.ValueType)
            {
                case ValueTypeEnum.String:
                    // HyperLogLogs and strings changed in place are raw in Redis.
                    if (e.EncodingHint != null) return "raw";
                    if (e.SizeBytes <= 20)
                    {
                        byte[] value = await s.ReadStringAsync(container, e, token).ConfigureAwait(false);
                        if (IsRedisInteger(value)) return "int";
                    }
                    // Redis 8 embeds the key and an embstr value in one 64-byte allocation: 17 bytes of object header,
                    // the key with a 2-byte sds header, and the value with 4 more, so key plus value must fit in 41 bytes.
                    return e.SizeBytes <= _EmbstrLimit && RedisKeyCodec.GetByteCount(e.Key) + e.SizeBytes <= _EmbeddedKeyAndValue ? "embstr" : "raw";
                case ValueTypeEnum.Hash:
                    {
                        if (String.Equals(e.EncodingHint, ValueEncodingHints.Hashtable, StringComparison.Ordinal)) return "hashtable";
                        long count = 0;
                        long longest = 0;
                        bool ttl = false;
                        await using (NpgsqlCommand cmd = s.Command(EngineQueries.HashEncodingStats))
                        {
                            cmd.Parameters.AddWithValue("id", e.Id);
                            s.AddNow(cmd);
                            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                            {
                                if (await reader.ReadAsync(token).ConfigureAwait(false))
                                {
                                    count = reader.GetInt64(0);
                                    longest = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
                                    ttl = reader.GetBoolean(2);
                                }
                            }
                        }
                        if (count <= _HashListpackEntries && longest <= _ListpackValue) return ttl ? "listpackex" : "listpack";
                        return "hashtable";
                    }
                case ValueTypeEnum.List:
                    {
                        if (String.Equals(e.EncodingHint, ValueEncodingHints.Quicklist, StringComparison.Ordinal)) return "quicklist";
                        return ListBytes(e.MemberCount, e.MemberBytes) <= _ListListpackBytes ? "listpack" : "quicklist";
                    }
                case ValueTypeEnum.Set:
                    {
                        // A set with a member expiry is kept in an expiry-capable encoding (D36).
                        bool expiring = await Pg.Sets.HasExpiryAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                        int level = Math.Max(SetFloor(e.EncodingHint), await SetContentLevelAsync(s, e, expiring, token).ConfigureAwait(false));
                        if (expiring) return level >= 2 ? "hashtable" : "listpackex";
                        if (level == 0) return "intset";
                        return level == 1 ? "listpack" : "hashtable";
                    }
                case ValueTypeEnum.SortedSet:
                    {
                        // Redis 8.12 keeps a sorted set past the listpack limits as a B+ tree (skiplist is transient)
                        // and never converts it back.
                        if (ValueEncodingHints.IsBtree(e.EncodingHint)) return "btree";
                        return await SortedSetOverListpackAsync(s, e, token).ConfigureAwait(false) ? "btree" : "listpack";
                    }
                case ValueTypeEnum.Stream:
                    return "stream";
                default:
                    return "raw";
            }
        }

        /// <summary>
        /// Whether bytes are an integer Redis stores compactly: a canonical decimal (no sign on zero, no leading zeros or
        /// spaces) that fits a 64-bit signed integer.
        /// </summary>
        internal static bool IsRedisInteger(byte[] value)
        {
            if (value.Length == 0 || value.Length > 20) return false;
            int i = 0;
            if (value[0] == (byte)'-')
            {
                if (value.Length == 1) return false;
                i = 1;
            }
            if (value[i] == (byte)'0' && value.Length > i + 1) return false;
            if (value[0] == (byte)'-' && value[1] == (byte)'0') return false;
            for (int j = i; j < value.Length; j++)
            {
                if (value[j] < (byte)'0' || value[j] > (byte)'9') return false;
            }
            return Int64.TryParse(System.Text.Encoding.ASCII.GetString(value), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long _);
        }

        #endregion

        #region Private-Classes-Keys

        private sealed class ScannedKey
        {
            internal string Key { get; }

            internal ValueTypeEnum Type { get; }

            internal long Hash { get; }

            internal ScannedKey(string key, ValueTypeEnum type, long hash)
            {
                Key = key;
                Type = type;
                Hash = hash;
            }
        }

        #endregion
    }
}
