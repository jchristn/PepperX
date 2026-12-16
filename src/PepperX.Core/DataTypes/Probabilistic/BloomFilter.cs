namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One Bloom filter (a link of a <see cref="ScalingBloomFilter"/>), a port of RedisBloom's <c>struct bloom</c>:
    /// its sizing (<c>bloom_init</c>, bits per element from the error rate, power-of-two or exact bit counts), the
    /// MurmurHash double-hashing scheme (<c>(a + i * b) mod bits</c> for <c>i</c> below the hash count), and the bit
    /// order of its byte array, so its bits match Redis for the same items and a <c>BF.SCANDUMP</c> chunk is the
    /// same bytes.
    /// </summary>
    public sealed class BloomFilter
    {
        #region Public-Members

        /// <summary>Number of hash functions (<c>hashes</c>).</summary>
        public uint Hashes { get; private set; }

        /// <summary>Whether 64-bit hashing is used (set from the chain's options).</summary>
        public bool Force64 { get; internal set; }

        /// <summary>Bit count exponent for power-of-two filters, or 0 for exactly sized ones (<c>n2</c>).</summary>
        public byte N2 { get; private set; }

        /// <summary>Capacity in items (<c>entries</c>).</summary>
        public ulong Entries { get; private set; }

        /// <summary>Error rate of this link (<c>error</c>).</summary>
        public double Error { get; private set; }

        /// <summary>Bits per element (<c>bpe</c>).</summary>
        public double BitsPerEntry { get; private set; }

        /// <summary>Size of the bit array in bytes (<c>bytes</c>).</summary>
        public ulong Bytes { get; private set; }

        /// <summary>Size of the bit array in bits (<c>bits</c>, always <c>bytes * 8</c>).</summary>
        public ulong Bits { get; private set; }

        /// <summary>Items added to this link (<c>SBLink.size</c>).</summary>
        public ulong Size { get; internal set; }

        /// <summary>The bit array.</summary>
        public SketchBytes Data { get; private set; }

        /// <summary>RedisBloom's ln(2) constant as written in <c>bloom.c</c>.</summary>
        public static double Ln2 => 0.693147180559945;

        /// <summary>RedisBloom's ln(2)^2 constant as written in <c>bloom.c</c>.</summary>
        public static double Ln2Squared => 0.480453013918201;

        /// <summary>Seed of the first 32-bit hash.</summary>
        public static uint Seed32 => 0x9747b28c;

        /// <summary>Seed of the first 64-bit hash.</summary>
        public static ulong Seed64 => 0xc6a4a7935bd1e995UL;

        /// <summary>Largest valid hash count (<c>BLOOM_MAX_HASHES</c>, 1075).</summary>
        public static uint MaxHashes => 1075;

        #endregion

        #region Constructors-and-Factories

        private BloomFilter(SketchBytes data)
        {
            Data = data;
        }

        /// <summary>
        /// Size and allocate a filter as <c>bloom_init</c> does.
        /// </summary>
        /// <param name="entries">Capacity (or, with <see cref="BloomOptionsEnum.EntriesIsBits"/>, the bit exponent).</param>
        /// <param name="error">Error rate.</param>
        /// <param name="options">Options.</param>
        /// <param name="tracker">The chain's page tracker.</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <param name="filter">The filter.</param>
        /// <returns>0 on success, 1 for invalid arguments, -1 when the allocation is refused.</returns>
        public static int TryCreate(ulong entries, double error, BloomOptionsEnum options, SketchPageTracker tracker, long maxBytes, out BloomFilter? filter)
        {
            filter = null;
            if (entries < 1 || !(error > 0) || error >= 1.0) return 1;

            double bpe = BitsPerEntryFor(error);
            ulong bits;
            byte n2;
            ulong capacity = entries;
            if ((options & BloomOptionsEnum.EntriesIsBits) != 0)
            {
                if (entries > 64) return 1;
                n2 = (byte)entries;
                bits = n2 >= 64 ? 0 : 1UL << n2;
                capacity = DoubleToUInt64(bits / bpe);
            }
            else if ((options & BloomOptionsEnum.NoRound) != 0)
            {
                bits = DoubleToUInt64(entries * bpe);
                if (bits == 0) bits = 1;
                n2 = 0;
            }
            else
            {
                double product = entries * bpe;
                if (Double.IsInfinity(product)) return 1;
                int bn2 = Math.ILogB(product);
                if (bn2 > 63) return 1;
                n2 = (byte)(bn2 + 1);
                bits = n2 >= 64 ? 0 : 1UL << n2;
                ulong bitDiff = DoubleToUInt64(bits - product);
                ulong itemDiff = DoubleToUInt64(bitDiff / bpe);
                capacity += itemDiff;
            }

            ulong bytes = (bits % 64) != 0 ? ((bits / 64) + 1) * 8 : bits / 8;
            if (bytes > (ulong)maxBytes) return -1;

            SketchBytes data = new SketchBytes((long)bytes, tracker);
            filter = new BloomFilter(data)
            {
                Error = error,
                BitsPerEntry = bpe,
                Entries = capacity,
                N2 = n2,
                Bytes = bytes,
                Bits = bytes * 8,
                Force64 = (options & BloomOptionsEnum.Force64) != 0,
                Hashes = (uint)(int)Math.Ceiling(Ln2 * bpe),
                Size = 0
            };
            return 0;
        }

        /// <summary>
        /// A link from a dump header (<c>BF.LOADCHUNK</c> iterator 1, a snapshot, or Durable storage), with a zeroed
        /// bit array; null when the header fails RedisBloom's integrity checks or the allocation is refused.
        /// </summary>
        /// <param name="bytes">Byte count.</param>
        /// <param name="bits">Bit count.</param>
        /// <param name="size">Items in the link.</param>
        /// <param name="error">Error rate.</param>
        /// <param name="hashes">Hash count.</param>
        /// <param name="bitsPerEntry">Bits per element.</param>
        /// <param name="entries">Capacity.</param>
        /// <param name="n2">Bit exponent.</param>
        /// <param name="force64">64-bit hashing.</param>
        /// <param name="tracker">The chain's page tracker.</param>
        /// <param name="maxBytes">Allocation ceiling.</param>
        /// <returns>The link, or null.</returns>
        public static BloomFilter? FromHeader(ulong bytes, ulong bits, ulong size, double error, uint hashes, double bitsPerEntry, ulong entries, byte n2, bool force64, SketchPageTracker tracker, long maxBytes)
        {
            if (!IsValidHeader(bytes, bits, error, hashes, bitsPerEntry, n2)) return null;
            if (bytes > (ulong)maxBytes) return null;
            return new BloomFilter(new SketchBytes((long)bytes, tracker))
            {
                Bytes = bytes,
                Bits = bits,
                Size = size,
                Error = error,
                Hashes = hashes,
                BitsPerEntry = bitsPerEntry,
                Entries = entries,
                N2 = n2,
                Force64 = force64
            };
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Bits per element for an error rate (<c>calc_bpe</c>).
        /// </summary>
        /// <param name="error">Error rate.</param>
        /// <returns>Bits per element.</returns>
        public static double BitsPerEntryFor(double error)
        {
            double num = Math.Log(error);
            double bpe = -(num / Ln2Squared);
            if (bpe < 0) bpe = -bpe;
            return bpe;
        }

        /// <summary>
        /// The two hash values of an item (<c>bloom_calc_hash64</c> or <c>bloom_calc_hash</c>).
        /// </summary>
        /// <param name="item">Item bytes.</param>
        /// <param name="force64">64-bit hashing.</param>
        /// <param name="a">First hash.</param>
        /// <param name="b">Second hash.</param>
        public static void Hash(ReadOnlySpan<byte> item, bool force64, out ulong a, out ulong b)
        {
            if (force64)
            {
                a = MurmurHash64A.Hash(item, Seed64);
                b = MurmurHash64A.Hash(item, a);
            }
            else
            {
                uint a32 = MurmurHash2.Hash(item, Seed32);
                a = a32;
                b = MurmurHash2.Hash(item, a32);
            }
        }

        /// <summary>
        /// Whether every bit of the item is set (<c>bloom_check_h</c>).
        /// </summary>
        /// <param name="a">First hash.</param>
        /// <param name="b">Second hash.</param>
        /// <returns>True when possibly present.</returns>
        public bool Check(ulong a, ulong b)
        {
            ulong mod = Modulus();
            for (uint i = 0; i < Hashes; i++)
            {
                ulong x = (a + i * b) % mod;
                if ((Data.GetByte((long)(x >> 3)) & (1 << (int)(x % 8))) == 0) return false;
            }
            return true;
        }

        /// <summary>
        /// Set the item's bits (<c>bloom_add_h</c>).
        /// </summary>
        /// <param name="a">First hash.</param>
        /// <param name="b">Second hash.</param>
        /// <returns>True when at least one bit was unset (the item was new to this link).</returns>
        public bool Add(ulong a, ulong b)
        {
            ulong mod = Modulus();
            bool foundUnset = false;
            for (uint i = 0; i < Hashes; i++)
            {
                ulong x = (a + i * b) % mod;
                long index = (long)(x >> 3);
                int mask = 1 << (int)(x % 8);
                byte c = Data.GetByte(index);
                if ((c & mask) == 0)
                {
                    Data.SetByte(index, (byte)(c | mask));
                    foundUnset = true;
                }
            }
            return foundUnset;
        }

        /// <summary>
        /// Add the numbers of the image pages that <see cref="Check"/> and <see cref="Add"/> touch for an item.
        /// </summary>
        /// <param name="a">First hash.</param>
        /// <param name="b">Second hash.</param>
        /// <param name="pageSizeBytes">Page size.</param>
        /// <param name="pages">Page numbers, added to.</param>
        internal void AddPages(ulong a, ulong b, int pageSizeBytes, HashSet<long> pages)
        {
            ulong mod = Modulus();
            for (uint i = 0; i < Hashes; i++) pages.Add((Data.BaseOffset + (long)(((a + i * b) % mod) >> 3)) / pageSizeBytes);
        }

        #endregion

        #region Private-Methods

        private ulong Modulus()
        {
            return N2 > 0 ? 1UL << N2 : Bits;
        }

        private static bool IsValidHeader(ulong bytes, ulong bits, double error, uint hashes, double bpe, byte n2)
        {
            if (!Double.IsFinite(error) || error <= 0 || error >= 1.0) return false;
            if (!Double.IsFinite(bpe) || bpe <= 0) return false;
            if (bytes > UInt64.MaxValue / 8) return false;
            if (n2 > 63) return false;
            if (n2 != 0 && bits < (1UL << n2)) return false;
            if (bits == 0 || bits != bytes * 8) return false;
            double expected = Math.Ceiling(Ln2 * bpe);
            if (!Double.IsFinite(expected) || expected < 1 || expected > MaxHashes || hashes != (uint)expected) return false;
            return true;
        }

        private static ulong DoubleToUInt64(double value)
        {
            if (!(value > 0)) return 0;
            if (value >= 18446744073709551615.0) return UInt64.MaxValue;
            return (ulong)value;
        }

        #endregion
    }
}
