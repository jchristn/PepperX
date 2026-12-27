namespace PepperX.Core.Enums
{
    /// <summary>
    /// The kind of a caching grant held in <c>fs_caching_grants</c> (archive/FILE_PROTOCOLS_PLAN.md F11, FP13). Stored by name.
    /// </summary>
    public enum FileCachingGrantKindEnum
    {
        /// <summary>
        /// An NFSv4 read delegation (RFC 8881 10.4).
        /// </summary>
        ReadDelegation,

        /// <summary>
        /// An NFSv4 write delegation (RFC 8881 10.4).
        /// </summary>
        WriteDelegation,

        /// <summary>
        /// An SMB oplock: level II, exclusive, or batch ([MS-SMB2] 3.3.1.4).
        /// </summary>
        Oplock,

        /// <summary>
        /// An SMB 2.1 or SMB 3 lease on a file ([MS-SMB2] 3.3.1.4).
        /// </summary>
        Lease,

        /// <summary>
        /// An SMB 3 lease on a directory ([MS-SMB2] 3.3.1.4, [MS-FSA] 2.1.4.12).
        /// </summary>
        DirectoryLease
    }
}
