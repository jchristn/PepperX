namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Security.Cryptography;

    /// <summary>
    /// Generates credential keys (W3.3, <c>AUTHENTICATION.md</c> Password Security): access keys are <c>access_</c>
    /// plus 32 random alphanumerics; secret keys are <c>secret_</c> plus 40 characters from a 64-character URL-safe
    /// alphabet (240 bits). Thread-safe.
    /// </summary>
    public static class CredentialKeys
    {
        /// <summary>
        /// Access key prefix.
        /// </summary>
        public const string AccessKeyPrefix = "access_";

        /// <summary>
        /// Secret key prefix.
        /// </summary>
        public const string SecretKeyPrefix = "secret_";

        private const string _Alphanumeric = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        private const string _HighEntropy = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

        /// <summary>
        /// Generate an access key.
        /// </summary>
        /// <returns>The key.</returns>
        public static string NewAccessKey()
        {
            return AccessKeyPrefix + RandomNumberGenerator.GetString(_Alphanumeric, 32);
        }

        /// <summary>
        /// Generate a secret key.
        /// </summary>
        /// <returns>The key.</returns>
        public static string NewSecretKey()
        {
            return SecretKeyPrefix + RandomNumberGenerator.GetString(_HighEntropy, 40);
        }

        /// <summary>
        /// The last 4 characters of a secret, the only part shown after creation.
        /// </summary>
        /// <param name="secret">Secret.</param>
        /// <returns>The last 4 characters.</returns>
        public static string Last4(string secret)
        {
            ArgumentNullException.ThrowIfNull(secret);
            return secret.Length <= 4 ? secret : secret.Substring(secret.Length - 4);
        }
    }
}
