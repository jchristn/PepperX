namespace PepperX.Core.Database
{
    /// <summary>
    /// A path the entry cache resolved: the object it named and the container's namespace generation when it was resolved.
    /// Immutable.
    /// </summary>
    public sealed class EntryCacheItem
    {
        #region Public-Members

        /// <summary>
        /// Object ID the path named.
        /// </summary>
        public long ObjectId { get; }

        /// <summary>
        /// The container's namespace generation in the same statement.
        /// </summary>
        public long Generation { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="generation">Namespace generation.</param>
        public EntryCacheItem(long objectId, long generation)
        {
            ObjectId = objectId;
            Generation = generation;
        }

        #endregion
    }
}
