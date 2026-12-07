namespace PepperX.Core.DataTypes.Engine
{
    using System;

    /// <summary>
    /// A key in a container, the unit of locking (D8, D9) and watching (D10). Engines turn it into a stripe
    /// (Memory) or an advisory lock id (Durable) and acquire in ascending order of that value. Immutable, with
    /// ordinal value equality.
    /// </summary>
    public sealed class DataTypeLockKey : IEquatable<DataTypeLockKey>
    {
        #region Public-Members

        /// <summary>
        /// Container id.
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerId">Container id.</param>
        /// <param name="key">Key.</param>
        public DataTypeLockKey(string containerId, string key)
        {
            ContainerId = containerId ?? throw new ArgumentNullException(nameof(containerId));
            Key = key ?? throw new ArgumentNullException(nameof(key));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public bool Equals(DataTypeLockKey? other)
        {
            return other != null && String.Equals(ContainerId, other.ContainerId, StringComparison.Ordinal) && String.Equals(Key, other.Key, StringComparison.Ordinal);
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj)
        {
            return Equals(obj as DataTypeLockKey);
        }

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            return HashCode.Combine(StringComparer.Ordinal.GetHashCode(ContainerId), StringComparer.Ordinal.GetHashCode(Key));
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return ContainerId + "/" + Key;
        }

        #endregion
    }
}
