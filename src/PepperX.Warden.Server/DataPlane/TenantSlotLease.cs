namespace PepperX.Warden.Server.DataPlane
{
    using System.Threading;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// The slot of its tenant that one request holds, if any. Taken at most once, not at all once the request has ended, and
    /// given back when it ends. Thread-safe.
    /// </summary>
    internal sealed class TenantSlotLease
    {
        #region Internal-Members

        /// <summary>
        /// Whether the request holds a slot or held one.
        /// </summary>
        internal bool WasHeld
        {
            get
            {
                lock (_Lock)
                {
                    return _WasHeld;
                }
            }
        }

        /// <summary>
        /// Whether the listener counts the request while it runs.
        /// </summary>
        internal bool IsCounted { get; }

        /// <summary>
        /// The listener that received the request.
        /// </summary>
        internal string ListenerId { get; }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private SemaphoreSlim? _Slots = null;
        private bool _WasHeld = false;
        private bool _Ended = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate, without a slot.
        /// </summary>
        /// <param name="listenerId">The listener that received the request.</param>
        /// <param name="isCounted">Whether the listener counts the request while it runs.</param>
        internal TenantSlotLease(string listenerId, bool isCounted)
        {
            ListenerId = listenerId;
            IsCounted = isCounted;
        }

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
                _Slots = slots;
                _WasHeld = true;
                WardenTelemetry.TenantSlotTaken();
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

            if (slots == null) return;
            WardenTelemetry.TenantSlotFreed();
            slots.Release();
        }

        #endregion
    }
}
