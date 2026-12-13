namespace PepperX.Core.S3
{
    using System;
    using System.Buffers.Binary;
    using System.IO.Hashing;

    /// <summary>
    /// CRC-64/NVME, the full-object checksum Amazon S3 computes by default: reflected polynomial
    /// <c>0x9A6C9329AC4BC9B5</c>, initial value and final XOR <c>0xFFFFFFFFFFFFFFFF</c>. The check value of the ASCII
    /// string <c>123456789</c> is <c>0xAE8B14860A799888</c>. Not the CRC-64 Redis uses
    /// (<c>PepperX.Core.DataTypes.Rdb.Crc64</c>). Computed by <see cref="Crc64"/> with
    /// <see cref="Crc64ParameterSet.Nvme"/> (System.IO.Hashing 11), which folds 128-bit lanes with carry-less
    /// multiplication (PMULL on ARM64, PCLMULQDQ on x64) and falls back to tables elsewhere: at memory speed where the
    /// slicing-by-8 tables this class used before ran at about 2 GB/s (S31.1). Like <see cref="System.IO.Hashing.Crc64"/>,
    /// <see cref="NonCryptographicHashAlgorithm.GetCurrentHash()"/> writes the value little-endian; S3 renders it
    /// big-endian (<see cref="S3ChecksumHasher"/>). Not thread-safe.
    /// </summary>
    public sealed class Crc64Nvme : NonCryptographicHashAlgorithm
    {
        #region Private-Members

        private readonly Crc64 _Crc = new Crc64(Crc64ParameterSet.Nvme);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the initial state.
        /// </summary>
        public Crc64Nvme()
            : base(8)
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compute the CRC-64/NVME of a buffer.
        /// </summary>
        /// <param name="source">Bytes to hash.</param>
        /// <returns>The CRC value.</returns>
        public static ulong HashToUInt64(ReadOnlySpan<byte> source)
        {
            return Crc64.HashToUInt64(Crc64ParameterSet.Nvme, source);
        }

        /// <summary>
        /// Add bytes to the running CRC.
        /// </summary>
        /// <param name="source">Bytes to add.</param>
        public override void Append(ReadOnlySpan<byte> source)
        {
            _Crc.Append(source);
        }

        /// <summary>
        /// Return to the initial state.
        /// </summary>
        public override void Reset()
        {
            _Crc.Reset();
        }

        /// <summary>
        /// The CRC of the bytes appended so far, without resetting.
        /// </summary>
        /// <returns>The CRC value.</returns>
        public ulong GetCurrentHashAsUInt64()
        {
            return _Crc.GetCurrentHashAsUInt64();
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Write the current CRC little-endian.
        /// </summary>
        /// <param name="destination">Destination of at least 8 bytes.</param>
        protected override void GetCurrentHashCore(Span<byte> destination)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(destination, GetCurrentHashAsUInt64());
        }

        #endregion
    }
}
