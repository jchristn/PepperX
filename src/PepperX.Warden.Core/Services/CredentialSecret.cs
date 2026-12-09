namespace PepperX.Warden.Core.Services
{
    using System;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// A credential with its raw secret key, returned exactly once: at creation or rotation.
    /// </summary>
    public class CredentialSecret
    {
        /// <summary>
        /// The stored credential (its secret shows only <see cref="Credential.SecretKeyLast4"/>).
        /// </summary>
        public Credential Credential { get; }

        /// <summary>
        /// The raw secret key. Shown once; never stored in plaintext.
        /// </summary>
        public string SecretKey { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="credential">Credential.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public CredentialSecret(Credential credential, string secretKey)
        {
            Credential = credential ?? throw new ArgumentNullException(nameof(credential));
            SecretKey = secretKey ?? throw new ArgumentNullException(nameof(secretKey));
        }
    }
}
