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

        /// <summary>
        /// Whether the stripes are held shared (a read-only command, archive/WARDEN_PLAN.md PF5): the holder must not change
        /// any of the keys; access data (LRU clock, LFU counter) is the one exception.
        /// </summary>
        internal bool Shared
        {
            get
            {
                return _Shared;
            }
        }

        #endregion

        #region Private-Members

        private static readonly MemoryMultiLock _None = new MemoryMultiLock(null, Array.Empty<int>());

        private readonly MemoryStore? _Store;
        private readonly List<MemoryContainer> _ReadGates = new List<MemoryContainer>();
        private readonly List<MemoryContainer> _WriteGates = new List<MemoryContainer>();
        private int[] _Stripes;
        private bool _Shared = false;
        private bool _Released = false;
        private MemoryScriptHold? _Hold = null;
        private List<MemoryContainer>? _Rooms = null;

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
        /// Containers whose write side is held.
        /// </summary>
        internal IReadOnlyList<MemoryContainer> WriteGates
        {
            get
            {
                return _WriteGates;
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
            SetStripes(stripes, false);
        }

        /// <summary>
        /// Record the stripes taken for this lock and how they are held.
        /// </summary>
        /// <param name="stripes">Stripes, ascending.</param>
        /// <param name="shared">Whether they are held shared.</param>
        internal void SetStripes(int[] stripes, bool shared)
        {
            _Stripes = stripes ?? Array.Empty<int>();
            _Shared = shared;
        }

        /// <summary>
        /// Record a container whose <see cref="MemoryScriptRoom"/> was entered for a script.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="hold">The script's hold.</param>
        internal void AddRoom(MemoryContainer container, MemoryScriptHold hold)
        {
            _Hold = hold;
            _Rooms ??= new List<MemoryContainer>();
            _Rooms.Add(container);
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
            _Hold?.End();
            if (_Store != null && _Stripes.Length > 0)
            {
                if (_Shared) _Store.Locks.ReleaseAllRead(_Stripes);
                else _Store.Locks.ReleaseAll(_Stripes);
            }

            if (_Rooms != null)
            {
                foreach (MemoryContainer container in _Rooms) container.Gate.Room.ExitScript(_Hold!);
            }

            for (int i = _WriteGates.Count - 1; i >= 0; i--) _WriteGates[i].Gate.ExitWrite();
            for (int i = _ReadGates.Count - 1; i >= 0; i--) _ReadGates[i].Gate.ExitRead();
        }

        #endregion
    }
}
