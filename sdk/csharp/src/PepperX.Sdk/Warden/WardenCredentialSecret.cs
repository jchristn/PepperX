namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// A credential with its secret key, returned once by create and rotate. Store the secret: it cannot be read again.
    /// </summary>
    public class WardenCredentialSecret
    {
        #region Public-Members

        /// <summary>
        /// The credential.
        /// </summary>
        public WardenCredential? Credential { get; set; } = null;

        /// <summary>
        /// The secret key. Shown once.
        /// </summary>
        public string? SecretKey { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenCredentialSecret()
        {
        }

        #endregion
    }
}
