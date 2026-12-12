namespace PepperX.Core.S3
{
    using System;
    using System.Buffers.Binary;
    using System.IO.Hashing;
    using System.Security.Cryptography;

    /// <summary>
    /// Computes one S3 flexible checksum incrementally over a payload that arrives in pieces, and renders it as Amazon S3
    /// does: the digest bytes (a CRC big-endian) in base64. Create one with
    /// <see cref="S3ChecksumAlgorithm.CreateHasher"/>. Dispose when done. Not thread-safe.
    /// </summary>
    public sealed class S3ChecksumHasher : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The algorithm. Never <see cref="S3ChecksumAlgorithmEnum.None"/>.
        /// </summary>
        public S3ChecksumAlgorithmEnum Algorithm { get; }

        /// <summary>
        /// Digest length in bytes: 4 for CRC32 and CRC32C, 8 for CRC64NVME, 20 for SHA1, 32 for SHA256.
        /// </summary>
        public int DigestLength
        {
            get
            {
                return S3ChecksumAlgorithm.DigestLength(Algorithm);
            }
        }

        #endregion

        #region Private-Members

        private readonly Crc32? _Crc32 = null;
        private readonly Crc32c? _Crc32c = null;
        private readonly Crc64Nvme? _Crc64Nvme = null;
        private readonly IncrementalHash? _Sha = null;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a hasher for an algorithm.
        /// </summary>
        /// <param name="algorithm">The algorithm.</param>
        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is <see cref="S3ChecksumAlgorithmEnum.None"/>
        /// or not defined.</exception>
        public S3ChecksumHasher(S3ChecksumAlgorithmEnum algorithm)
        {
            switch (algorithm)
            {
                case S3ChecksumAlgorithmEnum.Crc32:
                    _Crc32 = new Crc32();
                    break;
                case S3ChecksumAlgorithmEnum.Crc32c:
                    _Crc32c = new Crc32c();
                    break;
                case S3ChecksumAlgorithmEnum.Crc64Nvme:
                    _Crc64Nvme = new Crc64Nvme();
                    break;
                case S3ChecksumAlgorithmEnum.Sha1:
                    _Sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                    break;
                case S3ChecksumAlgorithmEnum.Sha256:
                    _Sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    break;
                default:
                    throw new ArgumentException("No checksum algorithm " + algorithm + ".", nameof(algorithm));
            }

            Algorithm = algorithm;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add payload bytes.
        /// </summary>
        /// <param name="data">Bytes to add.</param>
        /// <exception cref="ObjectDisposedException">The hasher is disposed.</exception>
        public void Append(ReadOnlySpan<byte> data)
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            if (_Crc32 != null) _Crc32.Append(data);
            else if (_Crc32c != null) _Crc32c.Append(data);
            else if (_Crc64Nvme != null) _Crc64Nvme.Append(data);
            else _Sha!.AppendData(data);
        }

        /// <summary>
        /// Add payload bytes from an array.
        /// </summary>
        /// <param name="buffer">Source buffer.</param>
        /// <param name="offset">Offset of the first byte. Minimum 0.</param>
        /// <param name="count">Number of bytes. Minimum 0.</param>
        /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The range is outside the buffer.</exception>
        /// <exception cref="ObjectDisposedException">The hasher is disposed.</exception>
        public void Append(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            Append(new ReadOnlySpan<byte>(buffer, offset, count));
        }

        /// <summary>
        /// The digest of the bytes appended so far, then a reset to the initial state. CRC values are big-endian, as
        /// Amazon S3 renders them.
        /// </summary>
        /// <returns>The digest, <see cref="DigestLength"/> bytes.</returns>
        /// <exception cref="ObjectDisposedException">The hasher is disposed.</exception>
        public byte[] GetDigestAndReset()
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            byte[] digest;
            if (_Crc32 != null)
            {
                digest = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(digest, _Crc32.GetCurrentHashAsUInt32());
                _Crc32.Reset();
            }
            else if (_Crc32c != null)
            {
                digest = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(digest, _Crc32c.GetCurrentHashAsUInt32());
                _Crc32c.Reset();
            }
            else if (_Crc64Nvme != null)
            {
                digest = new byte[8];
                BinaryPrimitives.WriteUInt64BigEndian(digest, _Crc64Nvme.GetCurrentHashAsUInt64());
                _Crc64Nvme.Reset();
            }
            else
            {
                digest = _Sha!.GetHashAndReset();
            }

            return digest;
        }

        /// <summary>
        /// The checksum of the bytes appended so far in base64, as the <c>x-amz-checksum-&lt;algorithm&gt;</c> header
        /// carries it, then a reset to the initial state.
        /// </summary>
        /// <returns>The base64 checksum.</returns>
        /// <exception cref="ObjectDisposedException">The hasher is disposed.</exception>
        public string GetBase64AndReset()
        {
            return Convert.ToBase64String(GetDigestAndReset());
        }

        /// <summary>
        /// Release the SHA state, if any. Safe to call more than once.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            if (_Sha != null) _Sha.Dispose();
        }

        #endregion
    }
}
