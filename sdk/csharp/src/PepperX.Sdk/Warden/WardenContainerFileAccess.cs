namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Whether NFS and SMB clients may use a container, and whether they may change it. It only takes away: the
    /// tenant's own settings and the caller's roles still decide. REST, S3, and the other surfaces are not affected.
    /// </summary>
    public class WardenContainerFileAccess
    {
        #region Public-Members

        /// <summary>
        /// Whether the container is offered over NFS. Default true.
        /// </summary>
        public bool Nfs { get; set; } = true;

        /// <summary>
        /// Whether the container is offered over SMB. Default true.
        /// </summary>
        public bool Smb { get; set; } = true;

        /// <summary>
        /// Whether every NFS and SMB client may only read, administrators included. Default false.
        /// </summary>
        public bool ReadOnly { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenContainerFileAccess()
        {
        }

        #endregion
    }
}
