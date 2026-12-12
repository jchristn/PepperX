namespace PepperX.Core.S3
{
    using System;
    using System.Buffers.Binary;
    using System.IO.Hashing;

    /// <summary>
    /// CRC-64/NVME, the full-object checksum Amazon S3 computes by default: reflected polynomial
    /// <c>0x9A6C9329AC4BC9B5</c>, initial value and final XOR <c>0xFFFFFFFFFFFFFFFF</c>. The check value of the ASCII
    /// string <c>123456789</c> is <c>0xAE8B14860A799888</c>. Not the CRC-64 Redis uses
    /// (<c>PepperX.Core.DataTypes.Rdb.Crc64</c>). Table-driven, eight bytes per step. Like
    /// <see cref="System.IO.Hashing.Crc64"/>, <see cref="NonCryptographicHashAlgorithm.GetCurrentHash()"/> writes the value
    /// little-endian; S3 renders it big-endian (<see cref="S3ChecksumHasher"/>). Not thread-safe.
    /// </summary>
    public sealed class Crc64Nvme : NonCryptographicHashAlgorithm
    {
        #region Private-Members

        private const ulong _Polynomial = 0x9A6C9329AC4BC9B5UL;
        private const ulong _Initial = 0xFFFFFFFFFFFFFFFFUL;

        private static readonly ulong[][] _Tables = BuildTables();

        private ulong _Crc = _Initial;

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
        public ulong GetCurrentHashAsUInt64()
        {
            return _Crc ^ _Initial;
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

        #region Private-Methods

        private static ulong Update(ulong crc, ReadOnlySpan<byte> source)
        {
            ulong[] t0 = _Tables[0];
            ulong[] t1 = _Tables[1];
            ulong[] t2 = _Tables[2];
            ulong[] t3 = _Tables[3];
            ulong[] t4 = _Tables[4];
            ulong[] t5 = _Tables[5];
            ulong[] t6 = _Tables[6];
            ulong[] t7 = _Tables[7];

            while (source.Length >= 8)
            {
                ulong x = crc ^ BinaryPrimitives.ReadUInt64LittleEndian(source);
                crc = t7[x & 0xFF]
                    ^ t6[(x >> 8) & 0xFF]
                    ^ t5[(x >> 16) & 0xFF]
                    ^ t4[(x >> 24) & 0xFF]
                    ^ t3[(x >> 32) & 0xFF]
                    ^ t2[(x >> 40) & 0xFF]
                    ^ t1[(x >> 48) & 0xFF]
                    ^ t0[x >> 56];
                source = source.Slice(8);
            }

            for (int i = 0; i < source.Length; i++)
            {
                crc = t0[(crc ^ source[i]) & 0xFF] ^ (crc >> 8);
            }

            return crc;
        }

        private static ulong[][] BuildTables()
        {
            ulong[][] tables = new ulong[8][];
            for (int t = 0; t < 8; t++) tables[t] = new ulong[256];

            for (int n = 0; n < 256; n++)
            {
                ulong c = (ulong)n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1UL) != 0 ? (c >> 1) ^ _Polynomial : c >> 1;
                }

                tables[0][n] = c;
            }

            for (int n = 0; n < 256; n++)
            {
                ulong c = tables[0][n];
                for (int t = 1; t < 8; t++)
                {
                    c = tables[0][c & 0xFF] ^ (c >> 8);
                    tables[t][n] = c;
                }
            }

            return tables;
        }

        #endregion
    }
}
