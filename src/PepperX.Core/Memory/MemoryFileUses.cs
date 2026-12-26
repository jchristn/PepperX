namespace PepperX.Core.Memory
{
    using System;
    using System.Threading;

    /// <summary>
    /// Whether file clients use an object now, asked of the services that keep the opens, locks, and buffered writes. An object a client
    /// has open keeps its content when its last name goes (F26), and eviction leaves an object in use alone (FP19.2). A question takes
    /// no lock of the store, so it can be asked while holding one.
    /// </summary>
    /// <remarks>
    /// Thread safety: safe for concurrent use.
    /// </remarks>
    internal sealed class MemoryFileUses
    {
        #region Internal-Members

        /// <summary>
        /// Accounted bytes of a client, open, lock, caching grant, or handle.
        /// </summary>
        internal const long StateItemBytes = 512;

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private Func<string, long, bool>[] _Opens = Array.Empty<Func<string, long, bool>>();
        private Func<string, long, bool>[] _Uses = Array.Empty<Func<string, long, bool>>();
        private readonly MemoryAccountant _Accountant;
        private long _StateBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with nothing to ask.
        /// </summary>
        /// <param name="accountant">The store's accountant.</param>
        internal MemoryFileUses(MemoryAccountant accountant)
        {
            _Accountant = accountant ?? throw new ArgumentNullException(nameof(accountant));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Ask a service from now on.
        /// </summary>
        /// <param name="isOpen">Whether a client has the object (container ID, object ID) open, or null.</param>
        /// <param name="isUsed">Whether a client holds something else on it: a lock, or bytes not committed yet; or null.</param>
        internal void Add(Func<string, long, bool>? isOpen, Func<string, long, bool>? isUsed)
        {
            lock (_Sync)
            {
                if (isOpen != null) Volatile.Write(ref _Opens, With(_Opens, isOpen));
                if (isUsed != null) Volatile.Write(ref _Uses, With(_Uses, isUsed));
            }
        }

        /// <summary>
        /// Stop asking a service.
        /// </summary>
        /// <param name="ask">What <see cref="Add"/> was given.</param>
        internal void Remove(Func<string, long, bool> ask)
        {
            ArgumentNullException.ThrowIfNull(ask);
            lock (_Sync)
            {
                Volatile.Write(ref _Opens, Array.FindAll(_Opens, held => held != ask));
                Volatile.Write(ref _Uses, Array.FindAll(_Uses, held => held != ask));
            }
        }

        /// <summary>
        /// Whether a client has an object open over NFS or SMB.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>True when one has.</returns>
        internal bool IsOpen(string containerId, long objectId)
        {
            return objectId > 0 && Any(Volatile.Read(ref _Opens), containerId, objectId);
        }

        /// <summary>
        /// Whether a client has an object open or locked, or has written bytes to it that are not committed.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>True when one has.</returns>
        internal bool IsUsed(string containerId, long objectId)
        {
            return objectId > 0 && (IsOpen(containerId, objectId) || Any(Volatile.Read(ref _Uses), containerId, objectId));
        }

        /// <summary>
        /// Count the clients, opens, locks, and grants against the memory limit. They are counted without admission: refusing a close or
        /// a lock for lack of memory would help nobody.
        /// </summary>
        /// <param name="items">How many there are.</param>
        internal void CountState(long items)
        {
            lock (_Sync)
            {
                long bytes = Math.Max(0, items) * StateItemBytes;
                long delta = bytes - _StateBytes;
                _StateBytes = bytes;
                Charge(delta);
            }
        }

        /// <summary>
        /// Count bytes no entry holds, or no longer, without admission.
        /// </summary>
        /// <param name="delta">Bytes; negative to release.</param>
        internal void Charge(long delta)
        {
            if (delta > 0) _Accountant.Charge(delta);
            else if (delta < 0) _Accountant.Release(-delta);
            if (delta != 0) _Accountant.AddStagedBytes(delta);
        }

        #endregion

        #region Private-Methods

        private static Func<string, long, bool>[] With(Func<string, long, bool>[] all, Func<string, long, bool> added)
        {
            Func<string, long, bool>[] next = new Func<string, long, bool>[all.Length + 1];
            Array.Copy(all, next, all.Length);
            next[all.Length] = added;
            return next;
        }

        private static bool Any(Func<string, long, bool>[] all, string containerId, long objectId)
        {
            foreach (Func<string, long, bool> ask in all)
            {
                if (ask(containerId, objectId)) return true;
            }
            return false;
        }

        #endregion
    }
}
