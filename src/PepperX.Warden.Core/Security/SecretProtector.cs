namespace PepperX.Warden.Core.Security
{
    using System;

    /// <summary>
    /// Encrypts credential secrets at rest (D10): AES-256-GCM under <c>Auth.SecretEncryptionKey</c> with a random
    /// 12-byte nonce per secret. Stored form: <c>v1.</c> plus base64 of nonce, tag, and ciphertext. Thread-safe. The
    /// implementation is <see cref="PepperX.Core.Security.SecretProtector"/>, shared with SMB account storage.
    /// </summary>
    public class SecretProtector : PepperX.Core.Security.SecretProtector
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">A 32-byte key.</param>
        /// <exception cref="ArgumentException"><paramref name="key"/> is not 32 bytes.</exception>
        public SecretProtector(byte[] key) : base(key)
        {
        }
    }
}
