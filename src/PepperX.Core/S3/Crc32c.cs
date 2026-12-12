namespace PepperX.Core.S3
{
    using System;
    using System.Buffers.Binary;
    using System.IO.Hashing;
    using System.Numerics;

    /// <summary>
    /// CRC-32C (Castagnoli): reflected polynomial <c>0x82F63B78</c>, initial value and final XOR <c>0xFFFFFFFF</c>.
    /// The check value of the ASCII string <c>123456789</c> is <c>0xE3069283</c>. Uses the processor's CRC32C
    /// instruction where available (<see cref="BitOperations.Crc32C(uint, ulong)"/>). Like
    /// <see cref="System.IO.Hashing.Crc32"/>, <see cref="NonCryptographicHashAlgorithm.GetCurrentHash()"/> writes the value
    /// little-endian; S3 renders it big-endian (<see cref="S3ChecksumHasher"/>). Not thread-safe.
    /// </summary>
    public sealed class Crc32c : NonCryptographicHashAlgorithm
    {
        #region Private-Members

        private const uint _Initial = 0xFFFFFFFFu;

        private uint _Crc = _Initial;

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
            return Update(_Initial, source) ^ _Initial;
        }

        /// <summary>
        /// Add bytes to the running CRC.
        /// </summary>
        /// <param name="source">Bytes to add.</param>
        public override void Append(ReadOnlySpan<byte> source)
        {
            _Crc = Update(_Crc, source);
        }

        /// <summary>
        /// Return to the initial state.
        /// </summary>
        public override void Reset()
        {
            _Crc = _Initial;
        }

        /// <summary>
        /// The CRC of the bytes appended so far, without resetting.
        /// </summary>
        /// <returns>The CRC value.</returns>
        public uint GetCurrentHashAsUInt32()
        {
            return _Crc ^ _Initial;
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

        #region Private-Methods

        private static uint Update(uint crc, ReadOnlySpan<byte> source)
        {
            while (source.Length >= 8)
            {
                crc = BitOperations.Crc32C(crc, BinaryPrimitives.ReadUInt64LittleEndian(source));
                source = source.Slice(8);
            }

            for (int i = 0; i < source.Length; i++)
            {
                crc = BitOperations.Crc32C(crc, source[i]);
            }

            return crc;
        }

        #endregion
    }
}
