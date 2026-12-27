namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// One entry of a realm's service keytab, without its key.
    /// </summary>
    public class WardenKerberosKeytabEntry
    {
        #region Public-Members

        /// <summary>
        /// Principal, for example <c>nfs/host@REALM</c>.
        /// </summary>
        public string Principal { get; set; } = String.Empty;

        /// <summary>
        /// Key version number.
        /// </summary>
        public long KeyVersion { get; set; } = 0;

        /// <summary>
        /// Encryption type number.
        /// </summary>
        public int EncryptionType { get; set; } = 0;

        /// <summary>
        /// Encryption type name.
        /// </summary>
        public string EncryptionTypeName { get; set; } = String.Empty;

        /// <summary>
        /// Whether Warden can use the key.
        /// </summary>
        public bool Supported { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenKerberosKeytabEntry()
        {
        }

        #endregion
    }
}
