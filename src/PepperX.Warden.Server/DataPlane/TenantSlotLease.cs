namespace PepperX.Warden.Server.DataPlane
{
    using System.Diagnostics;
    using System.Threading;

    /// <summary>
    /// The slot of its tenant that one request holds, if any. Taken at most once, not at all once the request has ended, and
    /// given back when it ends. Thread-safe.
    /// </summary>
    internal sealed class TenantSlotLease
    {
        #region Internal-Members

        /// <summary>
        /// The tenant's slots, one of which the request holds, or null while it holds none.
        /// </summary>
        internal SemaphoreSlim? Slots
        {
            get
            {
                lock (_Lock)
                {
                    return _Slots;
                }
            }
        }

        /// <summary>
        /// When the request took the slot, as a <see cref="Stopwatch"/> timestamp.
        /// </summary>
        internal long Started { get; private set; } = 0;

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private SemaphoreSlim? _Slots = null;
        private bool _Ended = false;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Keep a slot for the request. When the request has ended or holds a slot, the caller keeps the slot and has to
        /// give it back.
        /// </summary>
        /// <param name="slots">The tenant's slots, one of which the caller has taken.</param>
        /// <returns>True when the request now holds the slot.</returns>
        internal bool TryHold(SemaphoreSlim slots)
        {
            lock (_Lock)
            {
                if (_Ended || _Slots != null) return false;
                Started = Stopwatch.GetTimestamp();
                _Slots = slots;
                return true;
            }
        }

        /// <summary>
        /// The request has ended: give its slot back, if it holds one. Later calls do nothing.
        /// </summary>
        internal void End()
        {
            SemaphoreSlim? slots;
            lock (_Lock)
            {
                _Ended = true;
                slots = _Slots;
                _Slots = null;
            }

            slots?.Release();
        }

        #endregion
    }
}
