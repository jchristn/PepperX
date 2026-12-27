namespace PepperX.Core.Security
{
    using System;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Encrypts secrets at rest: AES-256-GCM under a 32-byte key with a random 12-byte nonce per secret. Stored form:
    /// <c>v1.</c> plus base64 of nonce, tag, and ciphertext. Warden credential secrets (D10) and SMB account NT one-way function
    /// values (archive/FILE_PROTOCOLS_PLAN.md FP8) use it. Thread-safe.
    /// </summary>
    public class SecretProtector
    {
        /// <summary>
        /// Key length in bytes.
        /// </summary>
        public const int KeyBytes = 32;

        private const string _Prefix = "v1.";
        private const int _NonceBytes = 12;
        private const int _TagBytes = 16;
        private readonly byte[] _Key;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">A 32-byte key.</param>
        /// <exception cref="ArgumentException"><paramref name="key"/> is not 32 bytes.</exception>
        public SecretProtector(byte[] key)
        {
            ArgumentNullException.ThrowIfNull(key);
            if (key.Length != KeyBytes) throw new ArgumentException("The secret encryption key must be 32 bytes.", nameof(key));
            _Key = (byte[])key.Clone();
        }

        /// <summary>
        /// Encrypt a secret.
        /// </summary>
        /// <param name="plaintext">Secret.</param>
        /// <returns>The stored form. Never null.</returns>
        public string Protect(string plaintext)
        {
            ArgumentNullException.ThrowIfNull(plaintext);
            return ProtectBytes(Encoding.UTF8.GetBytes(plaintext));
        }

        /// <summary>
        /// Encrypt secret bytes.
        /// </summary>
        /// <param name="data">Secret.</param>
        /// <returns>The stored form. Never null.</returns>
        public string ProtectBytes(byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);
            byte[] nonce = RandomNumberGenerator.GetBytes(_NonceBytes);
            byte[] tag = new byte[_TagBytes];
            byte[] cipher = new byte[data.Length];
            using (AesGcm aes = new AesGcm(_Key, _TagBytes))
            {
                aes.Encrypt(nonce, data, cipher, tag);
            }

            byte[] packed = new byte[_NonceBytes + _TagBytes + cipher.Length];
            Buffer.BlockCopy(nonce, 0, packed, 0, _NonceBytes);
            Buffer.BlockCopy(tag, 0, packed, _NonceBytes, _TagBytes);
            Buffer.BlockCopy(cipher, 0, packed, _NonceBytes + _TagBytes, cipher.Length);
            return _Prefix + Convert.ToBase64String(packed);
        }

        /// <summary>
        /// Decrypt a stored secret.
        /// </summary>
        /// <param name="stored">Stored form from <see cref="Protect"/>.</param>
        /// <param name="plaintext">The secret, or null on failure.</param>
        /// <returns>True when the value decrypted and authenticated under this key.</returns>
        public bool TryUnprotect(string? stored, out string? plaintext)
        {
            plaintext = null;
            if (!TryUnprotectBytes(stored, out byte[]? data) || data == null) return false;
            plaintext = Encoding.UTF8.GetString(data);
            return true;
        }

        /// <summary>
        /// Decrypt stored secret bytes.
        /// </summary>
        /// <param name="stored">Stored form from <see cref="ProtectBytes"/>.</param>
        /// <param name="data">The secret, or null on failure.</param>
        /// <returns>True when the value decrypted and authenticated under this key.</returns>
        public bool TryUnprotectBytes(string? stored, out byte[]? data)
        {
            data = null;
            if (stored == null || !stored.StartsWith(_Prefix, StringComparison.Ordinal)) return false;
            byte[] packed;
            try
            {
                packed = Convert.FromBase64String(stored.Substring(_Prefix.Length));
            }
            catch (FormatException)
            {
                return false;
            }

            if (packed.Length < _NonceBytes + _TagBytes) return false;
            byte[] plain = new byte[packed.Length - _NonceBytes - _TagBytes];
            try
            {
                using (AesGcm aes = new AesGcm(_Key, _TagBytes))
                {
                    aes.Decrypt(packed.AsSpan(0, _NonceBytes), packed.AsSpan(_NonceBytes + _TagBytes), packed.AsSpan(_NonceBytes, _TagBytes), plain);
                }
            }
            catch (CryptographicException)
            {
                return false;
            }

            data = plain;
            return true;
        }
    }
}
