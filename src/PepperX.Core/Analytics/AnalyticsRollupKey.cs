namespace PepperX.Core.Analytics
{
    using System;

    /// <summary>
    /// Dictionary key of a rollup: protocol, a name (operation or container id), and a status class (0 for
    /// container rollups).
    /// </summary>
    internal readonly struct AnalyticsRollupKey : IEquatable<AnalyticsRollupKey>
    {
        #region Internal-Members

        internal readonly int Protocol;
        internal readonly string Name;
        internal readonly int StatusClass;

        #endregion

        #region Constructors-and-Factories

        internal AnalyticsRollupKey(int protocol, string name, int statusClass)
        {
            Protocol = protocol;
            Name = name;
            StatusClass = statusClass;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public bool Equals(AnalyticsRollupKey other)
        {
            return Protocol == other.Protocol && StatusClass == other.StatusClass && String.Equals(Name, other.Name, StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public override bool Equals(object? obj)
        {
            return obj is AnalyticsRollupKey other && Equals(other);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            return HashCode.Combine(Protocol, StatusClass, StringComparer.Ordinal.GetHashCode(Name));
        }

        #endregion
    }
}
