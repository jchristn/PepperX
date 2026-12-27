namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// A tenant's SMB settings. Guest and anonymous sessions are never accepted: an enabled tenant accepts access keys, SMB
    /// passwords, or both.
    /// </summary>
    public class WardenSmbTenantSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether the tenant offers SMB. Default false.
        /// </summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Whether a credential's access key and secret key sign in.
        /// </summary>
        public bool AccessKey { get; set; } = false;

        /// <summary>
        /// Whether a user's ID and SMB password sign in.
        /// </summary>
        public bool Password { get; set; } = false;

        /// <summary>
        /// Whether a Kerberos ticket signs in. A Warden whose <see cref="WardenFileProtocolLimits.SmbKerberosAvailable"/> is false refuses
        /// to turn it on.
        /// </summary>
        public bool Kerberos { get; set; } = false;

        /// <summary>
        /// The encryption policy for SMB 3. Default <see cref="WardenSmbEncryptionEnum.Preferred"/>.
        /// </summary>
        public WardenSmbEncryptionEnum Encryption { get; set; } = WardenSmbEncryptionEnum.Preferred;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenSmbTenantSettings()
        {
        }

        #endregion
    }
}
