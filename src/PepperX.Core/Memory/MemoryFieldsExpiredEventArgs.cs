namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Hash fields removed by field expiry (D17), lazily or actively. When the last field expired, the key was
    /// removed too (<see cref="KeyRemoved"/>); Redis reports that as <c>hexpired</c> followed by <c>del</c>.
    /// </summary>
    public sealed class MemoryFieldsExpiredEventArgs : EventArgs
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
        /// Extent identifier of the hash entry.
        /// </summary>
        public string ExtentId { get; }

        /// <summary>
        /// The fields removed.
        /// </summary>
        public IReadOnlyList<ByteKey> Fields { get; }

        /// <summary>
        /// Whether the key was removed because no field remained.
        /// </summary>
        public bool KeyRemoved { get; }

        /// <summary>
        /// Whether the removal was a silent lazy one: Redis would not have removed or notified these members yet
        /// (a read that did not name them), so subscribers publish no Redis keyspace event for it.
        /// </summary>
        public bool Silent { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="fields">Fields removed.</param>
        /// <param name="keyRemoved">Whether the key was removed.</param>
        public MemoryFieldsExpiredEventArgs(string containerId, string key, string extentId, IReadOnlyList<ByteKey> fields, bool keyRemoved)
            : this(containerId, key, extentId, fields, keyRemoved, false)
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="fields">Fields or members removed.</param>
        /// <param name="keyRemoved">Whether the key was removed.</param>
        /// <param name="silent">Whether the removal publishes no Redis keyspace event.</param>
        public MemoryFieldsExpiredEventArgs(string containerId, string key, string extentId, IReadOnlyList<ByteKey> fields, bool keyRemoved, bool silent)
        {
            ContainerId = containerId ?? throw new ArgumentNullException(nameof(containerId));
            Key = key ?? throw new ArgumentNullException(nameof(key));
            ExtentId = extentId ?? throw new ArgumentNullException(nameof(extentId));
            Fields = fields ?? throw new ArgumentNullException(nameof(fields));
            KeyRemoved = keyRemoved;
            Silent = silent;
        }

        #endregion
    }
}
