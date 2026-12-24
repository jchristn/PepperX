namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// Memory-mode transactions (<see cref="IDataTypeTransactionEngine"/>, D10): the batch takes the gates of every
    /// container it touches (the write side for a container with a queued container-wide command, the read side
    /// otherwise, in container-id order) and the stripes of every key it names or watches (ascending), compares the
    /// watches under those locks, and runs each command in order through a lock-free view of the engine. A runtime
    /// error becomes that command's reply and later commands still run, as in Redis; nothing is rolled back.
    /// </summary>
    internal sealed class MemoryTransactionOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;
        private readonly MemoryDataTypeEngine _Engine;

        private const int _MaxLockAttempts = 4;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        /// <param name="engine">The engine whose transaction view runs the commands.</param>
        internal MemoryTransactionOperations(MemoryEngineCore core, MemoryDataTypeEngine engine)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
            _Engine = engine ?? throw new ArgumentNullException(nameof(engine));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IDataTypeTransactionEngine.TransactionExecuteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<DataTypeTransactionResult> TransactionExecuteAsync(DataTypeContext context, DataTypeTransactionRequest request, CancellationToken token)
        {
            DataTypeTransactionResult result = new DataTypeTransactionResult();
            List<DataTypeLockKey> keys = request.GetLockKeys();
            await AddCrossDatabaseKeysAsync(request, keys, token).ConfigureAwait(false);
            List<string> wide = request.GetContainerWideContainerIds();
            await AddFlushAllContainersAsync(request, wide, token).ConfigureAwait(false);

            // Every container the batch names must exist before its gate can be taken; a queued write creates its
            // container (P1), and a watch on a missing container simply sees a missing key.
            // A command without keys (the search commands) still needs the read side of its container's gate, so that it
            // does not run beside a script.
            List<string> touched = new List<string>();
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                if (entry.Command.MayWrite) _Core.EnsureContainer(entry.Context.Container);
                if (!touched.Contains(entry.Context.Container.Id)) touched.Add(entry.Context.Container.Id);
            }

            await AddScriptContainersAsync(request, wide, token).ConfigureAwait(false);
            AddSearchContainers(request, wide);

            // Redis settles once, before EXEC, whether the scripts in it may use more memory.
            bool settles = !_Core.InTransaction && HasScript(request);

            MemoryGateAudit.Begin();
            bool everywhere = !_Core.InTransaction && ReachesOtherDatabases(request);
            MemoryRoomWait? room = settles && WaitsForMemory(request) ? request.Room ?? new MemoryRoomWait(_Core.Store.Evictor) : null;
            while (true)
            {
                bool ran = everywhere
                    ? await RunEverywhereAsync(request, result, settles, room, token).ConfigureAwait(false)
                    : await RunLockedAsync(request, result, keys, wide, touched, settles, room, token).ConfigureAwait(false);
                if (ran) return result;

                // The keys to evict are in use. Nobody waits for this transaction meanwhile.
                await room!.WaitAsync(request.Slot, token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        // These hold what the batch needs and run it. They return false, and have done nothing, when the caller has to wait for memory.
        private async Task<bool> RunEverywhereAsync(DataTypeTransactionRequest request, DataTypeTransactionResult result, bool settles, MemoryRoomWait? room, CancellationToken token)
        {
            // A script that may use any database needs every gate, and then no command needs a lock of its own.
            MemoryWriteScope everything = new MemoryWriteScope(Array.Empty<string>(), false, true);
            MemoryDataTypeEngine all = _Engine.CreateTransactionView(everything);
            using (MemoryAllContainersLock held = await MemoryAllContainersLock.AcquireAsync(_Core.Store, null, token).ConfigureAwait(false))
            {
                if (!TrySettle(everything, settles, room)) return false;
                await RunAsync(all, request, result, token).ConfigureAwait(false);
                return true;
            }
        }

        private async Task<bool> RunLockedAsync(DataTypeTransactionRequest request, DataTypeTransactionResult result, List<DataTypeLockKey> keys, List<string> wide, List<string> touched, bool settles, MemoryRoomWait? room, CancellationToken token)
        {
            using (MemoryMultiLock held = await LockAsync(request, keys, wide, touched, token).ConfigureAwait(false))
            {
                // After the locks are taken, because that may add to the containers that are held as a whole.
                MemoryWriteScope scope = new MemoryWriteScope(wide, false, false);
                MemoryDataTypeEngine view = _Core.InTransaction ? _Engine : _Engine.CreateTransactionView(scope);
                if (!_Core.InTransaction) MarkScripts(request);
                if (!TrySettle(scope, settles, room)) return false;
                await RunAsync(view, request, result, token).ConfigureAwait(false);
                return true;
            }
        }

        private bool TrySettle(MemoryWriteScope scope, bool settles, MemoryRoomWait? room)
        {
            if (!settles) return true;
            MemoryRoomEnum settled = room == null ? _Core.Store.Evictor.MakeRoom(scope) : room.TrySettle(scope);
            if (settled == MemoryRoomEnum.Busy && room != null) return false;
            scope.IsOverMemoryLimit = settled != MemoryRoomEnum.Available;
            return true;
        }

        private async Task RunAsync(MemoryDataTypeEngine view, DataTypeTransactionRequest request, DataTypeTransactionResult result, CancellationToken token)
        {
            foreach (DataTypeWatch watch in request.Watches)
            {
                KeyVersionResult current = CurrentVersion(watch.Container, watch.Key);
                if (!watch.IsUnchanged(current))
                {
                    result.Executed = false;
                    return;
                }
            }

            result.Executed = true;
            DateTime now = _Core.ClockUtc;
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                // One clock for the whole EXEC, as Redis freezes time for a transaction.
                DataTypeContext entryContext = entry.Context;
                if (!entryContext.NowUtc.HasValue)
                {
                    entryContext = entry.Context.Clone();
                    entryContext.NowUtc = now;
                }

                CommandReply reply;
                try
                {
                    reply = await entry.Command.ExecuteAsync(view, entryContext, token).ConfigureAwait(false);
                }
                catch (CommandException e)
                {
                    reply = CommandReply.Error(e.Message);
                }
                catch (Exception e) when (KeyCommandErrors.IsKeyError(e))
                {
                    reply = CommandReply.Error(KeyCommandErrors.TextOf(e)!);
                }
                catch (InsufficientStorageException)
                {
                    reply = CommandReply.Error(RedisErrors.OutOfMemory);
                }

                result.Replies.Add(reply);
            }
        }

        private static bool ReachesOtherDatabases(DataTypeTransactionRequest request)
        {
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                if (entry.Command.ReachesOtherDatabases && entry.Context.Scripts?.Resolver == null) return true;
            }

            return false;
        }

        private void MarkScripts(DataTypeTransactionRequest request)
        {
            // Callers that wait for this container then get BUSY, as they do for a script on its own.
            MemoryScriptHold? hold = null;
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                if (entry.Command is not ScriptCommand || !entry.Command.IsContainerWide) continue;
                hold ??= new MemoryScriptHold(null);
                _Core.FindContainer(entry.Context.Container)?.Gate.SetScriptHold(hold);
            }
        }

        private async Task<MemoryMultiLock> LockAsync(DataTypeTransactionRequest request, List<DataTypeLockKey> keys, List<string> wide, List<string> touched, CancellationToken token)
        {
            if (_Core.InTransaction) return await _Core.LockAcrossAsync(keys, wide, token, touched).ConfigureAwait(false);
            for (int attempt = 0; ; attempt++)
            {
                AddLinkedSeries(keys, wide, false, attempt >= _MaxLockAttempts);
                List<string> sharing = SharingContainers(request, wide);
                MemoryScriptHold? hold = sharing.Count > 0 ? new MemoryScriptHold(null) : null;
                MemoryMultiLock held = await _Core.LockAcrossAsync(keys, wide, token, touched, sharing, hold).ConfigureAwait(false);
                try
                {
                    if (!AnyRemoved(request) && !AddLinkedSeries(keys, wide, true, false) && !AddLargeScripts(request, wide)) return held;
                }
                catch (Exception)
                {
                    held.Dispose();
                    throw;
                }

                // What has to be locked changed while the batch waited, or a container was deleted. Queued writes would create
                // it again without its gate, so create it now and take the locks again.
                held.Dispose();
                foreach (DataTypeTransactionEntry entry in request.Entries)
                {
                    if (entry.Command.MayWrite) _Core.EnsureContainer(entry.Context.Container);
                }
            }
        }

        // RENAME, RESTORE, and the commands on time series also change the series that compaction rules link to their keys. Adds
        // those to the keys and returns whether any was missing. A container whose links keep changing is taken as a whole.
        private bool AddLinkedSeries(List<DataTypeLockKey> keys, List<string> wide, bool locked, bool giveUp)
        {
            bool added = false;
            List<string> containers = new List<string>();
            foreach (DataTypeLockKey key in keys)
            {
                if (!containers.Contains(key.ContainerId) && !wide.Contains(key.ContainerId)) containers.Add(key.ContainerId);
            }

            foreach (string id in containers)
            {
                MemoryContainer? container = _Core.Store.GetContainer(id);
                if (container == null || !container.HasTimeSeriesIndex) continue;
                if (giveUp)
                {
                    wide.Add(id);
                    added = true;
                    continue;
                }

                List<string> names = new List<string>();
                foreach (DataTypeLockKey key in keys)
                {
                    if (String.Equals(key.ContainerId, id, StringComparison.Ordinal)) names.Add(key.Key);
                }

                int known = names.Count;
                MemoryTimeSeriesOperations.Expand(container, names, locked, _Core);
                for (int i = known; i < names.Count; i++) keys.Add(new DataTypeLockKey(id, names[i]));
                added = added || names.Count > known;
            }

            return added;
        }

        private static List<string> SharingContainers(DataTypeTransactionRequest request, List<string> wide)
        {
            List<string> containers = new List<string>();
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                string id = entry.Context.Container.Id;
                if (entry.Command is ScriptCommand && !wide.Contains(id) && !containers.Contains(id)) containers.Add(id);
            }

            return containers;
        }

        // The caller holds the locks. Returns whether a script has to run alone in its container after all.
        private bool AddLargeScripts(DataTypeTransactionRequest request, List<string> wide)
        {
            bool added = false;
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                ScriptCommand? script = entry.Command as ScriptCommand;
                if (script == null || !script.IsShared || script.Prepared == null) continue;
                string id = entry.Context.Container.Id;
                string? reason = wide.Contains(id) ? null : MemoryScriptOperations.TooLarge(_Core.FindContainer(entry.Context.Container), script.Keys, script.Prepared.Code.ReadsWholeValues, script.Prepared.Code.ReadsElements, script.Prepared.Code.Writes, ScriptSharingLimits.TextBytes(script.Prepared.Code, script.Script.Arguments));
                if (reason == null) continue;
                script.ExclusiveReason = reason;
                wide.Add(id);
                added = true;
            }

            return added;
        }

        private static bool HasScript(DataTypeTransactionRequest request)
        {
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                if (entry.Command is ScriptCommand) return true;
            }

            return false;
        }

        private static bool WaitsForMemory(DataTypeTransactionRequest request)
        {
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                if (entry.Command is ScriptCommand script && script.WaitsForMemory) return true;
            }

            return false;
        }

        private static void AddSearchContainers(DataTypeTransactionRequest request, List<string> wide)
        {
            // An index shows what others write to any key, also what a script has not finished.
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                string name = entry.Command.Name;
                if (!name.StartsWith("FT.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("FT.SUG", StringComparison.OrdinalIgnoreCase) || name.StartsWith("FT.CONFIG", StringComparison.OrdinalIgnoreCase)) continue;
                if (!wide.Contains(entry.Context.Container.Id)) wide.Add(entry.Context.Container.Id);
            }
        }

        private bool AnyRemoved(DataTypeTransactionRequest request)
        {
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                if (entry.Command.MayWrite && _Core.FindContainer(entry.Context.Container) == null) return true;
            }

            return false;
        }

        private KeyVersionResult CurrentVersion(DataTypeContainer container, string key)
        {
            KeyVersionResult version = new KeyVersionResult();
            MemoryEntry? entry = _Core.Lookup(_Core.FindContainer(container), key);
            if (entry == null) return version;
            version.Exists = true;
            version.ExtentId = entry.ExtentId;
            version.Version = entry.Version;
            version.ValueType = entry.ValueType;
            return version;
        }

        private static async Task AddFlushAllContainersAsync(DataTypeTransactionRequest request, List<string> wide, CancellationToken token)
        {
            // FLUSHALL inside EXEC empties every RESP database, so the batch takes each one's write gate up front, in
            // container order with the rest, rather than FLUSHALL taking them later while the batch holds others.
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                if (!String.Equals(entry.Command.Name, "FLUSHALL", StringComparison.Ordinal)) continue;
                if (entry.Context.ContainerResolver == null) continue;
                IReadOnlyList<DataTypeContainer> listed = await entry.Context.ContainerResolver.ListDatabasesAsync(token).ConfigureAwait(false);
                foreach (DataTypeContainer container in listed)
                {
                    if (!wide.Contains(container.Id)) wide.Add(container.Id);
                }
            }
        }

        private static async Task AddScriptContainersAsync(DataTypeTransactionRequest request, List<string> wide, CancellationToken token)
        {
            // A script that may use other databases, but only those that its caller lists.
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                IDataTypeContainerResolver? resolver = entry.Context.Scripts?.Resolver;
                if (resolver == null || !entry.Command.ReachesOtherDatabases) continue;
                foreach (DataTypeContainer container in await resolver.ListDatabasesAsync(token).ConfigureAwait(false))
                {
                    if (!wide.Contains(container.Id)) wide.Add(container.Id);
                }
            }
        }

        private async Task AddCrossDatabaseKeysAsync(DataTypeTransactionRequest request, List<DataTypeLockKey> keys, CancellationToken token)
        {
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                KeyCopyRequest? copy = entry.Command.Request as KeyCopyRequest;
                if (copy != null && copy.DestinationDatabase.HasValue)
                {
                    DataTypeContainer target = await TryResolveAsync(entry.Context, copy.DestinationDatabase.Value, token).ConfigureAwait(false) ?? entry.Context.Container;
                    _Core.EnsureContainer(target);
                    DataTypeLockKey extra = new DataTypeLockKey(target.Id, copy.Destination);
                    if (!keys.Contains(extra)) keys.Add(extra);
                    continue;
                }

                KeyMoveRequest? move = entry.Command.Request as KeyMoveRequest;
                if (move != null)
                {
                    DataTypeContainer target = await TryResolveAsync(entry.Context, move.DestinationDatabase, token).ConfigureAwait(false) ?? entry.Context.Container;
                    _Core.EnsureContainer(target);
                    DataTypeLockKey extra = new DataTypeLockKey(target.Id, move.Key);
                    if (!keys.Contains(extra)) keys.Add(extra);
                }
            }
        }

        private async Task<DataTypeContainer?> TryResolveAsync(DataTypeContext context, int databaseIndex, CancellationToken token)
        {
            try
            {
                return await _Core.ResolveDatabaseAsync(context, databaseIndex, token).ConfigureAwait(false);
            }
            catch (CommandException)
            {
                return null;
            }
        }

        #endregion
    }
}
