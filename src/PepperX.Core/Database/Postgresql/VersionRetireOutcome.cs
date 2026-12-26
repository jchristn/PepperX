namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Models;

    /// <summary>
    /// What <c>PostgresqlVersioning.RetireAsync</c> did to a key in a versioned container. Not thread-safe.
    /// </summary>
    internal sealed class VersionRetireOutcome
    {
        /// <summary>
        /// Current rows (strings and structured values, D10) that became <c>Noncurrent</c> with their file or member rows
        /// intact.
        /// </summary>
        internal List<Extent> Retired { get; } = new List<Extent>();

        /// <summary>
        /// Current rows moved to <c>Deleting</c>: a current <c>null</c> version replaced in a suspended container, and a
        /// structured value the caller asked not to keep (emptied by its command, or already copied by it, D10).
        /// </summary>
        internal List<Extent> ReclaimedCurrent { get; } = new List<Extent>();

        /// <summary>
        /// Noncurrent <c>null</c> versions moved to <c>Deleting</c> in a suspended container.
        /// </summary>
        internal List<Extent> ReclaimedVersions { get; } = new List<Extent>();

        /// <summary>
        /// <c>null</c> delete markers removed in a suspended container.
        /// </summary>
        internal int MarkersRemoved { get; set; } = 0;

        /// <summary>
        /// True when a superseded current row had expired.
        /// </summary>
        internal bool ExpiredFound { get; set; } = false;

        /// <summary>
        /// The delete marker added, or null.
        /// </summary>
        internal Extent? Marker { get; set; } = null;

        /// <summary>
        /// The largest change counter (<see cref="Extent.Version"/>) of the prior current rows, or -1.
        /// </summary>
        internal long PriorVersion { get; set; } = -1;

        /// <summary>
        /// The key's current row before the retire (live or expired), whose identity and attributes a new version keeps.
        /// </summary>
        internal Extent? PriorCurrent { get; set; } = null;

        /// <summary>
        /// Current rows taken off the object counters.
        /// </summary>
        internal long ActiveCount
        {
            get
            {
                return Retired.Count + ReclaimedCurrent.Count;
            }
        }

        /// <summary>
        /// Bytes of the current rows taken off the object counters.
        /// </summary>
        internal long ActiveBytes
        {
            get
            {
                long bytes = 0;
                foreach (Extent e in Retired) bytes += e.SizeBytes;
                foreach (Extent e in ReclaimedCurrent) bytes += e.SizeBytes;
                return bytes;
            }
        }

        /// <summary>
        /// Every row moved to <c>Deleting</c>, for the caller to reclaim.
        /// </summary>
        /// <returns>Rows.</returns>
        internal List<Extent> AllReclaimed()
        {
            List<Extent> all = new List<Extent>(ReclaimedCurrent);
            all.AddRange(ReclaimedVersions);
            return all;
        }

        /// <summary>
        /// The IDs of every row that is no longer what it was: superseded, or moved to <c>Deleting</c>.
        /// </summary>
        /// <returns>Version row IDs.</returns>
        internal List<string> Replaced()
        {
            List<string> ids = Retired.ConvertAll(e => e.Id);
            foreach (Extent e in AllReclaimed()) ids.Add(e.Id);
            return ids;
        }
    }
}
