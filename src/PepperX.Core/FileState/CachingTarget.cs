namespace PepperX.Core.FileState
{
    /// <summary>
    /// An object that a change touches.
    /// </summary>
    public sealed class CachingTarget
    {
        #region Public-Members

        /// <summary>
        /// Object ID.
        /// </summary>
        public long ObjectId { get; }

        /// <summary>
        /// True for a folder whose listing changes, false for an object that changes itself.
        /// </summary>
        public bool IsListing { get; }

        /// <summary>
        /// Whether it may have a caching grant.
        /// </summary>
        public bool MayBeHeld { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="isListing">A folder whose listing changes.</param>
        /// <param name="mayBeHeld">Whether it may have a grant.</param>
        public CachingTarget(long objectId, bool isListing, bool mayBeHeld)
        {
            ObjectId = objectId;
            IsListing = isListing;
            MayBeHeld = mayBeHeld;
        }

        #endregion
    }
}
