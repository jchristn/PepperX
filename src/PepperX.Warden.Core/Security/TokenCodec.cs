namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Encrypts and decrypts session tokens (D9, W4.3): AES-256-GCM with a random 12-byte nonce, authenticated with a
    /// fixed context string, encoded <c>wt1.</c> plus base64url. Decryption tries the current key, then each previous
    /// key, so keys rotate without logging everyone out. Thread-safe.
    /// </summary>
    public class TokenCodec
    {
        /// <summary>
        /// Token prefix.
        /// </summary>
        public const string Prefix = "wt1.";

        private const int _NonceBytes = 12;
        private const int _TagBytes = 16;
        private const int _MaxTokenLength = 4096;
        private static readonly byte[] _Context = Encoding.ASCII.GetBytes("pepperx-warden-token-v1");
        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        private readonly byte[] _Current;
        private readonly List<byte[]> _Previous = new List<byte[]>();

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="currentKey">Current 32-byte key; used to encrypt.</param>
        /// <param name="previousKeys">Earlier 32-byte keys still accepted for decryption, or null.</param>
        /// <exception cref="ArgumentException">A key is not 32 bytes.</exception>
        public TokenCodec(byte[] currentKey, IEnumerable<byte[]>? previousKeys = null)
        {
            ArgumentNullException.ThrowIfNull(currentKey);
            if (currentKey.Length != 32) throw new ArgumentException("The token encryption key must be 32 bytes.", nameof(currentKey));
            _Current = (byte[])currentKey.Clone();
            if (previousKeys != null)
            {
                foreach (byte[] k in previousKeys)
                {
                    if (k == null || k.Length != 32) throw new ArgumentException("Every previous token key must be 32 bytes.", nameof(previousKeys));
                    _Previous.Add((byte[])k.Clone());
                }
            }
        }

        /// <summary>
        /// Encrypt a payload into a token.
        /// </summary>
        /// <param name="payload">Payload.</param>
        /// <returns>The token.</returns>
        public string Encode(TokenPayload payload)
        {
            ArgumentNullException.ThrowIfNull(payload);
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(payload, _Json);
            byte[] nonce = RandomNumberGenerator.GetBytes(_NonceBytes);
            byte[] packed = new byte[_NonceBytes + _TagBytes + data.Length];
            Buffer.BlockCopy(nonce, 0, packed, 0, _NonceBytes);
            using (AesGcm aes = new AesGcm(_Current, _TagBytes))
            {
                aes.Encrypt(nonce, data, packed.AsSpan(_NonceBytes + _TagBytes), packed.AsSpan(_NonceBytes, _TagBytes), _Context);
            }

            return Prefix + Base64Url.Encode(packed);
        }

        /// <summary>
        /// Decrypt and authenticate a token. Does not check expiry or the session; the authentication service does.
        /// </summary>
        /// <param name="token">Token.</param>
        /// <param name="payload">The payload, or null.</param>
        /// <returns>True when the token decrypts under the current or a previous key.</returns>
        public bool TryDecode(string? token, out TokenPayload? payload)
        {
            payload = null;
            if (String.IsNullOrEmpty(token) || token.Length > _MaxTokenLength || !token.StartsWith(Prefix, StringComparison.Ordinal)) return false;
            byte[]? packed = Base64Url.TryDecode(token.Substring(Prefix.Length));
            if (packed == null || packed.Length <= _NonceBytes + _TagBytes) return false;
            byte[] data = new byte[packed.Length - _NonceBytes - _TagBytes];
            if (!TryDecrypt(_Current, packed, data))
            {
                bool opened = false;
                foreach (byte[] key in _Previous)
                {
                    if (TryDecrypt(key, packed, data))
                    {
                        opened = true;
                        break;
                    }
                }

                if (!opened) return false;
            }

            try
            {
                payload = JsonSerializer.Deserialize<TokenPayload>(data, _Json);
            }
            catch (JsonException)
            {
                payload = null;
            }

            return payload != null && !String.IsNullOrEmpty(payload.SessionId) && !String.IsNullOrEmpty(payload.Nonce);
        }

        private static bool TryDecrypt(byte[] key, byte[] packed, byte[] data)
        {
            try
            {
                using (AesGcm aes = new AesGcm(key, _TagBytes))
                {
                    aes.Decrypt(packed.AsSpan(0, _NonceBytes), packed.AsSpan(_NonceBytes + _TagBytes), packed.AsSpan(_NonceBytes, _TagBytes), data, _Context);
                }

                return true;
            }
            catch (CryptographicException)
            {
                return false;
            }
        }
    }
}
