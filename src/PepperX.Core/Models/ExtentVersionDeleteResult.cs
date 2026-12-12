namespace PepperX.Core.Models
{
    /// <summary>
    /// The database outcome of permanently deleting one version of a key (<c>IExtentMethods.DeleteVersionAsync</c>):
    /// the row removed and, when it was the latest version, the row that became latest in the same transaction.
    /// </summary>
    public class ExtentVersionDeleteResult
    {
        #region Public-Members

        /// <summary>
        /// True when a version with the requested ID existed and was removed.
        /// </summary>
        public bool Found { get; set; } = false;

        /// <summary>
        /// The removed row. A version with a file is left in the <c>Deleting</c> state and counters released; the
        /// caller drains its reads and reclaims it through the <c>ExtentReclaimer</c> exactly as for any tombstoned
        /// extent. A delete marker (<see cref="Extent.IsDeleteMarker"/>) has no file and needs no reclaim. Null when
        /// not <see cref="Found"/>.
        /// </summary>
        public Extent? Removed { get; set; } = null;

        /// <summary>
        /// True when the removed row was the newest version of its key.
        /// </summary>
        public bool WasLatest { get; set; } = false;

        /// <summary>
        /// When <see cref="WasLatest"/>, the row that is now the newest version of the key: a noncurrent version
        /// promoted to <c>Active</c> (the object reappears), or an older delete marker (the key stays absent). Null
        /// when no version of the key remains or the removed row was not the latest.
        /// </summary>
        public Extent? Promoted { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a result that found nothing.
        /// </summary>
        public ExtentVersionDeleteResult()
        {
        }

        #endregion
    }
}
