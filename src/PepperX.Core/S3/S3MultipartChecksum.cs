namespace PepperX.Core.S3
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Multipart checksums (S11 in <c>S3_IMPROVEMENTS_PLAN.md</c>): which checksum types an algorithm allows, the
    /// <c>COMPOSITE</c> checksum of a completed upload (the algorithm over the concatenated binary part checksums, with a
    /// <c>-N</c> suffix), and the <c>FULL_OBJECT</c> checksum of a CRC algorithm combined from the part checksums and
    /// sizes without reading the bytes again (the zlib <c>crc32_combine</c> method, generalized to the reflected
    /// CRC32, CRC32C, and CRC64NVME polynomials). Holds no state beyond immutable tables; thread-safe.
    /// </summary>
    public static class S3MultipartChecksum
    {
        #region Public-Members

        /// <summary>
        /// The wire name of the full-object checksum type: <c>FULL_OBJECT</c>.
        /// </summary>
        public const string FullObjectName = "FULL_OBJECT";

        /// <summary>
        /// The wire name of the composite checksum type: <c>COMPOSITE</c>.
        /// </summary>
        public const string CompositeName = "COMPOSITE";

        #endregion

        #region Private-Members

        // Reflected polynomials (bit 0 is the x^(width-1) coefficient, as the table-driven implementations use them).
        private const ulong _Crc32Polynomial = 0xEDB88320UL;
        private const ulong _Crc32cPolynomial = 0x82F63B78UL;
        private const ulong _Crc64NvmePolynomial = 0x9A6C9329AC4BC9B5UL;

        // x^(2^k) modulo each polynomial for k = 0..66: enough for any length in bytes up to 2^63 (shifted by 3 bits).
        private const int _PowerCount = 67;
        private static readonly ulong[] _Crc32Powers = BuildPowers(32, _Crc32Polynomial);
        private static readonly ulong[] _Crc32cPowers = BuildPowers(32, _Crc32cPolynomial);
        private static readonly ulong[] _Crc64NvmePowers = BuildPowers(64, _Crc64NvmePolynomial);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether an algorithm can make a <c>FULL_OBJECT</c> checksum of a multipart upload: the CRC algorithms
        /// (CRC32, CRC32C, CRC64NVME), whose part checksums combine into the whole object's.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <returns>True for CRC32, CRC32C, and CRC64NVME.</returns>
        public static bool SupportsFullObject(S3ChecksumAlgorithmEnum algorithm)
        {
            return algorithm == S3ChecksumAlgorithmEnum.Crc32
                || algorithm == S3ChecksumAlgorithmEnum.Crc32c
                || algorithm == S3ChecksumAlgorithmEnum.Crc64Nvme;
        }

        /// <summary>
        /// Whether an algorithm can make a <c>COMPOSITE</c> checksum of a multipart upload: every algorithm but
        /// CRC64NVME, as Amazon S3 allows.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <returns>True for CRC32, CRC32C, SHA1, and SHA256.</returns>
        public static bool SupportsComposite(S3ChecksumAlgorithmEnum algorithm)
        {
            return algorithm == S3ChecksumAlgorithmEnum.Crc32
                || algorithm == S3ChecksumAlgorithmEnum.Crc32c
                || algorithm == S3ChecksumAlgorithmEnum.Sha1
                || algorithm == S3ChecksumAlgorithmEnum.Sha256;
        }

        /// <summary>
        /// The checksum type a multipart upload gets when <c>CreateMultipartUpload</c> names an algorithm but no type:
        /// <c>FULL_OBJECT</c> for CRC64NVME (the only type it allows), <c>COMPOSITE</c> for the others.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <returns>The default type.</returns>
        public static ChecksumTypeEnum DefaultType(S3ChecksumAlgorithmEnum algorithm)
        {
            return algorithm == S3ChecksumAlgorithmEnum.Crc64Nvme ? ChecksumTypeEnum.FullObject : ChecksumTypeEnum.Composite;
        }

        /// <summary>
        /// The wire name of a checksum type: <c>FULL_OBJECT</c> or <c>COMPOSITE</c>.
        /// </summary>
        /// <param name="type">The type.</param>
        /// <returns>The wire name.</returns>
        public static string TypeName(ChecksumTypeEnum type)
        {
            return type == ChecksumTypeEnum.Composite ? CompositeName : FullObjectName;
        }

        /// <summary>
        /// Parse a checksum type's wire name (<c>FULL_OBJECT</c> or <c>COMPOSITE</c>), without regard to case.
        /// </summary>
        /// <param name="value">The value, or null.</param>
        /// <param name="type">The type, when the value names one.</param>
        /// <returns>True when the value names a type.</returns>
        public static bool TryParseType(string? value, out ChecksumTypeEnum type)
        {
            type = ChecksumTypeEnum.FullObject;
            string? trimmed = value?.Trim();
            if (String.Equals(trimmed, FullObjectName, StringComparison.OrdinalIgnoreCase)) return true;
            if (String.Equals(trimmed, CompositeName, StringComparison.OrdinalIgnoreCase))
            {
                type = ChecksumTypeEnum.Composite;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Check that a checksum type is allowed with an algorithm, as Amazon S3 checks it on
        /// <c>CreateMultipartUpload</c>.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <param name="type">The type.</param>
        /// <exception cref="InvalidChecksumException">The algorithm does not allow the type (FULL_OBJECT with SHA1 or
        /// SHA256, COMPOSITE with CRC64NVME).</exception>
        public static void RequireAllowed(S3ChecksumAlgorithmEnum algorithm, ChecksumTypeEnum type)
        {
            bool allowed = type == ChecksumTypeEnum.FullObject ? SupportsFullObject(algorithm) : SupportsComposite(algorithm);
            if (!allowed)
            {
                throw new InvalidChecksumException("The " + TypeName(type) + " checksum type cannot be used with the "
                    + S3ChecksumAlgorithm.Name(algorithm).ToLowerInvariant() + " checksum algorithm.");
            }
        }

        /// <summary>
        /// The <c>COMPOSITE</c> checksum of a multipart upload: the algorithm over the concatenation of the binary part
        /// checksums, in part order, in base64, with <c>-N</c> (the part count) appended.
        /// </summary>
        /// <param name="algorithm">The algorithm (every one but CRC64NVME in Amazon S3; any is computed).</param>
        /// <param name="partChecksums">The part checksums in base64, in part order.</param>
        /// <returns>The composite checksum, for example <c>AAAAAA==-2</c>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="partChecksums"/> is null.</exception>
        /// <exception cref="ArgumentException">There are no parts, or a part checksum is not base64 of the algorithm's
        /// digest length.</exception>
        public static string Composite(S3ChecksumAlgorithmEnum algorithm, IReadOnlyList<string> partChecksums)
        {
            ArgumentNullException.ThrowIfNull(partChecksums);
            if (partChecksums.Count == 0) throw new ArgumentException("A composite checksum needs at least one part.", nameof(partChecksums));
            int length = S3ChecksumAlgorithm.DigestLength(algorithm);
            using (S3ChecksumHasher hasher = S3ChecksumAlgorithm.CreateHasher(algorithm))
            {
                for (int i = 0; i < partChecksums.Count; i++)
                {
                    hasher.Append(Decode(algorithm, partChecksums[i], length, i + 1));
                }
                return hasher.GetBase64AndReset() + "-" + partChecksums.Count.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// The <c>FULL_OBJECT</c> checksum of a multipart upload of a CRC algorithm, combined from each part's checksum
        /// and size: the CRC the whole object would have, without reading it.
        /// </summary>
        /// <param name="algorithm">CRC32, CRC32C, or CRC64NVME.</param>
        /// <param name="partChecksums">The part checksums in base64, in part order.</param>
        /// <param name="partSizes">The part sizes in bytes, in the same order.</param>
        /// <returns>The whole object's checksum in base64.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="ArgumentException">The algorithm is not a CRC, the lists differ in length or are empty, a
        /// size is negative, or a checksum is malformed.</exception>
        public static string CombineFullObject(S3ChecksumAlgorithmEnum algorithm, IReadOnlyList<string> partChecksums, IReadOnlyList<long> partSizes)
        {
            ArgumentNullException.ThrowIfNull(partChecksums);
            ArgumentNullException.ThrowIfNull(partSizes);
            if (!SupportsFullObject(algorithm)) throw new ArgumentException("A full-object checksum of parts needs a CRC algorithm, not " + algorithm + ".", nameof(algorithm));
            if (partChecksums.Count == 0) throw new ArgumentException("A full-object checksum needs at least one part.", nameof(partChecksums));
            if (partChecksums.Count != partSizes.Count) throw new ArgumentException("There must be one size for each part checksum.", nameof(partSizes));

            int length = S3ChecksumAlgorithm.DigestLength(algorithm);
            ulong combined = 0;
            for (int i = 0; i < partChecksums.Count; i++)
            {
                if (partSizes[i] < 0) throw new ArgumentException("Part " + (i + 1) + " has a negative size.", nameof(partSizes));
                ulong crc = ToNumber(Decode(algorithm, partChecksums[i], length, i + 1));
                combined = i == 0 ? crc : Combine(algorithm, combined, crc, partSizes[i]);
            }

            return Convert.ToBase64String(FromNumber(combined, length));
        }

        /// <summary>
        /// Combine two CRCs: the CRC of <c>A</c> followed by <c>B</c>, from the CRC of <c>A</c>, the CRC of <c>B</c>, and
        /// the length of <c>B</c>. Both CRCs are the finished values (after the final XOR), as the checksum headers carry
        /// them.
        /// </summary>
        /// <param name="algorithm">CRC32, CRC32C, or CRC64NVME.</param>
        /// <param name="first">CRC of the first block.</param>
        /// <param name="second">CRC of the second block.</param>
        /// <param name="secondLength">Length of the second block in bytes.</param>
        /// <returns>The CRC of both blocks in order.</returns>
        /// <exception cref="ArgumentException">The algorithm is not a CRC.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="secondLength"/> is negative.</exception>
        public static ulong Combine(S3ChecksumAlgorithmEnum algorithm, ulong first, ulong second, long secondLength)
        {
            if (secondLength < 0) throw new ArgumentOutOfRangeException(nameof(secondLength));
            int width;
            ulong polynomial;
            ulong[] powers;
            switch (algorithm)
            {
                case S3ChecksumAlgorithmEnum.Crc32:
                    width = 32; polynomial = _Crc32Polynomial; powers = _Crc32Powers;
                    break;
                case S3ChecksumAlgorithmEnum.Crc32c:
                    width = 32; polynomial = _Crc32cPolynomial; powers = _Crc32cPowers;
                    break;
                case S3ChecksumAlgorithmEnum.Crc64Nvme:
                    width = 64; polynomial = _Crc64NvmePolynomial; powers = _Crc64NvmePowers;
                    break;
                default:
                    throw new ArgumentException("Only CRCs combine, not " + algorithm + ".", nameof(algorithm));
            }

            // crc(A || B) = crc(A) * x^(8 * len(B)) mod P, XOR crc(B). The initial value and final XOR (all ones for the
            // three algorithms) cancel, as in zlib's crc32_combine.
            ulong shift = PowerOfX((ulong)secondLength, 3, width, polynomial, powers);
            return MultiplyModulo(shift, first, width, polynomial) ^ second;
        }

        #endregion

        #region Private-Methods

        private static byte[] Decode(S3ChecksumAlgorithmEnum algorithm, string checksum, int length, int partNumber)
        {
            if (!S3ChecksumAlgorithm.IsWellFormed(algorithm, checksum))
                throw new ArgumentException("Part " + partNumber + " has no well-formed " + S3ChecksumAlgorithm.Name(algorithm) + " checksum.");
            byte[] decoded = Convert.FromBase64String(checksum);
            if (decoded.Length != length) throw new ArgumentException("Part " + partNumber + " has no well-formed " + S3ChecksumAlgorithm.Name(algorithm) + " checksum.");
            return decoded;
        }

        private static ulong ToNumber(byte[] digest)
        {
            return digest.Length == 4 ? BinaryPrimitives.ReadUInt32BigEndian(digest) : BinaryPrimitives.ReadUInt64BigEndian(digest);
        }

        private static byte[] FromNumber(ulong value, int length)
        {
            byte[] digest = new byte[length];
            if (length == 4) BinaryPrimitives.WriteUInt32BigEndian(digest, (uint)value);
            else BinaryPrimitives.WriteUInt64BigEndian(digest, value);
            return digest;
        }

        /// <summary>
        /// a * b modulo the polynomial, both in the reflected representation (the top bit is x^0).
        /// </summary>
        private static ulong MultiplyModulo(ulong a, ulong b, int width, ulong polynomial)
        {
            if (a == 0) return 0;
            ulong m = 1UL << (width - 1);
            ulong product = 0;
            while (true)
            {
                if ((a & m) != 0)
                {
                    product ^= b;
                    if ((a & (m - 1)) == 0) break;
                }
                m >>= 1;
                b = (b & 1) != 0 ? (b >> 1) ^ polynomial : b >> 1;
            }
            return product;
        }

        /// <summary>
        /// x^(n * 2^k) modulo the polynomial.
        /// </summary>
        private static ulong PowerOfX(ulong n, int k, int width, ulong polynomial, ulong[] powers)
        {
            ulong p = 1UL << (width - 1);
            while (n != 0)
            {
                if ((n & 1) != 0) p = MultiplyModulo(powers[k], p, width, polynomial);
                n >>= 1;
                k++;
            }
            return p;
        }

        private static ulong[] BuildPowers(int width, ulong polynomial)
        {
            ulong[] powers = new ulong[_PowerCount];
            powers[0] = 1UL << (width - 2);
            for (int k = 1; k < _PowerCount; k++) powers[k] = MultiplyModulo(powers[k - 1], powers[k - 1], width, polynomial);
            return powers;
        }

        #endregion
    }
}
