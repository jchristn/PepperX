namespace PepperX.Warden.Server.DataPlane
{
    using System.Threading;

    /// <summary>
    /// A slot of a tenant that one request holds. Released once.
    /// </summary>
    internal sealed class TenantSlotLease
    {
        #region Internal-Members

        /// <summary>
        /// The tenant's slots.
        /// </summary>
        internal SemaphoreSlim Slots { get; }

        /// <summary>
        /// When the request took the slot, as a <see cref="System.Diagnostics.Stopwatch"/> timestamp.
        /// </summary>
        internal long Started { get; }

        #endregion

        #region Private-Members

        private int _Released = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="slots">The tenant's slots.</param>
        /// <param name="started">When the request took the slot.</param>
        internal TenantSlotLease(SemaphoreSlim slots, long started)
        {
            Slots = slots;
            Started = started;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Give the slot back, once.
        /// </summary>
        internal void Release()
        {
            if (Interlocked.Exchange(ref _Released, 1) == 0) Slots.Release();
        }

        #endregion
    }
}
