namespace PepperX.Core.S3
{
    using System;
    using System.Security.Cryptography;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The <c>Content-MD5</c> request header (RFC 1864, as Amazon S3 uses it): the base64 encoding of the 16-byte MD5
    /// digest of the request body, decoded from any <c>aws-chunked</c> framing. Parsing and comparison for the node and
    /// Warden alike. Thread-safe (stateless).
    /// </summary>
    public static class ContentMd5
    {
        #region Public-Members

        /// <summary>
        /// The header name, <c>Content-MD5</c>.
        /// </summary>
        public const string HeaderName = "Content-MD5";

        /// <summary>
        /// Length of an MD5 digest, in bytes (16).
        /// </summary>
        public const int DigestLength = 16;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a <c>Content-MD5</c> header value into the digest it names. Surrounding whitespace is ignored; anything
        /// else that is not standard base64 of exactly 16 bytes is refused, as Amazon S3 refuses it.
        /// </summary>
        /// <param name="value">The header value, or null when the request has no such header.</param>
        /// <returns>The 16-byte digest, or null when <paramref name="value"/> is null (no header).</returns>
        /// <exception cref="InvalidContentDigestException">The value is present but malformed (empty included).</exception>
        public static byte[]? Parse(string? value)
        {
            if (value == null) return null;
            string trimmed = value.Trim();
            byte[] digest = new byte[DigestLength];
            if (trimmed.Length != 24
                || !Convert.TryFromBase64String(trimmed, digest, out int written)
                || written != DigestLength)
            {
                throw new InvalidContentDigestException("The Content-MD5 you specified is not valid.");
            }

            return digest;
        }

        /// <summary>
        /// The <c>Content-MD5</c> header value for a body.
        /// </summary>
        /// <param name="body">The body bytes.</param>
        /// <returns>The base64 MD5 digest.</returns>
        public static string Compute(ReadOnlySpan<byte> body)
        {
            return Convert.ToBase64String(MD5.HashData(body));
        }

        /// <summary>
        /// Refuse a body whose MD5 differs from the expected digest.
        /// </summary>
        /// <param name="expected">The digest the header named.</param>
        /// <param name="actual">The digest of the body as received.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="ContentDigestMismatchException">The digests differ.</exception>
        public static void Verify(byte[] expected, byte[] actual)
        {
            if (expected == null) throw new ArgumentNullException(nameof(expected));
            if (actual == null) throw new ArgumentNullException(nameof(actual));
            if (!CryptographicOperations.FixedTimeEquals(expected, actual))
            {
                throw new ContentDigestMismatchException("The Content-MD5 you specified did not match what we received.");
            }
        }

        /// <summary>
        /// Refuse a body whose MD5, as a hexadecimal string (the form the storage drivers record), differs from the
        /// expected digest.
        /// </summary>
        /// <param name="expected">The digest the header named.</param>
        /// <param name="actualHex">The hexadecimal MD5 of the body as stored, either case.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="ContentDigestMismatchException">The digests differ, or <paramref name="actualHex"/> is not a hexadecimal MD5.</exception>
        public static void VerifyHex(byte[] expected, string actualHex)
        {
            if (expected == null) throw new ArgumentNullException(nameof(expected));
            if (actualHex == null) throw new ArgumentNullException(nameof(actualHex));
            byte[] actual;
            try
            {
                actual = Convert.FromHexString(actualHex);
            }
            catch (FormatException ex)
            {
                throw new ContentDigestMismatchException("The stored MD5 is not a hexadecimal digest.", ex);
            }

            Verify(expected, actual);
        }

        #endregion
    }
}
