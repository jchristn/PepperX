namespace PepperX.Warden.Core.Models
{
    using System;

    /// <summary>
    /// One key of an uploaded service keytab, as the dashboard shows it: the principal, key version, and encryption type,
    /// never the key itself.
    /// </summary>
    public class KerberosKeytabEntry
    {
        /// <summary>
        /// Service principal with its realm, such as <c>nfs/warden.example.com@CORP.EXAMPLE</c>.
        /// </summary>
        public string Principal { get; set; } = String.Empty;

        /// <summary>
        /// Key version number.
        /// </summary>
        public long KeyVersion { get; set; } = 0;

        /// <summary>
        /// Encryption type number (RFC 3961 8), such as 18 for aes256-cts-hmac-sha1-96.
        /// </summary>
        public int EncryptionType { get; set; } = 0;

        /// <summary>
        /// Encryption type name, such as <c>aes256-cts-hmac-sha1-96</c>.
        /// </summary>
        public string EncryptionTypeName { get; set; } = String.Empty;

        /// <summary>
        /// Whether Warden can use the key: the AES types (17, 18, 19, 20) only.
        /// </summary>
        public bool Supported { get; set; } = false;
    }
}
