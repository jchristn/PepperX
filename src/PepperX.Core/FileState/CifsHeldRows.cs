namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// What the rows of a file's opens and locks say beyond OpenCIFS's state: since when, and who opened it. Every change of the file
    /// writes all its rows again, and these values are carried over.
    /// </summary>
    internal sealed class CifsHeldRows
    {
        #region Internal-Members

        /// <summary>
        /// When each open was made and by whom, by open ID.
        /// </summary>
        internal Dictionary<string, KeyValuePair<DateTimeOffset, string?>> Opens { get; } = new Dictionary<string, KeyValuePair<DateTimeOffset, string?>>(StringComparer.Ordinal);

        /// <summary>
        /// When each lock was taken, by <see cref="LockKey"/>.
        /// </summary>
        internal Dictionary<string, DateTimeOffset> Locks { get; } = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

        /// <summary>
        /// Who made the opens that are new, by open ID, when a server outside the cluster said so; else null.
        /// </summary>
        internal IReadOnlyDictionary<string, string>? NewNames { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        internal CifsHeldRows()
        {
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Name a lock.
        /// </summary>
        /// <param name="openId">Open it was taken through.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="length">Length.</param>
        /// <param name="exclusive">Exclusive.</param>
        /// <returns>Key.</returns>
        internal static string LockKey(string openId, ulong offset, ulong length, bool exclusive)
        {
            return openId + "|" + offset.ToString(CultureInfo.InvariantCulture) + "|" + length.ToString(CultureInfo.InvariantCulture) + (exclusive ? "|x" : "|s");
        }

        #endregion
    }
}
