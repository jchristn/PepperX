namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// A change to a container's file access. Properties left null keep their values; at least one is needed.
    /// </summary>
    public class WardenContainerFileAccessRequest
    {
        #region Public-Members

        /// <summary>
        /// Whether to offer the container over NFS, or null to keep it.
        /// </summary>
        public bool? Nfs { get; set; } = null;

        /// <summary>
        /// Whether to offer the container over SMB, or null to keep it.
        /// </summary>
        public bool? Smb { get; set; } = null;

        /// <summary>
        /// Whether NFS and SMB clients may only read, or null to keep it.
        /// </summary>
        public bool? ReadOnly { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenContainerFileAccessRequest()
        {
        }

        #endregion
    }
}
