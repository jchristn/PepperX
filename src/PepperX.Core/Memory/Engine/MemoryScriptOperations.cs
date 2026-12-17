namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Scripting;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// Runs scripts in Memory mode. A script holds the write side of its container's gate, or of every container's when it
    /// reaches other databases, takes no other lock, and may then touch any key of what it holds. A script that touches only the
    /// keys it declares holds the locks of those instead, as <c>EXEC</c> does, beside the other operations of its container.
    /// </summary>
    internal sealed class MemoryScriptOperations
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
        /// <param name="engine">The engine, whose views run the scripts' commands.</param>
        internal MemoryScriptOperations(MemoryEngineCore core, MemoryDataTypeEngine engine)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
            _Engine = engine ?? throw new ArgumentNullException(nameof(engine));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IScriptEngine.ScriptExecuteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<ScriptExecutionResult> ScriptExecuteAsync(DataTypeContext context, ScriptExecutionRequest request, CancellationToken token)
        {
            MemoryScriptSession session = new MemoryScriptSession(_Core.Store, context, request);
            if (_Core.InTransaction) return await RunInTransactionAsync(context, request, session, token).ConfigureAwait(false);

            MemoryGateAudit.Begin();
            _Core.EnsureContainer(context.Container);

            MemoryStore store = _Core.Store;
            try
            {
                if (request.ReachesOtherDatabases && request.Containers != null) return await RunInContainersAsync(context, request, session, token).ConfigureAwait(false);
                if (request.ReachesOtherDatabases)
                {
                    using (MemoryAllContainersLock held = await MemoryAllContainersLock.AcquireAsync(store, session, token).ConfigureAwait(false))
                    {
                        return await SettleAndRunAsync(request, session, new MemoryWriteScope(Array.Empty<string>(), true, true), token).ConfigureAwait(false);
                    }
                }

                if (request.TouchesOnlyKeys)
                {
                    try
                    {
                        using MemoryMultiLock held = await LockKeysAsync(context, request, session, token).ConfigureAwait(false);
                        request.ExclusiveReason = TooLarge(_Core.FindContainer(context.Container), request.Keys.Select(k => k.Key).ToList(), request.ReadsWholeValues, request.ReadsElements, request.Writes, request.TextBytes);
                        if (request.ExclusiveReason == null)
                        {
                            MemoryWriteScope scope = new MemoryWriteScope(context.Container.Id, request.Keys);
                            session.IsOverMemoryLimit = await store.Evictor.SettleMemoryAsync(scope, token).ConfigureAwait(false);
                            if (!session.IsOverMemoryLimit || store.EvictionPolicy == EvictionPolicyEnum.NoEviction) return await RunSharedAsync(request, session, scope, token).ConfigureAwait(false);

                            // Alone in the container it can evict any key there.
                            request.ExclusiveReason = "memory is full, and the keys to evict are in use";
                        }
                    }
                    catch (ScriptRestartException)
                    {
                        // The locks are released. It has written nothing.
                        request.ExclusiveReason = "it ran too long, or used too much memory, before its first write";
                    }

                    session = new MemoryScriptSession(store, context, request);
                }

                MemoryContainer container = await EnterAsync(context, session, token).ConfigureAwait(false);
                try
                {
                    return await SettleAndRunAsync(request, session, new MemoryWriteScope(new string[] { container.Id }, true, false), token).ConfigureAwait(false);
                }
                finally
                {
                    container.Gate.ExitWrite();
                }
            }
            finally
            {
                if (IsOverLimit(store)) _ = store.Evictor.StartBackground();
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether the declared keys hold too much for a script that shares its container: it would keep the stripes of its keys,
        /// which other containers use too, for much longer than one command does. Where there are search indexes the limits are lower,
        /// because each write to a hash indexes all of it again. The caller holds the keys' locks.
        /// </summary>
        /// <param name="container">Container, or null.</param>
        /// <param name="keys">Declared keys.</param>
        /// <param name="readsWholeValues">Whether the script's time grows with what its keys hold.</param>
        /// <param name="readsElements">Whether it reads single elements.</param>
        /// <param name="writes">How many writes it can make.</param>
        /// <param name="textBytes">How long the texts can be that it writes, apart from what its keys hold.</param>
        /// <returns>The reason for the script to run alone, or null.</returns>
        internal static string? TooLarge(MemoryContainer? container, IReadOnlyList<string> keys, bool readsWholeValues, bool readsElements, int writes, long textBytes)
        {
            if (container == null) return null;
            bool indexed = container.HasSearchIndexes && writes > 0;
            if (indexed && writes > ScriptSharingLimits.MaxIndexedWrites) return "it can write more than " + ScriptSharingLimits.MaxIndexedWrites + " times in a container with search indexes";
            if (indexed && textBytes > ScriptSharingLimits.MaxIndexedBytes) return "it can write more than " + ScriptSharingLimits.MaxIndexedBytes + " bytes in a container with search indexes";
            if (!readsWholeValues && !readsElements && !indexed) return null;
            long whole = indexed ? textBytes : 0;
            long members = 0;
            foreach (string key in keys)
            {
                if (!container.TryGetEntry(key, out MemoryEntry entry)) continue;
                MemoryValue value = entry.Value;
                if (value.ValueBytes > ScriptSharingLimits.MaxElementBytes) return "a key holds more than " + ScriptSharingLimits.MaxElementBytes + " bytes";
                if (!readsWholeValues && !indexed && entry.ValueType != ValueTypeEnum.String) continue;
                whole += value.ValueBytes;
                members += value.MemberCount;
                if (value is MemoryStreamValue stream) members += stream.PendingCount;
            }

            long most = indexed ? ScriptSharingLimits.MaxIndexedBytes : ScriptSharingLimits.MaxValueBytes;
            if (whole > most) return (indexed ? "its keys and arguments have more than " : "its keys hold more than ") + most + " bytes" + (indexed ? " in a container with search indexes" : String.Empty);
            if (members > ScriptSharingLimits.MaxMembers) return "its keys hold more than " + ScriptSharingLimits.MaxMembers + " members";
            return null;
        }

        #endregion

        #region Private-Methods

        private async Task<MemoryContainer> EnterAsync(DataTypeContext context, MemoryScriptSession session, CancellationToken token)
        {
            while (true)
            {
                MemoryContainer container = _Core.EnsureContainer(context.Container);
                await _Core.EnterWriteAsync(container, token).ConfigureAwait(false);
                if (!container.Removed)
                {
                    container.Gate.SetScriptHold(new MemoryScriptHold(session));
                    return container;
                }

                // Deleted while this caller waited.
                container.Gate.ExitWrite();
            }
        }

        private async Task<ScriptExecutionResult> RunInContainersAsync(DataTypeContext context, ScriptExecutionRequest request, MemoryScriptSession session, CancellationToken token)
        {
            List<string> wanted = new List<string> { context.Container.Id };
            foreach (DataTypeContainer container in request.Containers!) wanted.Add(container.Id);
            while (true)
            {
                _Core.EnsureContainer(context.Container);
                using (MemoryMultiLock held = await _Core.LockAcrossAsync(Array.Empty<DataTypeLockKey>(), wanted, token).ConfigureAwait(false))
                {
                    // A container that is gone stays out of the scope: a script may not use one whose gate it does not hold.
                    List<string> containers = new List<string>();
                    foreach (MemoryContainer container in held.WriteGates)
                    {
                        if (!container.Removed) containers.Add(container.Id);
                    }
                    if (!containers.Contains(context.Container.Id)) continue;
                    MemoryScriptHold hold = new MemoryScriptHold(session);
                    foreach (MemoryContainer container in held.WriteGates) container.Gate.SetScriptHold(hold);
                    return await SettleAndRunAsync(request, session, new MemoryWriteScope(containers, true, false), token).ConfigureAwait(false);
                }
            }
        }

        private async Task<MemoryMultiLock> LockKeysAsync(DataTypeContext context, ScriptExecutionRequest request, MemoryScriptSession session, CancellationToken token)
        {
            // The container's gate, read side, also for a script without keys
            string[] containers = new string[] { context.Container.Id };
            while (true)
            {
                _Core.EnsureContainer(context.Container);
                MemoryMultiLock held = await _Core.LockAcrossAsync(request.Keys, null, token, containers, containers, new MemoryScriptHold(session)).ConfigureAwait(false);
                if (_Core.FindContainer(context.Container) != null) return held;

                // Deleted while this caller waited.
                held.Dispose();
            }
        }

        private async Task<ScriptExecutionResult> RunInTransactionAsync(DataTypeContext context, ScriptExecutionRequest request, MemoryScriptSession session, CancellationToken token)
        {
            MemoryWriteScope? outer = _Core.Scope;
            session.IsOverMemoryLimit = outer != null && outer.IsOverMemoryLimit;
            if (outer != null && outer.IsScript) throw new InvalidOperationException("A script cannot run another script.");
            // The transaction holds the keys of every command in it, and a script's declared keys are among them.
            if (outer != null && request.TouchesOnlyKeys && !request.ReachesOtherDatabases)
                return await RunAsync(request, session, new MemoryWriteScope(context.Container.Id, request.Keys), token).ConfigureAwait(false);
            if (outer == null || !outer.Holds(context.Container.Id) || (request.ReachesOtherDatabases && request.Containers == null && !outer.HoldsEverything))
                throw new InvalidOperationException("A script in a transaction needs the write gate of every container it may touch, and the transaction does not hold it.");
            List<string> containers = new List<string> { context.Container.Id };
            foreach (DataTypeContainer container in request.Containers ?? Array.Empty<DataTypeContainer>())
            {
                if (outer.Holds(container.Id)) containers.Add(container.Id);
            }
            return await RunAsync(request, session, new MemoryWriteScope(containers, true, request.ReachesOtherDatabases && request.Containers == null), token).ConfigureAwait(false);
        }

        private async Task<ScriptExecutionResult> RunSharedAsync(ScriptExecutionRequest request, MemoryScriptSession session, MemoryWriteScope scope, CancellationToken token)
        {
            session.CanRestart = true;
            scope.DefersLookups = true;
            ScriptExecutionResult result;
            try
            {
                result = await RunAsync(request, session, scope, token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not ScriptRestartException)
            {
                scope.RecordLookups(_Core.Store.Statistics);
                throw;
            }

            scope.RecordLookups(_Core.Store.Statistics);
            return result;
        }

        private async Task<ScriptExecutionResult> SettleAndRunAsync(ScriptExecutionRequest request, MemoryScriptSession session, MemoryWriteScope scope, CancellationToken token)
        {
            session.IsOverMemoryLimit = await _Core.Store.Evictor.SettleMemoryAsync(scope, token).ConfigureAwait(false);
            return await RunAsync(request, session, scope, token).ConfigureAwait(false);
        }

        private async Task<ScriptExecutionResult> RunAsync(ScriptExecutionRequest request, MemoryScriptSession session, MemoryWriteScope scope, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            session.Start(_Engine.CreateTransactionView(scope), scope);
            CommandReply reply;
            bool raised = false;
            try
            {
                reply = await request.Body(session, token).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                reply = CommandReply.Error(e.Message);
                raised = true;
            }
            catch (ScriptAbortedException e)
            {
                session.Abort(e);
                reply = CommandReply.Nil;
            }
            finally
            {
                await session.EndAsync().ConfigureAwait(false);
            }

            session.ThrowIfFaulted();
            return new ScriptExecutionResult(reply, session.HasWritten) { RaisedError = raised, Commands = session.Commands };
        }

        private static bool IsOverLimit(MemoryStore store)
        {
            return store.EvictionPolicy != EvictionPolicyEnum.NoEviction && store.Accountant.UsedBytes > store.MaxMemoryBytes;
        }

        #endregion
    }
}
