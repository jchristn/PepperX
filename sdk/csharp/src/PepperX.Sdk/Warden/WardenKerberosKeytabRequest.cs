namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// Upload a realm's service keytab.
    /// </summary>
    public class WardenKerberosKeytabRequest
    {
        #region Public-Members

        /// <summary>
        /// The MIT keytab, base64 encoded, at most 1 MiB; it must hold an AES key of an <c>nfs/</c> or <c>cifs/</c> principal of the realm.
        /// </summary>
        public string KeytabBase64 { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenKerberosKeytabRequest()
        {
        }

        #endregion
    }
}
