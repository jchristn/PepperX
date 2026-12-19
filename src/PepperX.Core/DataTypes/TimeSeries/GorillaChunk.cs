namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;

    /// <summary>
    /// A RedisTimeSeries compressed chunk with its exact bytes and header state (a port of <c>gorilla.c</c> and the
    /// chunk fields <c>Compressed_SaveToRDB</c> writes): delta-of-delta timestamps in 1, 7, 11, 15, 20, or 38 bits
    /// (70 for anything wider), XOR-compressed values with Redis's leading and trailing zero rules, NaN canonicalized,
    /// and the rollback that zeroes a sample which did not fit. Used to write and read time series <c>DUMP</c>
    /// payloads byte for byte. Not thread safe.
    /// </summary>
    public sealed class GorillaChunk
    {
        #region Public-Members

        /// <summary>
        /// Data size in bytes (a multiple of 8).
        /// </summary>
        public long Size { get; private set; }

        /// <summary>
        /// Number of samples.
        /// </summary>
        public long Count { get; private set; }

        /// <summary>
        /// Most samples that the data can hold: each takes two bits at least, and the first none.
        /// </summary>
        public long MostSamples => Math.Min(Count, (Size * 4) + 1);

        /// <summary>
        /// Bits used.
        /// </summary>
        public ulong Index { get; private set; }

        /// <summary>
        /// Bits of the first sample's value.
        /// </summary>
        public ulong BaseValueBits { get; private set; }

        /// <summary>
        /// First sample's timestamp.
        /// </summary>
        public ulong BaseTimestamp { get; private set; }

        /// <summary>
        /// Last appended timestamp.
        /// </summary>
        public ulong PrevTimestamp { get; private set; }

        /// <summary>
        /// Last timestamp delta.
        /// </summary>
        public long PrevTimestampDelta { get; private set; }

        /// <summary>
        /// Bits of the last appended value.
        /// </summary>
        public ulong PrevValueBits { get; private set; }

        /// <summary>
        /// Leading zeros of the last written XOR block (32 in a new chunk).
        /// </summary>
        public byte PrevLeading { get; private set; } = 32;

        /// <summary>
        /// Trailing zeros of the last written XOR block (32 in a new chunk).
        /// </summary>
        public byte PrevTrailing { get; private set; } = 32;

        #endregion

        #region Private-Members

        private const ulong _CanonicalNaN = 0x7ff8000000000000UL;
        private const int _ReadAheadWords = 8;

        private ulong[] _Words;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// A new empty chunk (<c>Compressed_NewChunk</c>).
        /// </summary>
        /// <param name="sizeBytes">Size in bytes, a positive multiple of 8.</param>
        public GorillaChunk(long sizeBytes)
        {
            if (sizeBytes <= 0 || sizeBytes % 8 != 0) throw new ArgumentOutOfRangeException(nameof(sizeBytes));
            Size = sizeBytes;
            _Words = new ulong[sizeBytes / 8 + _ReadAheadWords];
        }

        private GorillaChunk()
        {
            _Words = Array.Empty<ulong>();
        }

        /// <summary>
        /// A chunk from its saved fields, validated as <c>Compressed_LoadFromRDB</c> validates them.
        /// </summary>
        /// <param name="size">Size field.</param>
        /// <param name="count">Sample count.</param>
        /// <param name="index">Bit index.</param>
        /// <param name="baseValueBits">Base value bits.</param>
        /// <param name="baseTimestamp">Base timestamp.</param>
        /// <param name="prevTimestamp">Previous timestamp.</param>
        /// <param name="prevTimestampDelta">Previous delta.</param>
        /// <param name="prevValueBits">Previous value bits.</param>
        /// <param name="prevLeading">Previous leading zeros.</param>
        /// <param name="prevTrailing">Previous trailing zeros.</param>
        /// <param name="data">Data bytes.</param>
        /// <param name="chunk">The chunk, or null when invalid.</param>
        /// <returns>True when the fields are consistent.</returns>
        public static bool TryLoad(ulong size, ulong count, ulong index, ulong baseValueBits, ulong baseTimestamp, ulong prevTimestamp,
            long prevTimestampDelta, ulong prevValueBits, ulong prevLeading, ulong prevTrailing, byte[] data, out GorillaChunk? chunk)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            chunk = null;
            ulong len = (ulong)data.LongLength;
            if (len == 0) return false;
            if (index > len * 8) return false;
            if (size != len) return false;
            if (size % 8 != 0) return false;
            if (count > 0 && index / 2 < count - 1) return false;
            GorillaChunk c = new GorillaChunk
            {
                Size = (long)size,
                Count = (long)count,
                Index = index,
                BaseValueBits = baseValueBits,
                BaseTimestamp = baseTimestamp,
                PrevTimestamp = prevTimestamp,
                PrevTimestampDelta = prevTimestampDelta,
                PrevValueBits = prevValueBits,
                PrevLeading = unchecked((byte)prevLeading),
                PrevTrailing = unchecked((byte)prevTrailing)
            };
            c._Words = new ulong[data.Length / 8 + _ReadAheadWords];
            for (int i = 0; i < data.Length / 8; i++) c._Words[i] = BitConverter.ToUInt64(data, i * 8);
            chunk = c;
            return true;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Append a sample (<c>Compressed_Append</c>).
        /// </summary>
        /// <param name="timestamp">Timestamp (not older than the last).</param>
        /// <param name="value">Value.</param>
        /// <returns>False when the chunk is full; nothing changes then.</returns>
        public bool TryAppend(long timestamp, double value)
        {
            ulong valueBits = Double.IsNaN(value) ? _CanonicalNaN : (ulong)BitConverter.DoubleToInt64Bits(value);
            ulong ts = unchecked((ulong)timestamp);
            if (Count == 0)
            {
                BaseValueBits = valueBits;
                PrevValueBits = valueBits;
                BaseTimestamp = ts;
                PrevTimestamp = ts;
                PrevTimestampDelta = 0;
            }
            else
            {
                ulong idx = Index;
                ulong prevTimestamp = PrevTimestamp;
                long prevDelta = PrevTimestampDelta;
                if (!AppendInteger(ts) || !AppendFloat(valueBits))
                {
                    ZeroBits(idx, Index);
                    Index = idx;
                    PrevTimestamp = prevTimestamp;
                    PrevTimestampDelta = prevDelta;
                    return false;
                }
            }
            Count++;
            return true;
        }

        /// <summary>
        /// The data bytes (<see cref="Size"/> bytes, little-endian words).
        /// </summary>
        /// <returns>Bytes.</returns>
        public byte[] ToBytes()
        {
            byte[] bytes = new byte[Size];
            for (long i = 0; i < Size / 8; i++) BitConverter.TryWriteBytes(bytes.AsSpan((int)(i * 8), 8), _Words[i]);
            return bytes;
        }

        /// <summary>
        /// Decode the samples (<c>Compressed_ChunkIteratorGetNext</c>), stopping where a corrupt chunk runs out of
        /// data as Redis does.
        /// </summary>
        /// <returns>Samples in order.</returns>
        public List<TimeSeriesSample> ReadSamples()
        {
            List<TimeSeriesSample> samples = new List<TimeSeriesSample>((int)MostSamples);
            if (Count == 0) return samples;
            samples.Add(new TimeSeriesSample(unchecked((long)BaseTimestamp), BitConverter.Int64BitsToDouble(unchecked((long)BaseValueBits))));
            ulong idx = 0;
            ulong prevTs = BaseTimestamp;
            long prevDelta = 0;
            ulong prevValue = BaseValueBits;
            int leading = 32;
            int trailing = 32;
            int blockSize = 0;
            ulong limit = (ulong)Size * 8;
            for (long n = 1; n < Count; n++)
            {
                if (idx >= limit) break;
                if (BitOff(idx++))
                {
                    prevTs = unchecked(prevTs + (ulong)prevDelta);
                }
                else
                {
                    prevDelta = unchecked(prevDelta + ReadInteger(ref idx));
                    prevTs = unchecked(prevTs + (ulong)prevDelta);
                }

                if (!BitOff(idx++))
                {
                    ulong xor;
                    if (BitOff(idx++))
                    {
                        xor = ReadBits(idx, blockSize);
                        idx += (ulong)blockSize;
                        xor = trailing >= 64 ? 0 : xor << trailing;
                    }
                    else
                    {
                        leading = (int)ReadBits(idx, 5);
                        idx += 5;
                        blockSize = (int)ReadBits(idx, 6) + 1;
                        idx += 6;
                        trailing = 64 - leading - blockSize;
                        if (trailing < 0) trailing = 0;
                        xor = ReadBits(idx, blockSize) << trailing;
                        idx += (ulong)blockSize;
                    }
                    prevValue ^= xor;
                }
                samples.Add(new TimeSeriesSample(unchecked((long)prevTs), BitConverter.Int64BitsToDouble(unchecked((long)prevValue))));
            }
            return samples;
        }

        #endregion

        #region Private-Methods

        private long ReadInteger(ref ulong idx)
        {
            if (BitOff(idx++)) return Read(ref idx, 5);
            if (BitOff(idx++)) return Read(ref idx, 8);
            if (BitOff(idx++)) return Read(ref idx, 11);
            if (BitOff(idx++)) return Read(ref idx, 15);
            if (BitOff(idx++)) return Read(ref idx, 32);
            ulong raw = ReadBits(idx, 64);
            idx += 64;
            return unchecked((long)raw);
        }

        private long Read(ref ulong idx, int bits)
        {
            ulong bin = ReadBits(idx, bits);
            idx += (ulong)bits;
            ulong sign = 1UL << (bits - 1);
            if ((bin & sign) == 0) return (long)bin;
            return unchecked((long)bin - (long)(1UL << bits));
        }

        private bool BitOff(ulong bit)
        {
            ulong word = bit >> 6;
            if (word >= (ulong)_Words.Length) return true;
            return (_Words[word] & (1UL << (int)(bit & 63))) == 0;
        }

        private ulong Word(ulong index)
        {
            return index < (ulong)_Words.Length ? _Words[index] : 0;
        }

        private ulong ReadBits(ulong start, int length)
        {
            if (length <= 0) return 0;
            int lbit = (int)(start & 63);
            int available = 64 - lbit;
            if (available >= length) return Lsb(Word(start >> 6) >> lbit, length);
            ulong bin = Lsb(Word(start >> 6) >> lbit, available);
            bin |= Lsb(Word((start >> 6) + 1), length - available) << available;
            return bin;
        }

        private static ulong Lsb(ulong x, int bits)
        {
            return bits >= 64 ? x : x & ((1UL << bits) - 1);
        }

        private void AppendBits(ulong data, int length)
        {
            ulong word = Index >> 6;
            int lbit = (int)(Index & 63);
            int available = 64 - lbit;
            if (available >= length)
            {
                _Words[word] |= Lsb(data, length) << lbit;
            }
            else
            {
                _Words[word] |= data << lbit;
                _Words[word + 1] |= Lsb(data >> available, lbit);
            }
            Index += (ulong)length;
        }

        private bool SpaceAvailable(int bits)
        {
            ulong capacity = (ulong)Size * 8;
            ulong available = unchecked(capacity - Index);
            return (ulong)bits <= available;
        }

        private static bool InRange(long x, int bits)
        {
            long max = (1L << (bits - 1)) - 1;
            long min = -(1L << (bits - 1));
            return x >= min && x <= max;
        }

        private bool AppendInteger(ulong timestamp)
        {
            long curDelta = unchecked((long)(timestamp - PrevTimestamp));
            long doubleDelta = unchecked(curDelta - PrevTimestampDelta);
            if (doubleDelta == 0)
            {
                if (!SpaceAvailable(1 + 1)) return false;
                AppendBits(0, 1);
            }
            else if (InRange(doubleDelta, 5))
            {
                if (!AppendBucket(doubleDelta, 0x01, 2, 5)) return false;
            }
            else if (InRange(doubleDelta, 8))
            {
                if (!AppendBucket(doubleDelta, 0x03, 3, 8)) return false;
            }
            else if (InRange(doubleDelta, 11))
            {
                if (!AppendBucket(doubleDelta, 0x07, 4, 11)) return false;
            }
            else if (InRange(doubleDelta, 15))
            {
                if (!AppendBucket(doubleDelta, 0x0f, 5, 15)) return false;
            }
            else if (InRange(doubleDelta, 32))
            {
                if (!AppendBucket(doubleDelta, 0x1f, 6, 32)) return false;
            }
            else
            {
                if (!SpaceAvailable(6 + 64 + 1)) return false;
                AppendBits(0x3f, 6);
                AppendBits(unchecked((ulong)doubleDelta), 64);
            }
            PrevTimestampDelta = curDelta;
            PrevTimestamp = timestamp;
            return true;
        }

        private bool AppendBucket(long doubleDelta, ulong prefix, int prefixBits, int bits)
        {
            if (!SpaceAvailable(prefixBits + bits + 1)) return false;
            AppendBits(prefix, prefixBits);
            AppendBits(Lsb(unchecked((ulong)doubleDelta), bits), bits);
            return true;
        }

        private bool AppendFloat(ulong valueBits)
        {
            ulong xor = valueBits ^ PrevValueBits;
            if (xor == 0)
            {
                AppendBits(0, 1);
                return true;
            }
            AppendBits(1, 1);
            int leading = BitOperations.LeadingZeroCount(xor);
            int trailing = BitOperations.TrailingZeroCount(xor);
            if (leading > 31) leading = 31;
            int blockSize = 64 - leading - trailing;
            int expectedSize = 5 + 6 + blockSize;
            int prevBlockInfoSize = 64 - PrevLeading - PrevTrailing;
            if (leading >= PrevLeading && trailing >= PrevTrailing && expectedSize > prevBlockInfoSize)
            {
                if (!SpaceAvailable(prevBlockInfoSize + 1)) return false;
                AppendBits(0, 1);
                AppendBits(xor >> PrevTrailing, prevBlockInfoSize);
            }
            else
            {
                if (!SpaceAvailable(expectedSize + 1)) return false;
                AppendBits(1, 1);
                AppendBits((ulong)leading, 5);
                AppendBits((ulong)(blockSize - 1), 6);
                AppendBits(xor >> trailing, blockSize);
                PrevLeading = (byte)leading;
                PrevTrailing = (byte)trailing;
            }
            PrevValueBits = valueBits;
            return true;
        }

        private void ZeroBits(ulong start, ulong end)
        {
            if (start == end) return;
            ulong first = start >> 6;
            ulong endByte = Math.Min(end >> 3, (ulong)Size - 1);
            ulong last = endByte >> 3;
            int firstBit = (int)(start & 63);
            _Words[first] &= firstBit == 0 ? 0UL : ((1UL << firstBit) - 1);
            for (ulong w = first + 1; w <= last; w++) _Words[w] = 0;
        }

        #endregion
    }
}
