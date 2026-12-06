namespace PepperX.Core.Memory
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Raised by <see cref="MemoryStore"/> when the store itself removes an entry (expiry or eviction), so the
    /// server can publish <c>Deleted</c> with the reason and the keyspace notification (<c>expired</c> or
    /// <c>evicted</c>). Raised once per removal, after the removal is complete and outside every lock.
    /// </summary>
    public sealed class MemoryEntryRemovedEventArgs : EventArgs
    {
        #region Public-Members

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// Extent identifier of the removed entry.
        /// </summary>
        public string ExtentId { get; }

        /// <summary>
        /// Value type of the removed entry.
        /// </summary>
        public ValueTypeEnum ValueType { get; }

        /// <summary>
        /// Why it was removed.
        /// </summary>
        public MemoryRemovalReasonEnum Reason { get; }

        /// <summary>
        /// Accounted bytes released.
        /// </summary>
        public long ReleasedBytes { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the event arguments.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="valueType">Value type.</param>
        /// <param name="reason">Reason.</param>
        /// <param name="releasedBytes">Accounted bytes released.</param>
        public MemoryEntryRemovedEventArgs(string containerId, string key, string extentId, ValueTypeEnum valueType, MemoryRemovalReasonEnum reason, long releasedBytes)
        {
            ContainerId = containerId;
            Key = key;
            ExtentId = extentId;
            ValueType = valueType;
            Reason = reason;
            ReleasedBytes = releasedBytes;
        }

        #endregion
    }
}
