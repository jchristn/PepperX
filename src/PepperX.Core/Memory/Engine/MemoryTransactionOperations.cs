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
            MemoryDataTypeEngine view = _Core.InTransaction ? _Engine : _Engine.CreateTransactionView();

            List<DataTypeLockKey> keys = request.GetLockKeys();
            await AddCrossDatabaseKeysAsync(request, keys, token).ConfigureAwait(false);
            List<string> wide = request.GetContainerWideContainerIds();

            // Every container the batch names must exist before its gate can be taken; a queued write creates its
            // container (P1), and a watch on a missing container simply sees a missing key.
            foreach (DataTypeTransactionEntry entry in request.Entries)
            {
                if (entry.Command.Spec.IsWrite) _Core.EnsureContainer(entry.Context.Container);
            }

            using (MemoryMultiLock held = await _Core.LockAcrossAsync(keys, wide, token).ConfigureAwait(false))
            {
                foreach (DataTypeWatch watch in request.Watches)
                {
                    KeyVersionResult current = CurrentVersion(watch.Container, watch.Key);
                    if (!watch.IsUnchanged(current))
                    {
                        result.Executed = false;
                        return result;
                    }
                }

                result.Executed = true;
                foreach (DataTypeTransactionEntry entry in request.Entries)
                {
                    CommandReply reply;
                    try
                    {
                        reply = await entry.Command.ExecuteAsync(view, entry.Context, token).ConfigureAwait(false);
                    }
                    catch (CommandException e)
                    {
                        reply = CommandReply.Error(e.Message);
                    }
                    catch (InsufficientStorageException)
                    {
                        reply = CommandReply.Error(RedisErrors.OutOfMemory);
                    }

                    result.Replies.Add(reply);
                }
            }

            return result;
        }

        #endregion

        #region Private-Methods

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
