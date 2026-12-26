namespace PepperX.Warden.Core.Requests
{
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// The SMB part of <see cref="TenantFileProtocolsRequest"/>. A null field keeps its value.
    /// </summary>
    public class SmbTenantSettingsRequest
    {
        /// <summary>
        /// Whether the tenant offers SMB. Turning it on needs a method.
        /// </summary>
        public bool? Enabled { get; set; } = null;

        /// <summary>
        /// Accept access keys with their secrets.
        /// </summary>
        public bool? AccessKey { get; set; } = null;

        /// <summary>
        /// Accept user IDs with SMB passwords.
        /// </summary>
        public bool? Password { get; set; } = null;

        /// <summary>
        /// Accept Kerberos. Refused until Warden can accept tickets over SMB.
        /// </summary>
        public bool? Kerberos { get; set; } = null;

        /// <summary>
        /// Encryption policy for SMB 3.0 and later.
        /// </summary>
        public SmbEncryptionEnum? Encryption { get; set; } = null;
    }
}
