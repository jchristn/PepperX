namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;

    /// <summary>
    /// The POSIX owner and group of an object as last read, for NFSv4 owner attributes.
    /// </summary>
    public sealed class WardenNfsOwner
    {
        /// <summary>
        /// Owner uid.
        /// </summary>
        public long Uid { get; }

        /// <summary>
        /// Group gid.
        /// </summary>
        public long Gid { get; }

        /// <summary>
        /// When it was read, in <see cref="Environment.TickCount64"/> milliseconds.
        /// </summary>
        public long ReadMs { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="uid">Owner.</param>
        /// <param name="gid">Group.</param>
        /// <param name="readMs">When it was read.</param>
        public WardenNfsOwner(long uid, long gid, long readMs)
        {
            Uid = uid;
            Gid = gid;
            ReadMs = readMs;
        }
    }
}
