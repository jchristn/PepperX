namespace PepperX.Core.Memory.Engine
{
    using System;

    /// <summary>
    /// What a single-key command of the Memory engine holds: the container gate's read side and the key's stripe.
    /// A struct so the hot path allocates nothing; release it exactly once with <see cref="Dispose"/> (a
    /// <c>using</c> statement). Inside a transaction nothing is taken and nothing is released, because the
    /// transaction already holds every lock.
    /// </summary>
    internal readonly struct MemoryKeyLock : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The container, or null when it does not exist and the command does not create it.
        /// </summary>
        internal MemoryContainer? Container { get; }

        #endregion

        #region Private-Members

        private readonly MemoryStore? _Store;
        private readonly int _Stripe;
        private readonly bool _Gate;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="container">Container, or null.</param>
        /// <param name="store">Store whose stripe is held, or null when nothing was taken.</param>
        /// <param name="stripe">Stripe held, or -1.</param>
        /// <param name="gate">Whether the container gate's read side is held.</param>
        internal MemoryKeyLock(MemoryContainer? container, MemoryStore? store, int stripe, bool gate)
        {
            Container = container;
            _Store = store;
            _Stripe = stripe;
            _Gate = gate;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Release the stripe, then the gate.
        /// </summary>
        public void Dispose()
        {
            if (_Store != null && _Stripe >= 0) _Store.Locks.Release(_Stripe);
            if (_Gate && Container != null) Container.Gate.ExitRead();
        }

        #endregion
    }
}
