namespace PepperX.Core.DataTypes
{
    using System;
    using System.Buffers.Binary;

    /// <summary>
    /// MurmurHash64A as Redis implements it for HyperLogLog (little-endian block reads, Redis's seed), so
    /// register indexes and run lengths match Redis for the same input bytes.
    /// </summary>
    public static class MurmurHash64A
    {
        #region Public-Members

        /// <summary>
        /// The seed Redis uses for HyperLogLog hashing.
        /// </summary>
        public static ulong HyperLogLogSeed
        {
            get
            {
                return 0xadc83b19UL;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Hash bytes.
        /// </summary>
        /// <param name="data">Input.</param>
        /// <param name="seed">Seed.</param>
        /// <returns>64-bit hash.</returns>
        public static ulong Hash(ReadOnlySpan<byte> data, ulong seed)
        {
            const ulong m = 0xc6a4a7935bd1e995UL;
            const int r = 47;
            int len = data.Length;
            ulong h = seed ^ ((ulong)len * m);

            int blocks = len / 8;
            for (int i = 0; i < blocks; i++)
            {
                ulong k = BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(i * 8, 8));
                k *= m;
                k ^= k >> r;
                k *= m;
                h ^= k;
                h *= m;
            }

            ReadOnlySpan<byte> tail = data.Slice(blocks * 8);
            switch (len & 7)
            {
                case 7: h ^= (ulong)tail[6] << 48; goto case 6;
                case 6: h ^= (ulong)tail[5] << 40; goto case 5;
                case 5: h ^= (ulong)tail[4] << 32; goto case 4;
                case 4: h ^= (ulong)tail[3] << 24; goto case 3;
                case 3: h ^= (ulong)tail[2] << 16; goto case 2;
                case 2: h ^= (ulong)tail[1] << 8; goto case 1;
                case 1:
                    h ^= tail[0];
                    h *= m;
                    break;
            }

            h ^= h >> r;
            h *= m;
            h ^= h >> r;
            return h;
        }

        #endregion
    }
}
