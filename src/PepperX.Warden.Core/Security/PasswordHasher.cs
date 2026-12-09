namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Password hashing per Q2: PBKDF2 with HMAC-SHA256, 600,000 iterations, a 16-byte random salt per password, and a
    /// 32-byte hash. The algorithm column records <c>pbkdf2-sha256:&lt;iterations&gt;</c> so the cost can rise later
    /// without invalidating stored hashes. Comparison is constant time. Thread-safe.
    /// </summary>
    public static class PasswordHasher
    {
        /// <summary>
        /// Iterations for new hashes.
        /// </summary>
        public const int Iterations = 600000;

        /// <summary>
        /// Algorithm name prefix.
        /// </summary>
        public const string AlgorithmName = "pbkdf2-sha256";

        private const int _SaltBytes = 16;
        private const int _HashBytes = 32;

        /// <summary>
        /// Hash a password with a new salt.
        /// </summary>
        /// <param name="password">Plaintext password.</param>
        /// <returns>The hash, salt, and algorithm to store. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="password"/> is null or empty.</exception>
        public static PasswordHash Hash(string password)
        {
            return Hash(password, Iterations);
        }

        /// <summary>
        /// Hash a password with a new salt and a given iteration count (tests use a low count).
        /// </summary>
        /// <param name="password">Plaintext password.</param>
        /// <param name="iterations">Iterations, at least 1.</param>
        /// <returns>The hash, salt, and algorithm to store. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="password"/> is null or empty.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="iterations"/> is below 1.</exception>
        public static PasswordHash Hash(string password, int iterations)
        {
            ArgumentException.ThrowIfNullOrEmpty(password);
            ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 1);
            byte[] salt = RandomNumberGenerator.GetBytes(_SaltBytes);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, _HashBytes);
            return new PasswordHash(Convert.ToBase64String(hash), Convert.ToBase64String(salt), AlgorithmName + ":" + iterations.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Verify a password against a stored hash in constant time.
        /// </summary>
        /// <param name="password">Plaintext password.</param>
        /// <param name="hash">Stored hash (base64).</param>
        /// <param name="salt">Stored salt (base64).</param>
        /// <param name="algorithm">Stored algorithm.</param>
        /// <returns>True when the password matches. False for any malformed stored value.</returns>
        public static bool Verify(string? password, string? hash, string? salt, string? algorithm)
        {
            if (String.IsNullOrEmpty(password) || String.IsNullOrEmpty(hash) || String.IsNullOrEmpty(salt) || String.IsNullOrEmpty(algorithm)) return false;
            string[] parts = algorithm.Split(':');
            int iterations;
            if (parts.Length != 2 || !String.Equals(parts[0], AlgorithmName, StringComparison.Ordinal)) return false;
            if (!Int32.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations) || iterations < 1) return false;
            byte[] expected;
            byte[] saltBytes;
            try
            {
                expected = Convert.FromBase64String(hash);
                saltBytes = Convert.FromBase64String(salt);
            }
            catch (FormatException)
            {
                return false;
            }

            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), saltBytes, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
    }
}
