namespace PepperX.Core.Enums
{
    /// <summary>
    /// The file protocol a row of file protocol state belongs to. Stored by name in the <c>protocol</c> column of the
    /// <c>fs_*</c> tables.
    /// </summary>
    public enum FileStateProtocolEnum
    {
        /// <summary>
        /// NFSv3 (NLM), NFSv4.0, NFSv4.1, and NFSv4.2, through OpenNFS.
        /// </summary>
        Nfs,

        /// <summary>
        /// SMB 2 and SMB 3, through OpenCIFS.
        /// </summary>
        Smb
    }
}
