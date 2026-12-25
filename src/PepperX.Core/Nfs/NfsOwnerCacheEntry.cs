namespace PepperX.Core.Nfs
{
    /// <summary>
    /// The owner and group of an object as last read, for NFSv4 OWNER and OWNER_GROUP attributes, which OpenNFS asks for
    /// separately from the rest of the attributes.
    /// </summary>
    internal sealed class NfsOwnerCacheEntry
    {
        #region Internal-Members

        /// <summary>
        /// Owner.
        /// </summary>
        internal long Uid { get; }

        /// <summary>
        /// Group.
        /// </summary>
        internal long Gid { get; }

        /// <summary>
        /// When read, in <see cref="System.Environment.TickCount64"/> milliseconds.
        /// </summary>
        internal long ReadMs { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="uid">Owner.</param>
        /// <param name="gid">Group.</param>
        /// <param name="readMs">When read.</param>
        internal NfsOwnerCacheEntry(long uid, long gid, long readMs)
        {
            Uid = uid;
            Gid = gid;
            ReadMs = readMs;
        }

        #endregion
    }
}
