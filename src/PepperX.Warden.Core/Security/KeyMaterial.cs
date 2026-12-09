namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Security.Cryptography;

    /// <summary>
    /// Helpers for the 32-byte AES-256 keys Warden is configured with (base64 in settings). This type is
    /// thread-safe.
    /// </summary>
    public static class KeyMaterial
    {
        /// <summary>
        /// Length of every key, in bytes: 32.
        /// </summary>
        public const int KeyLengthBytes = 32;

        /// <summary>
        /// Generate a random key, base64 encoded.
        /// </summary>
        /// <returns>The key. Never null.</returns>
        public static string Generate()
        {
            byte[] key = RandomNumberGenerator.GetBytes(KeyLengthBytes);
            return Convert.ToBase64String(key);
        }

        /// <summary>
        /// Decode a base64 key and check its length.
        /// </summary>
        /// <param name="value">Base64 text. Null or empty fails.</param>
        /// <param name="key">The decoded key on success, otherwise null.</param>
        /// <returns>True when the value is base64 of exactly <see cref="KeyLengthBytes"/> bytes.</returns>
        public static bool TryDecode(string? value, out byte[]? key)
        {
            key = null;
            if (String.IsNullOrWhiteSpace(value)) return false;
            byte[] buffer = new byte[value.Length];
            int written;
            if (!Convert.TryFromBase64String(value.Trim(), buffer, out written)) return false;
            if (written != KeyLengthBytes) return false;
            key = new byte[KeyLengthBytes];
            Buffer.BlockCopy(buffer, 0, key, 0, KeyLengthBytes);
            return true;
        }

        /// <summary>
        /// Whether every byte of a key is zero (a placeholder, not a key).
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>True when all bytes are zero.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
        public static bool IsAllZero(byte[] key)
        {
            ArgumentNullException.ThrowIfNull(key);
            foreach (byte b in key)
            {
                if (b != 0) return false;
            }

            return true;
        }
    }
}
