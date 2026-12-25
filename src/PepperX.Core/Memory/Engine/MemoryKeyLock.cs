namespace PepperX.Core.Memory.Engine
{
    using System;

    /// <summary>
    /// What a single-key command of the Memory engine holds: the container gate's read side and the key's stripe,
    /// exclusively or (for a read-only command, archive/WARDEN_PLAN.md PF5) shared. A struct so the hot path allocates
    /// nothing; release it exactly once with <see cref="Dispose"/> (a <c>using</c> statement). Inside a transaction
    /// nothing is taken and nothing is released, because the transaction already holds every lock exclusively.
    /// </summary>
    internal readonly struct MemoryKeyLock : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The container, or null when it does not exist and the command does not create it.
        /// </summary>
        internal MemoryContainer? Container { get; }

        /// <summary>
        /// Whether the stripe is held shared: the holder must not change the key or anything reachable from it
        /// (no lazy expiry, no removal, no conversion); access data (LRU clock, LFU counter) is the one exception.
        /// </summary>
        internal bool Shared { get; }

        #endregion

        #region Private-Members

        private readonly MemoryStore? _Store;
        private readonly int _Stripe;
        private readonly bool _Gate;
        private readonly MemoryMultiLock? _Names;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a lock whose stripe, if any, is held exclusively.
        /// </summary>
        /// <param name="container">Container, or null.</param>
        /// <param name="store">Store whose stripe is held, or null when nothing was taken.</param>
        /// <param name="stripe">Stripe held, or -1.</param>
        /// <param name="gate">Whether the container gate's read side is held.</param>
        internal MemoryKeyLock(MemoryContainer? container, MemoryStore? store, int stripe, bool gate)
            : this(container, store, stripe, gate, false)
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="container">Container, or null.</param>
        /// <param name="store">Store whose stripe is held, or null when nothing was taken.</param>
        /// <param name="stripe">Stripe held, or -1.</param>
        /// <param name="gate">Whether the container gate's read side is held.</param>
        /// <param name="shared">Whether the stripe is held shared.</param>
        internal MemoryKeyLock(MemoryContainer? container, MemoryStore? store, int stripe, bool gate, bool shared)
        {
            Container = container;
            Shared = shared;
            _Store = store;
            _Stripe = stripe;
            _Gate = gate;
            _Names = null;
        }

        /// <summary>
        /// Instantiate a lock of a key that is one of several names of an object (a hard link): the stripes of all of them are
        /// held, because a write through one name changes them all.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="names">The lock of every name and of the container gate's read side.</param>
        internal MemoryKeyLock(MemoryContainer container, MemoryMultiLock names)
        {
            Container = container;
            Shared = false;
            _Store = null;
            _Stripe = -1;
            _Gate = false;
            _Names = names;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Release the stripe, then the gate.
        /// </summary>
        public void Dispose()
        {
            if (_Store != null && _Stripe >= 0)
            {
                if (Shared) _Store.Locks.ReleaseRead(_Stripe);
                else _Store.Locks.Release(_Stripe);
            }

            if (_Gate && Container != null) Container.Gate.ExitRead();
            _Names?.Dispose();
        }

        #endregion
    }
}
