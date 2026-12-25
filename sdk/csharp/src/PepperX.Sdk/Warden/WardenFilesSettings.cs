namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// File-protocol settings (<c>files</c> in Warden's settings). Read with
    /// <see cref="WardenManagementClient.GetFilesSettingsAsync"/>; update with
    /// <see cref="WardenManagementClient.UpdateFilesSettingsAsync"/>, which sends only the properties that are not null. The
    /// section applies live.
    /// </summary>
    public class WardenFilesSettings
    {
        #region Public-Members

        /// <summary>
        /// The NFS methods tenants may turn on (default both), or null.
        /// </summary>
        public List<WardenNfsAuthMethodEnum>? AllowedNfsMethods { get; set; } = null;

        /// <summary>
        /// The SMB sign-in methods tenants may turn on (default access keys and SMB passwords), or null.
        /// </summary>
        public List<WardenSmbAuthMethodEnum>? AllowedSmbMethods { get; set; } = null;

        /// <summary>
        /// Whether NFS enforces POSIX mode bits in addition to Warden's permissions (default false), or null.
        /// </summary>
        public bool? EnforceModeBits { get; set; } = null;

        /// <summary>
        /// First POSIX id allocated to users and credentials, 1000 to 2147483646 (default 100000), or null.
        /// </summary>
        public long? PosixIdFirst { get; set; } = null;

        /// <summary>
        /// Last POSIX id allocated, up to 2147483646 (the default), or null.
        /// </summary>
        public long? PosixIdLast { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenFilesSettings()
        {
        }

        #endregion
    }
}
