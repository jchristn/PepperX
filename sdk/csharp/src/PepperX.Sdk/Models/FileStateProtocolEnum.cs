namespace PepperX.Sdk.Models
{
    /// <summary>
    /// File protocol that an open file or a lock belongs to.
    /// </summary>
    public enum FileStateProtocolEnum
    {
        /// <summary>
        /// NFS and NLM.
        /// </summary>
        Nfs,

        /// <summary>
        /// SMB.
        /// </summary>
        Smb
    }
}
