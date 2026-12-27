namespace PepperX.Warden.Core.Models
{
    /// <summary>
    /// The POSIX owner NFS clients see for a user or credential (archive/FILE_PROTOCOLS_PLAN.md FP9.3).
    /// </summary>
    public class PosixIdentity
    {
        /// <summary>
        /// Uid.
        /// </summary>
        public long Uid { get; set; } = 0;

        /// <summary>
        /// Gid.
        /// </summary>
        public long Gid { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public PosixIdentity()
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="uid">Uid.</param>
        /// <param name="gid">Gid.</param>
        public PosixIdentity(long uid, long gid)
        {
            Uid = uid;
            Gid = gid;
        }
    }
}
