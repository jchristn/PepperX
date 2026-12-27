namespace PepperX.Core.FileState
{
    /// <summary>
    /// Outcome of replacing the state of an SMB file.
    /// </summary>
    public enum CifsReplaceOutcomeEnum
    {
        /// <summary>
        /// Replaced.
        /// </summary>
        Replaced,

        /// <summary>
        /// The state changed since it was read, or an NFS lock conflicts with an added one. Read it again and decide again.
        /// </summary>
        Changed,

        /// <summary>
        /// The share modes of an NFS open do not allow an added open.
        /// </summary>
        ShareConflict
    }
}
