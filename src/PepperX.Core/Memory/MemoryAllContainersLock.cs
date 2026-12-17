namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Scripting;

    /// <summary>
    /// Every container's gate, held on the write side for a script that may touch any database. A container created while
    /// the lock is held is born with its gate held by the script, so creating it does not wait but using it does.
    /// Gates are waited for in ascending container-id order. One script at a time holds this lock or acquires it.
    /// </summary>
    internal sealed class MemoryAllContainersLock : IDisposable
    {
        #region Private-Members

        private readonly MemoryStore _Store;
        private readonly IScriptSession? _Session;

        // Changed by the acquiring caller until the lock is registered with the store, then only under the store's
        // container lock.
        private readonly Dictionary<string, MemoryContainer> _Held = new Dictionary<string, MemoryContainer>(StringComparer.Ordinal);
        private string _Highest = String.Empty;
        private bool _HoldsTurn = false;
        private bool _Released = false;

        #endregion

        #region Constructors-and-Factories

        private MemoryAllContainersLock(MemoryStore store, IScriptSession? session)
        {
            _Store = store;
            _Session = session;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Take every container's gate.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="session">The script the gates are held for, or null for a transaction with scripts.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock; dispose it.</returns>
        /// <exception cref="ScriptBusyException">Another script held a gate for too long; nothing is held.</exception>
        internal static async Task<MemoryAllContainersLock> AcquireAsync(MemoryStore store, IScriptSession? session, CancellationToken token)
        {
            MemoryAllContainersLock held = new MemoryAllContainersLock(store, session);
            try
            {
                await held.AcquireAsync(token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                held.Dispose();
                throw;
            }

            return held;
        }

        /// <summary>
        /// Whether a container's gate is held by this lock.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <returns>True when held.</returns>
        internal bool Holds(MemoryContainer container)
        {
            MemoryContainer? held;
            return _Held.TryGetValue(container.Id, out held) && ReferenceEquals(held, container);
        }

        /// <summary>
        /// Take the gate of a container nobody uses, without waiting.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <returns>True when taken.</returns>
        internal bool TryAdd(MemoryContainer container)
        {
            if (!container.Gate.TryEnterWrite()) return false;
            Add(container);
            return true;
        }

        /// <summary>
        /// Release every gate. Idempotent.
        /// </summary>
        public void Dispose()
        {
            if (_Released) return;
            _Released = true;
            ReleaseGates();
            if (_HoldsTurn) _Store.AllContainersGate.ExitWrite();
        }

        #endregion

        #region Private-Methods

        private async Task AcquireAsync(CancellationToken token)
        {
            if (!await _Store.AllContainersGate.EnterWriteAsync(_Store.BusyReplyThreshold, token).ConfigureAwait(false)) throw new ScriptBusyException(_Store.AllContainersGate.ScriptHold?.IsFunction ?? false);
            _HoldsTurn = true;
            _Store.AllContainersGate.SetScriptHold(new MemoryScriptHold(_Session));

            List<MemoryContainer> wanted = Ordered(_Store.GetContainers());
            while (true)
            {
                foreach (MemoryContainer container in wanted) await EnterAsync(container, token).ConfigureAwait(false);

                MemoryContainer? busy = _Store.TryHoldAllContainers(this);
                if (busy == null) return;
                if (String.CompareOrdinal(busy.Id, _Highest) > 0)
                {
                    wanted = new List<MemoryContainer> { busy };
                    continue;
                }

                // Created meanwhile, already in use, and before a gate held here: waiting for it out of order could
                // deadlock. Nothing has run yet, so start over.
                ReleaseGates();
                wanted = Ordered(_Store.GetContainers());
            }
        }

        private async Task EnterAsync(MemoryContainer container, CancellationToken token)
        {
            if (!await container.Gate.EnterWriteAsync(_Store.BusyReplyThreshold, token).ConfigureAwait(false)) throw new ScriptBusyException(container.Gate.ScriptHold?.IsFunction ?? false);
            if (container.Removed)
            {
                container.Gate.ExitWrite();
                return;
            }

            Add(container);
        }

        private void Add(MemoryContainer container)
        {
            container.Gate.SetScriptHold(new MemoryScriptHold(_Session));
            _Held[container.Id] = container;
            if (String.CompareOrdinal(container.Id, _Highest) > 0) _Highest = container.Id;
        }

        private void ReleaseGates()
        {
            _Store.ReleaseAllContainers(this);
            foreach (MemoryContainer container in _Held.Values) container.Gate.ExitWrite();
            _Held.Clear();
            _Highest = String.Empty;
        }

        private static List<MemoryContainer> Ordered(List<MemoryContainer> containers)
        {
            containers.Sort((a, b) => String.CompareOrdinal(a.Id, b.Id));
            return containers;
        }

        #endregion
    }
}
