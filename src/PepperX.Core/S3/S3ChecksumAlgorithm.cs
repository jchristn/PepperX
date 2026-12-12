namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// The Amazon S3 flexible checksum algorithms (CRC32, CRC32C, CRC64NVME, SHA1, SHA256), shared by the node and
    /// Warden: their wire names (<c>x-amz-checksum-algorithm</c>, <c>x-amz-sdk-checksum-algorithm</c>), header names
    /// (<c>x-amz-checksum-crc64nvme</c>), digest lengths, incremental hashers (<see cref="S3ChecksumHasher"/>), and the
    /// base64 rendering Amazon S3 uses (a CRC's bytes big-endian). Holds no state; thread-safe.
    /// </summary>
    public static class S3ChecksumAlgorithm
    {
        #region Public-Members

        /// <summary>
        /// Prefix of the header that carries a checksum value: <c>x-amz-checksum-</c> plus the lowercase algorithm name.
        /// </summary>
        public const string HeaderPrefix = "x-amz-checksum-";

        /// <summary>
        /// Every algorithm, in the order Amazon S3 documents them. Excludes <see cref="S3ChecksumAlgorithmEnum.None"/>.
        /// </summary>
        public static IReadOnlyList<S3ChecksumAlgorithmEnum> All
        {
            get
            {
                return _All;
            }
        }

        #endregion

        #region Private-Members

        private static readonly S3ChecksumAlgorithmEnum[] _All = new S3ChecksumAlgorithmEnum[]
        {
            S3ChecksumAlgorithmEnum.Crc32,
            S3ChecksumAlgorithmEnum.Crc32c,
            S3ChecksumAlgorithmEnum.Crc64Nvme,
            S3ChecksumAlgorithmEnum.Sha1,
            S3ChecksumAlgorithmEnum.Sha256
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// The algorithm's wire name: <c>CRC32</c>, <c>CRC32C</c>, <c>CRC64NVME</c>, <c>SHA1</c>, or <c>SHA256</c>.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <returns>The wire name.</returns>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is <see cref="S3ChecksumAlgorithmEnum.None"/>
        /// or not defined.</exception>
        public static string Name(S3ChecksumAlgorithmEnum algorithm)
        {
            switch (algorithm)
            {
                case S3ChecksumAlgorithmEnum.Crc32: return "CRC32";
                case S3ChecksumAlgorithmEnum.Crc32c: return "CRC32C";
                case S3ChecksumAlgorithmEnum.Crc64Nvme: return "CRC64NVME";
                case S3ChecksumAlgorithmEnum.Sha1: return "SHA1";
                case S3ChecksumAlgorithmEnum.Sha256: return "SHA256";
                default: throw new ArgumentException("No checksum algorithm " + algorithm + ".", nameof(algorithm));
            }
        }

        /// <summary>
        /// The header that carries the algorithm's value, for example <c>x-amz-checksum-crc64nvme</c>.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <returns>The lowercase header name.</returns>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is <see cref="S3ChecksumAlgorithmEnum.None"/>
        /// or not defined.</exception>
        public static string HeaderName(S3ChecksumAlgorithmEnum algorithm)
        {
            return HeaderPrefix + Name(algorithm).ToLowerInvariant();
        }

        /// <summary>
        /// Digest length in bytes: 4 for CRC32 and CRC32C, 8 for CRC64NVME, 20 for SHA1, 32 for SHA256.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <returns>The length.</returns>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is <see cref="S3ChecksumAlgorithmEnum.None"/>
        /// or not defined.</exception>
        public static int DigestLength(S3ChecksumAlgorithmEnum algorithm)
        {
            switch (algorithm)
            {
                case S3ChecksumAlgorithmEnum.Crc32: return 4;
                case S3ChecksumAlgorithmEnum.Crc32c: return 4;
                case S3ChecksumAlgorithmEnum.Crc64Nvme: return 8;
                case S3ChecksumAlgorithmEnum.Sha1: return 20;
                case S3ChecksumAlgorithmEnum.Sha256: return 32;
                default: throw new ArgumentException("No checksum algorithm " + algorithm + ".", nameof(algorithm));
            }
        }

        /// <summary>
        /// Parse a wire name (<c>CRC64NVME</c>), without regard to case and surrounding whitespace.
        /// </summary>
        /// <param name="name">The name, or null.</param>
        /// <param name="algorithm">The algorithm, or <see cref="S3ChecksumAlgorithmEnum.None"/> when the name is not
        /// one.</param>
        /// <returns>True when the name is an algorithm.</returns>
        public static bool TryParse(string? name, out S3ChecksumAlgorithmEnum algorithm)
        {
            algorithm = S3ChecksumAlgorithmEnum.None;
            if (String.IsNullOrWhiteSpace(name)) return false;
            string trimmed = name.Trim();
            foreach (S3ChecksumAlgorithmEnum candidate in _All)
            {
                if (String.Equals(trimmed, Name(candidate), StringComparison.OrdinalIgnoreCase))
                {
                    algorithm = candidate;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Parse a checksum header name (<c>x-amz-checksum-crc32c</c>), without regard to case. The
        /// <c>x-amz-checksum-algorithm</c>, <c>x-amz-checksum-type</c>, and <c>x-amz-checksum-mode</c> headers are not
        /// checksum values and do not parse.
        /// </summary>
        /// <param name="headerName">The header name, or null.</param>
        /// <param name="algorithm">The algorithm, or <see cref="S3ChecksumAlgorithmEnum.None"/>.</param>
        /// <returns>True when the header carries a checksum value.</returns>
        public static bool TryParseHeaderName(string? headerName, out S3ChecksumAlgorithmEnum algorithm)
        {
            algorithm = S3ChecksumAlgorithmEnum.None;
            if (String.IsNullOrEmpty(headerName)) return false;
            if (!headerName.StartsWith(HeaderPrefix, StringComparison.OrdinalIgnoreCase)) return false;
            return TryParse(headerName.Substring(HeaderPrefix.Length), out algorithm);
        }

        /// <summary>
        /// The algorithm as the object model stores it (<see cref="ChecksumAlgorithmEnum"/>, S06).
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <returns>The stored algorithm.</returns>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is <see cref="S3ChecksumAlgorithmEnum.None"/>
        /// or not defined.</exception>
        public static ChecksumAlgorithmEnum ToStored(S3ChecksumAlgorithmEnum algorithm)
        {
            switch (algorithm)
            {
                case S3ChecksumAlgorithmEnum.Crc32: return ChecksumAlgorithmEnum.Crc32;
                case S3ChecksumAlgorithmEnum.Crc32c: return ChecksumAlgorithmEnum.Crc32c;
                case S3ChecksumAlgorithmEnum.Crc64Nvme: return ChecksumAlgorithmEnum.Crc64Nvme;
                case S3ChecksumAlgorithmEnum.Sha1: return ChecksumAlgorithmEnum.Sha1;
                case S3ChecksumAlgorithmEnum.Sha256: return ChecksumAlgorithmEnum.Sha256;
                default: throw new ArgumentException("No checksum algorithm " + algorithm + ".", nameof(algorithm));
            }
        }

        /// <summary>
        /// The algorithm of a stored checksum (<see cref="ChecksumAlgorithmEnum"/>, S06).
        /// </summary>
        /// <param name="algorithm">The stored algorithm.</param>
        /// <returns>The algorithm.</returns>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is not defined.</exception>
        public static S3ChecksumAlgorithmEnum FromStored(ChecksumAlgorithmEnum algorithm)
        {
            switch (algorithm)
            {
                case ChecksumAlgorithmEnum.Crc32: return S3ChecksumAlgorithmEnum.Crc32;
                case ChecksumAlgorithmEnum.Crc32c: return S3ChecksumAlgorithmEnum.Crc32c;
                case ChecksumAlgorithmEnum.Crc64Nvme: return S3ChecksumAlgorithmEnum.Crc64Nvme;
                case ChecksumAlgorithmEnum.Sha1: return S3ChecksumAlgorithmEnum.Sha1;
                case ChecksumAlgorithmEnum.Sha256: return S3ChecksumAlgorithmEnum.Sha256;
                default: throw new ArgumentException("No checksum algorithm " + algorithm + ".", nameof(algorithm));
            }
        }

        /// <summary>
        /// Create an incremental hasher for the algorithm. The caller disposes it.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <returns>A new hasher.</returns>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is <see cref="S3ChecksumAlgorithmEnum.None"/>
        /// or not defined.</exception>
        public static S3ChecksumHasher CreateHasher(S3ChecksumAlgorithmEnum algorithm)
        {
            return new S3ChecksumHasher(algorithm);
        }

        /// <summary>
        /// Compute a buffer's checksum and render it in base64, as the <c>x-amz-checksum-&lt;algorithm&gt;</c> header
        /// carries it.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <param name="data">The bytes.</param>
        /// <returns>The base64 checksum.</returns>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is <see cref="S3ChecksumAlgorithmEnum.None"/>
        /// or not defined.</exception>
        public static string ComputeBase64(S3ChecksumAlgorithmEnum algorithm, ReadOnlySpan<byte> data)
        {
            using (S3ChecksumHasher hasher = new S3ChecksumHasher(algorithm))
            {
                hasher.Append(data);
                return hasher.GetBase64AndReset();
            }
        }

        /// <summary>
        /// Whether a header value is a well-formed checksum for the algorithm: base64 that decodes to exactly
        /// <see cref="DigestLength"/> bytes. Says nothing about whether it matches a payload.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <param name="value">The base64 value, or null.</param>
        /// <returns>True when well formed.</returns>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is <see cref="S3ChecksumAlgorithmEnum.None"/>
        /// or not defined.</exception>
        public static bool IsWellFormed(S3ChecksumAlgorithmEnum algorithm, string? value)
        {
            int length = DigestLength(algorithm);
            if (String.IsNullOrEmpty(value)) return false;
            byte[] decoded = new byte[length + 3];
            int written;
            if (!Convert.TryFromBase64String(value, decoded, out written)) return false;
            return written == length;
        }

        #endregion
    }
}
