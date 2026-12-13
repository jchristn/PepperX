namespace Test.Shared.Suites
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using Amazon.Util;
    using PepperX.Core.S3;
    using Touchstone.Core;

    /// <summary>
    /// S31.1: the carry-less multiplication CRC-64/NVME and CRC-32C (System.IO.Hashing 11) give exactly the values of the
    /// slicing-by-8 CRC-64/NVME PepperX used before, of a bit-at-a-time CRC-32C, and of the AWS SDK, over random lengths
    /// up to 1 MiB, at unaligned offsets, and in incremental appends split anywhere; and S11's CRC combine still yields the
    /// CRC of the joined bytes. Part of <c>S3Core</c>.
    /// </summary>
    internal static class S3CrcEquivalenceCases
    {
        private const string SuiteId = "S3Core";
        private const ulong NvmePolynomial = 0x9A6C9329AC4BC9B5UL;
        private const uint Crc32cPolynomial = 0x82F63B78u;
        private const int MaxLength = 1024 * 1024;

        private static readonly ulong[][] _NvmeTables = BuildNvmeTables();
        private static readonly uint[] _Crc32cTable = BuildCrc32cTable();

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>The cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "Crc64NvmeEquivalence", "CRC-64/NVME equals the former slicing-by-8 tables and the AWS SDK at random lengths to 1 MiB, unaligned offsets, and incremental splits", _ => Crc64NvmeEquivalenceAsync()),
                new TestCaseDescriptor(SuiteId, "Crc32cEquivalence", "CRC-32C equals a table reference and the AWS SDK at random lengths to 1 MiB, unaligned offsets, and incremental splits", _ => Crc32cEquivalenceAsync()),
                new TestCaseDescriptor(SuiteId, "CrcCombineEquivalence", "The S11 CRC combine of two pieces equals the CRC of the joined bytes for each CRC algorithm", _ => CrcCombineAsync())
            };
        }

        private static Task Crc64NvmeEquivalenceAsync()
        {
            Random random = new Random(3101);
            byte[] pool = new byte[MaxLength + 64];
            random.NextBytes(pool);
            foreach (int length in Lengths(random))
            {
                int offset = random.Next(0, 64);
                ReadOnlySpan<byte> data = new ReadOnlySpan<byte>(pool, offset, length);
                ulong expected = ReferenceNvme(data);
                string label = "length " + length + " offset " + offset;
                Check.Equal(expected, Crc64Nvme.HashToUInt64(data), "CRC-64/NVME one-shot, " + label);

                byte[] copy = data.ToArray();
                string aws = CryptoUtilFactory.CryptoInstance.ComputeCRC64NVMEHash(copy);
                Check.Equal(expected, BinaryPrimitives.ReadUInt64BigEndian(Convert.FromBase64String(aws)), "CRC-64/NVME against the AWS SDK, " + label);

                Crc64Nvme incremental = new Crc64Nvme();
                foreach ((int start, int count) in Splits(random, length)) incremental.Append(data.Slice(start, count));
                Check.Equal(expected, incremental.GetCurrentHashAsUInt64(), "CRC-64/NVME incremental, " + label);

                using (S3ChecksumHasher hasher = S3ChecksumAlgorithm.CreateHasher(S3ChecksumAlgorithmEnum.Crc64Nvme))
                {
                    foreach ((int start, int count) in Splits(random, length)) hasher.Append(data.Slice(start, count));
                    Check.Equal(aws, hasher.GetBase64AndReset(), "CRC64NVME base64 against the AWS SDK, " + label);
                }
            }

            return Task.CompletedTask;
        }

        private static Task Crc32cEquivalenceAsync()
        {
            Random random = new Random(3102);
            byte[] pool = new byte[MaxLength + 64];
            random.NextBytes(pool);
            foreach (int length in Lengths(random))
            {
                int offset = random.Next(0, 64);
                ReadOnlySpan<byte> data = new ReadOnlySpan<byte>(pool, offset, length);
                uint expected = ReferenceCrc32c(data);
                string label = "length " + length + " offset " + offset;
                Check.Equal(expected, Crc32c.HashToUInt32(data), "CRC-32C one-shot, " + label);

                string aws = CryptoUtilFactory.CryptoInstance.ComputeCRC32CHash(data.ToArray());
                Check.Equal(expected, BinaryPrimitives.ReadUInt32BigEndian(Convert.FromBase64String(aws)), "CRC-32C against the AWS SDK, " + label);

                Crc32c incremental = new Crc32c();
                foreach ((int start, int count) in Splits(random, length)) incremental.Append(data.Slice(start, count));
                Check.Equal(expected, incremental.GetCurrentHashAsUInt32(), "CRC-32C incremental, " + label);
            }

            return Task.CompletedTask;
        }

        private static Task CrcCombineAsync()
        {
            Random random = new Random(3103);
            S3ChecksumAlgorithmEnum[] crcs = new S3ChecksumAlgorithmEnum[] { S3ChecksumAlgorithmEnum.Crc32, S3ChecksumAlgorithmEnum.Crc32c, S3ChecksumAlgorithmEnum.Crc64Nvme };
            for (int i = 0; i < 40; i++)
            {
                byte[] data = new byte[random.Next(0, 300000)];
                random.NextBytes(data);
                int cut = random.Next(0, data.Length + 1);
                foreach (S3ChecksumAlgorithmEnum algorithm in crcs)
                {
                    ulong whole = Number(S3ChecksumAlgorithm.ComputeBase64(algorithm, data));
                    ulong first = Number(S3ChecksumAlgorithm.ComputeBase64(algorithm, new ReadOnlySpan<byte>(data, 0, cut)));
                    ulong second = Number(S3ChecksumAlgorithm.ComputeBase64(algorithm, new ReadOnlySpan<byte>(data, cut, data.Length - cut)));
                    Check.Equal(whole, S3MultipartChecksum.Combine(algorithm, first, second, data.Length - cut), algorithm + " combine of " + data.Length + " bytes cut at " + cut);
                }
            }

            return Task.CompletedTask;
        }

        private static IEnumerable<int> Lengths(Random random)
        {
            // Every length around the folding strides (16, 64, 128 bytes) and the 8-byte table stride, the extremes, and
            // random lengths up to 1 MiB.
            for (int length = 0; length <= 300; length++) yield return length;
            yield return MaxLength;
            yield return MaxLength - 1;
            for (int i = 0; i < 60; i++) yield return random.Next(0, MaxLength + 1);
        }

        private static List<(int, int)> Splits(Random random, int length)
        {
            List<(int, int)> splits = new List<(int, int)>();
            int position = 0;
            while (position < length)
            {
                int remaining = length - position;
                int count = random.Next(4) switch
                {
                    0 => Math.Min(remaining, random.Next(0, 17)),
                    1 => Math.Min(remaining, random.Next(0, 200)),
                    2 => Math.Min(remaining, random.Next(0, 70000)),
                    _ => remaining
                };
                splits.Add((position, count));
                position += count;
            }

            splits.Add((length, 0));
            return splits;
        }

        private static ulong Number(string base64)
        {
            byte[] digest = Convert.FromBase64String(base64);
            return digest.Length == 4 ? BinaryPrimitives.ReadUInt32BigEndian(digest) : BinaryPrimitives.ReadUInt64BigEndian(digest);
        }

        /// <summary>
        /// The slicing-by-8 CRC-64/NVME PepperX.Core used before S31.1, kept here as the reference.
        /// </summary>
        private static ulong ReferenceNvme(ReadOnlySpan<byte> source)
        {
            ulong crc = 0xFFFFFFFFFFFFFFFFUL;
            ulong[] t0 = _NvmeTables[0], t1 = _NvmeTables[1], t2 = _NvmeTables[2], t3 = _NvmeTables[3];
            ulong[] t4 = _NvmeTables[4], t5 = _NvmeTables[5], t6 = _NvmeTables[6], t7 = _NvmeTables[7];
            while (source.Length >= 8)
            {
                ulong x = crc ^ BinaryPrimitives.ReadUInt64LittleEndian(source);
                crc = t7[x & 0xFF] ^ t6[(x >> 8) & 0xFF] ^ t5[(x >> 16) & 0xFF] ^ t4[(x >> 24) & 0xFF]
                    ^ t3[(x >> 32) & 0xFF] ^ t2[(x >> 40) & 0xFF] ^ t1[(x >> 48) & 0xFF] ^ t0[x >> 56];
                source = source.Slice(8);
            }

            for (int i = 0; i < source.Length; i++) crc = t0[(crc ^ source[i]) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFFFFFFFFFUL;
        }

        private static uint ReferenceCrc32c(ReadOnlySpan<byte> source)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < source.Length; i++) crc = _Crc32cTable[(crc ^ source[i]) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        private static ulong[][] BuildNvmeTables()
        {
            ulong[][] tables = new ulong[8][];
            for (int t = 0; t < 8; t++) tables[t] = new ulong[256];
            for (int n = 0; n < 256; n++)
            {
                ulong c = (ulong)n;
                for (int k = 0; k < 8; k++) c = (c & 1UL) != 0 ? (c >> 1) ^ NvmePolynomial : c >> 1;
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

        private static uint[] BuildCrc32cTable()
        {
            uint[] table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1u) != 0 ? (c >> 1) ^ Crc32cPolynomial : c >> 1;
                table[n] = c;
            }

            return table;
        }
    }
}
