namespace PepperX.Core.S3
{
    using System;
    using System.Buffers.Binary;
    using System.IO.Hashing;

    /// <summary>
    /// CRC-32C (Castagnoli): reflected polynomial <c>0x82F63B78</c>, initial value and final XOR <c>0xFFFFFFFF</c>.
    /// The check value of the ASCII string <c>123456789</c> is <c>0xE3069283</c>. Computed by <see cref="Crc32"/> with
    /// <see cref="Crc32ParameterSet.Crc32C"/> (System.IO.Hashing 11), which folds 128-bit lanes with carry-less
    /// multiplication (PMULL on ARM64, PCLMULQDQ on x64): about three times the rate of the CRC32C instruction one
    /// word at a time, which this class used before (S31.1). Like
    /// <see cref="System.IO.Hashing.Crc32"/>, <see cref="NonCryptographicHashAlgorithm.GetCurrentHash()"/> writes the value
    /// little-endian; S3 renders it big-endian (<see cref="S3ChecksumHasher"/>). Not thread-safe.
    /// </summary>
    public sealed class Crc32c : NonCryptographicHashAlgorithm
    {
        #region Private-Members

        private readonly Crc32 _Crc = new Crc32(Crc32ParameterSet.Crc32C);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the initial state.
        /// </summary>
        public Crc32c()
            : base(4)
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compute the CRC-32C of a buffer.
        /// </summary>
        /// <param name="source">Bytes to hash.</param>
        /// <returns>The CRC value.</returns>
        public static uint HashToUInt32(ReadOnlySpan<byte> source)
        {
            return Crc32.HashToUInt32(Crc32ParameterSet.Crc32C, source);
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
        public uint GetCurrentHashAsUInt32()
        {
            return _Crc.GetCurrentHashAsUInt32();
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Write the current CRC little-endian.
        /// </summary>
        /// <param name="destination">Destination of at least 4 bytes.</param>
        protected override void GetCurrentHashCore(Span<byte> destination)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(destination, GetCurrentHashAsUInt32());
        }

        #endregion
    }
}
