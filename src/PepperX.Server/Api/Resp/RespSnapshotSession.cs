namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Resp;
    using PepperX.Core.Services;

    /// <summary>
    /// A RESP connection's read-only view of one snapshot (<c>PEPPERX.SNAPSHOT.SELECT</c>, SNAPSHOTS_AND_CLONES_PLAN.md S6).
    /// A read command runs on a scratch in-memory engine that holds only the keys the command names, loaded from the
    /// snapshot just before it runs, so every read command answers exactly as it does on live data. <c>SCAN</c>,
    /// <c>KEYS</c>, <c>DBSIZE</c>, and <c>RANDOMKEY</c> are answered from the snapshot's entries. Writes answer
    /// <c>READONLY</c>. Thread safety: used by one connection at a time.
    /// </summary>
    internal sealed class RespSnapshotSession : IDisposable
    {
        #region Internal-Members

        /// <summary>
        /// The error a write answers in a snapshot session.
        /// </summary>
        internal const string ReadOnlyError = "READONLY You can't write against a read only snapshot. Use PEPPERX.SNAPSHOT.SELECT NONE to return to live data.";

        /// <summary>
        /// The snapshot.
        /// </summary>
        internal Snapshot Snapshot { get; }

        /// <summary>
        /// The container name the snapshot was selected by.
        /// </summary>
        internal string ContainerName { get; }

        #endregion

        #region Private-Members

        private const int MaxScanCursors = 64;
        private readonly SnapshotService _Snapshots;
        private readonly MemoryStore _Store;
        private readonly MemoryDataTypeEngine _Engine;
        private readonly DataTypeContainer _Container;
        private readonly Dictionary<long, string> _Cursors = new Dictionary<long, string>();
        private long _NextCursor = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="snapshots">Snapshot service.</param>
        /// <param name="snapshot">Ready snapshot.</param>
        /// <param name="containerName">Container name it was selected by.</param>
        internal RespSnapshotSession(SnapshotService snapshots, Snapshot snapshot, string containerName)
        {
            _Snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
            Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            ContainerName = containerName ?? throw new ArgumentNullException(nameof(containerName));
            _Store = new MemoryStore();
            Container model = new Container { Id = "snapshot-view", Name = "snapshot-view" };
            _Store.CreateContainer(model);
            _Engine = new MemoryDataTypeEngine(_Store, null, false);
            _Container = new DataTypeContainer(model.Id, model.Name);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run one data-type command against the snapshot.
        /// </summary>
        /// <param name="command">Parsed command.</param>
        /// <param name="live">The connection's context, for its protocol and flags.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        internal async Task<CommandReply> ExecuteAsync(DataTypeCommand command, DataTypeContext live, CancellationToken token)
        {
            if (command.MayWrite) return CommandReply.Error(ReadOnlyError);
            if (command.ReachesOtherDatabases) return CommandReply.Error("ERR this command reaches other databases, which a snapshot session cannot");
            string name = command.Name.ToUpperInvariant();
            if (command.IsContainerWide)
            {
                switch (name)
                {
                    case "DBSIZE": return CommandReply.Int(await CountAsync(token).ConfigureAwait(false));
                    case "KEYS": return await KeysAsync(command, token).ConfigureAwait(false);
                    case "SCAN": return await ScanAsync(command, token).ConfigureAwait(false);
                    case "RANDOMKEY": return await RandomKeyAsync(token).ConfigureAwait(false);
                    default: return CommandReply.Error("ERR " + name + " is not available in a snapshot session");
                }
            }

            DataTypeContext context = live.Clone(_Container);
            context.ContainerResolver = null;
            context.CanBlock = false;
            context.NoTouch = true;
            await ExecuteScratchAsync(DataTypeCommandParser.Parse("FLUSHDB"), context, token).ConfigureAwait(false);
            foreach (string key in new HashSet<string>(command.Keys, StringComparer.Ordinal))
            {
                await LoadAsync(key, context, token).ConfigureAwait(false);
            }
            return await command.ExecuteAsync(_Engine, context, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Engine.Dispose();
            _Store.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task LoadAsync(string key, DataTypeContext context, CancellationToken token)
        {
            BackupObjectRecord? record = await _Snapshots.ReadEntryAsync(Snapshot, key, null, token).ConfigureAwait(false);
            if (record == null || record.IsDeleteMarker || record.State != ExtentStateEnum.Active) return;
            if (record.ValueType == ValueTypeEnum.String)
            {
                byte[] payload;
                await using (ObjectReadHandle handle = await _Snapshots.OpenStringAsync(record, token).ConfigureAwait(false))
                using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
                {
                    await handle.Payload.CopyToAsync(ms, token).ConfigureAwait(false);
                    payload = ms.ToArray();
                }
                List<ReadOnlyMemory<byte>> set = new List<ReadOnlyMemory<byte>> { "SET"u8.ToArray(), RedisKeyCodec.Encode(key), payload };
                if (record.ExpiresUtc.HasValue)
                {
                    set.Add("PXAT"u8.ToArray());
                    set.Add(System.Text.Encoding.ASCII.GetBytes(new DateTimeOffset(record.ExpiresUtc.Value).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));
                }
                await ExecuteScratchAsync(DataTypeCommandParser.Parse(set), context, token).ConfigureAwait(false);
                return;
            }

            ValueEnvelope value = await _Snapshots.ReadValueAsync(record, token).ConfigureAwait(false);
            await _Engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = key, Envelope = value, ExpiresUtc = record.ExpiresUtc, NoDefaultTtl = true }, token).ConfigureAwait(false);
        }

        private async Task ExecuteScratchAsync(DataTypeCommand command, DataTypeContext context, CancellationToken token)
        {
            CommandReply reply = await command.ExecuteAsync(_Engine, context, token).ConfigureAwait(false);
            if (reply.IsError) throw new InvalidOperationException("Loading the snapshot view failed: " + reply.AsString());
        }

        private async Task<long> CountAsync(CancellationToken token)
        {
            long count = 0;
            string? after = null;
            while (true)
            {
                (List<BackupObjectRecord> records, bool end) = await _Snapshots.ListCurrentAsync(Snapshot, null, after, null, 1000, token).ConfigureAwait(false);
                count += records.Count;
                if (end || records.Count == 0) return count;
                after = records[records.Count - 1].Key;
            }
        }

        private async Task<CommandReply> KeysAsync(DataTypeCommand command, CancellationToken token)
        {
            byte[] pattern = ((KeyPatternRequest)command.Request).Pattern;
            List<CommandReply> keys = new List<CommandReply>();
            string? after = null;
            while (true)
            {
                (List<BackupObjectRecord> records, bool end) = await _Snapshots.ListCurrentAsync(Snapshot, null, after, null, 1000, token).ConfigureAwait(false);
                foreach (BackupObjectRecord r in records)
                {
                    byte[] raw = RedisKeyCodec.Encode(r.Key);
                    if (GlobPattern.IsMatch(pattern, raw)) keys.Add(CommandReply.Bulk(raw));
                }
                if (end || records.Count == 0) return CommandReply.Arr(keys.ToArray());
                after = records[records.Count - 1].Key;
            }
        }

        private async Task<CommandReply> RandomKeyAsync(CancellationToken token)
        {
            long count = await CountAsync(token).ConfigureAwait(false);
            if (count == 0) return CommandReply.Nil;
            long pick = Random.Shared.NextInt64(count);
            string? after = null;
            while (true)
            {
                (List<BackupObjectRecord> records, bool end) = await _Snapshots.ListCurrentAsync(Snapshot, null, after, null, 1000, token).ConfigureAwait(false);
                if (pick < records.Count) return CommandReply.Bulk(RedisKeyCodec.Encode(records[(int)pick].Key));
                pick -= records.Count;
                if (end || records.Count == 0) return CommandReply.Nil;
                after = records[records.Count - 1].Key;
            }
        }

        private async Task<CommandReply> ScanAsync(DataTypeCommand command, CancellationToken token)
        {
            KeyScanRequest scan = (KeyScanRequest)command.Request;
            string? after = null;
            if (scan.Cursor != 0)
            {
                // A cursor this session did not hand out (or no longer remembers) ends the scan, as an unknown
                // cursor does in Redis.
                if (scan.Cursor > long.MaxValue || !_Cursors.Remove((long)scan.Cursor, out after)) return ScanReply(0, new List<CommandReply>());
            }

            List<CommandReply> keys = new List<CommandReply>();
            int count = (int)Math.Clamp(scan.Count, 1, 1000);
            (List<BackupObjectRecord> records, bool end) = await _Snapshots.ListCurrentAsync(Snapshot, null, after, null, count, token).ConfigureAwait(false);
            foreach (BackupObjectRecord r in records)
            {
                byte[] raw = RedisKeyCodec.Encode(r.Key);
                if (scan.Pattern != null && !GlobPattern.IsMatch(scan.Pattern, raw)) continue;
                if (scan.TypeName != null && !String.Equals(RedisTypeName(r.ValueType), scan.TypeName, StringComparison.OrdinalIgnoreCase)) continue;
                keys.Add(CommandReply.Bulk(raw));
            }
            if (end || records.Count == 0) return ScanReply(0, keys);
            if (_Cursors.Count >= MaxScanCursors) _Cursors.Clear();
            long next = ++_NextCursor;
            _Cursors[next] = records[records.Count - 1].Key;
            return ScanReply(next, keys);
        }

        private static CommandReply ScanReply(long cursor, List<CommandReply> keys)
        {
            return CommandReply.Arr(CommandReply.Bulk(cursor.ToString(CultureInfo.InvariantCulture)), CommandReply.Arr(keys.ToArray()));
        }

        private static string RedisTypeName(ValueTypeEnum type)
        {
            switch (type)
            {
                case ValueTypeEnum.String: return "string";
                case ValueTypeEnum.Hash: return "hash";
                case ValueTypeEnum.List: return "list";
                case ValueTypeEnum.Set: return "set";
                case ValueTypeEnum.SortedSet: return "zset";
                case ValueTypeEnum.Stream: return "stream";
                default: return type.ToString().ToLowerInvariant();
            }
        }

        #endregion

    }
}
