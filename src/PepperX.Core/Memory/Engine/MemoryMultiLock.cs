namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What a multi-key, cross-container, or container-wide command of the Memory engine holds: container gates
    /// (read or write side, taken in container-id order) and key stripes (taken in ascending order). Release it
    /// exactly once with <see cref="Dispose"/>. Inside a transaction it holds nothing.
    /// </summary>
    internal sealed class MemoryMultiLock : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// An empty lock for commands that run inside a transaction.
        /// </summary>
        internal static MemoryMultiLock None
        {
            get
            {
                return _None;
            }
        }

        #endregion

        #region Private-Members

        private static readonly MemoryMultiLock _None = new MemoryMultiLock(null, Array.Empty<int>());

        private readonly MemoryStore? _Store;
        private readonly List<MemoryContainer> _ReadGates = new List<MemoryContainer>();
        private readonly List<MemoryContainer> _WriteGates = new List<MemoryContainer>();
        private int[] _Stripes;
        private bool _Released = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Store whose stripes are held, or null.</param>
        /// <param name="stripes">Stripes held, ascending.</param>
        internal MemoryMultiLock(MemoryStore? store, int[] stripes)
        {
            _Store = store;
            _Stripes = stripes ?? Array.Empty<int>();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stripes held, ascending.
        /// </summary>
        internal int[] Stripes
        {
            get
            {
                return _Stripes;
            }
        }

        /// <summary>
        /// Record a gate read side taken for this lock.
        /// </summary>
        /// <param name="container">Container.</param>
        internal void AddReadGate(MemoryContainer container)
        {
            _ReadGates.Add(container);
        }

        /// <summary>
        /// Record a gate write side taken for this lock.
        /// </summary>
        /// <param name="container">Container.</param>
        internal void AddWriteGate(MemoryContainer container)
        {
            _WriteGates.Add(container);
        }

        /// <summary>
        /// Record the stripes taken for this lock.
        /// </summary>
        /// <param name="stripes">Stripes, ascending.</param>
        internal void SetStripes(int[] stripes)
        {
            _Stripes = stripes ?? Array.Empty<int>();
        }

        /// <summary>
        /// Whether a stripe is held by this lock.
        /// </summary>
        /// <param name="stripe">Stripe.</param>
        /// <returns>True when held.</returns>
        internal bool HoldsStripe(int stripe)
        {
            return Array.BinarySearch(_Stripes, stripe) >= 0;
        }

        /// <summary>
        /// Release the stripes (descending), then the gates.
        /// </summary>
        public void Dispose()
        {
            if (_Released || ReferenceEquals(this, _None)) return;
            _Released = true;
            if (_Store != null && _Stripes.Length > 0) _Store.Locks.ReleaseAll(_Stripes);
            for (int i = _WriteGates.Count - 1; i >= 0; i--) _WriteGates[i].Gate.ExitWrite();
            for (int i = _ReadGates.Count - 1; i >= 0; i--) _ReadGates[i].Gate.ExitRead();
        }

        #endregion
    }
}
