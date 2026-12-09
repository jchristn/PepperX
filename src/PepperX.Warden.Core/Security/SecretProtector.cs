namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Encrypts credential secrets at rest (D10): AES-256-GCM under <c>Auth.SecretEncryptionKey</c> with a random
    /// 12-byte nonce per secret. Stored form: <c>v1.</c> plus base64 of nonce, tag, and ciphertext. Thread-safe.
    /// </summary>
    public class SecretProtector
    {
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
            if (key.Length != 32) throw new ArgumentException("The secret encryption key must be 32 bytes.", nameof(key));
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
            byte[] data = Encoding.UTF8.GetBytes(plaintext);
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
            byte[] cipher = new byte[packed.Length - _NonceBytes - _TagBytes];
            byte[] data = new byte[cipher.Length];
            try
            {
                using (AesGcm aes = new AesGcm(_Key, _TagBytes))
                {
                    aes.Decrypt(packed.AsSpan(0, _NonceBytes), packed.AsSpan(_NonceBytes + _TagBytes), packed.AsSpan(_NonceBytes, _TagBytes), data);
                }
            }
            catch (CryptographicException)
            {
                return false;
            }

            plaintext = Encoding.UTF8.GetString(data);
            return true;
        }
    }
}
