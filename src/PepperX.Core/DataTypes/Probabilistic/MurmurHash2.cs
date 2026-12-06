namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Buffers.Binary;

    /// <summary>
    /// Austin Appleby's 32-bit MurmurHash2 exactly as RedisBloom compiles it on little-endian x86-64 (four-byte
    /// little-endian block reads, the length mixed into the seed). Count-min sketch rows, Top-K buckets and
    /// fingerprints, and 32-bit Bloom filters use it, so the same item lands in the same cells as in Redis.
    /// </summary>
    public static class MurmurHash2
    {
        #region Public-Methods

        /// <summary>
        /// Hash bytes.
        /// </summary>
        /// <param name="data">Input.</param>
        /// <param name="seed">Seed.</param>
        /// <returns>32-bit hash.</returns>
        public static uint Hash(ReadOnlySpan<byte> data, uint seed)
        {
            const uint m = 0x5bd1e995;
            const int r = 24;
            int len = data.Length;
            uint h = seed ^ (uint)len;

            int offset = 0;
            while (len >= 4)
            {
                uint k = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
                k *= m;
                k ^= k >> r;
                k *= m;
                h *= m;
                h ^= k;
                offset += 4;
                len -= 4;
            }

            switch (len)
            {
                case 3:
                    h ^= (uint)data[offset + 2] << 16;
                    goto case 2;
                case 2:
                    h ^= (uint)data[offset + 1] << 8;
                    goto case 1;
                case 1:
                    h ^= data[offset];
                    h *= m;
                    break;
            }

            h ^= h >> 13;
            h *= m;
            h ^= h >> 15;
            return h;
        }

        #endregion
    }
}
