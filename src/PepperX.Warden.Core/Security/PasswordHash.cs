namespace PepperX.Warden.Core.Security
{
    using System;

    /// <summary>
    /// A stored password: hash, salt, and algorithm, each as stored in the database.
    /// </summary>
    public class PasswordHash
    {
        /// <summary>
        /// Hash (base64).
        /// </summary>
        public string Hash { get; }

        /// <summary>
        /// Salt (base64).
        /// </summary>
        public string Salt { get; }

        /// <summary>
        /// Algorithm and parameters, for example <c>pbkdf2-sha256:600000</c>.
        /// </summary>
        public string Algorithm { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="hash">Hash.</param>
        /// <param name="salt">Salt.</param>
        /// <param name="algorithm">Algorithm.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public PasswordHash(string hash, string salt, string algorithm)
        {
            Hash = hash ?? throw new ArgumentNullException(nameof(hash));
            Salt = salt ?? throw new ArgumentNullException(nameof(salt));
            Algorithm = algorithm ?? throw new ArgumentNullException(nameof(algorithm));
        }
    }
}
