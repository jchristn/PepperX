namespace PepperX.Core.DataTypes.Engine
{
    using System;

    /// <summary>
    /// A watched key and the version seen when it was watched (RESP <c>WATCH</c>, REST <c>Watch</c>). The
    /// transaction runs only when every watched key still has that version, checked inside the transaction's
    /// locks (D10).
    /// </summary>
    public sealed class DataTypeWatch
    {
        #region Public-Members

        /// <summary>
        /// Container of the key.
        /// </summary>
        public DataTypeContainer Container { get; }

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; }

        /// <summary>
        /// The version read at watch time (<see cref="IValueEngine.ValueVersionAsync"/>).
        /// </summary>
        public KeyVersionResult Expected { get; }

        /// <summary>
        /// Whether the extent id must match too. RESP <c>WATCH</c> sets this (it has the full version); the REST
        /// <c>Watch</c> list carries only a number and does not.
        /// </summary>
        public bool CompareExtentId { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="expected">Version seen.</param>
        /// <param name="compareExtentId">Whether the extent id must match.</param>
        public DataTypeWatch(DataTypeContainer container, string key, KeyVersionResult expected, bool compareExtentId = true)
        {
            Container = container ?? throw new ArgumentNullException(nameof(container));
            Key = key ?? throw new ArgumentNullException(nameof(key));
            Expected = expected ?? throw new ArgumentNullException(nameof(expected));
            CompareExtentId = compareExtentId;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the key's current version still matches the watched one.
        /// </summary>
        /// <param name="current">Version read inside the transaction's locks.</param>
        /// <returns>True when unchanged.</returns>
        public bool IsUnchanged(KeyVersionResult current)
        {
            if (current == null) throw new ArgumentNullException(nameof(current));
            if (current.Exists != Expected.Exists) return false;
            if (!current.Exists) return true;
            if (current.Version != Expected.Version) return false;
            if (CompareExtentId && !String.Equals(current.ExtentId, Expected.ExtentId, StringComparison.Ordinal)) return false;
            return true;
        }

        #endregion
    }
}
