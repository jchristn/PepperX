namespace PepperX.Core.Services
{
    using System;
    using PepperX.Core.Models;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// A row a rehydration run wrote from an extent file, kept so that a newer file of the same key found later can
    /// take its place.
    /// </summary>
    internal sealed class RehydrationRestored
    {
        #region Internal-Members

        /// <summary>The file's header.</summary>
        internal ExtentHeader Header { get; }

        /// <summary>The file's location.</summary>
        internal string Location { get; }

        /// <summary>The snapshot row recorded with a structured value, or null.</summary>
        internal string? SnapshotId { get; }

        /// <summary>Bytes the row added to its container's total.</summary>
        internal long CountedBytes { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="header">Header.</param>
        /// <param name="location">Location.</param>
        /// <param name="snapshotId">Snapshot row, or null.</param>
        /// <param name="countedBytes">Bytes counted.</param>
        internal RehydrationRestored(ExtentHeader header, string location, string? snapshotId, long countedBytes)
        {
            Header = header ?? throw new ArgumentNullException(nameof(header));
            Location = location ?? throw new ArgumentNullException(nameof(location));
            SnapshotId = snapshotId;
            CountedBytes = countedBytes;
        }

        #endregion
    }
}
