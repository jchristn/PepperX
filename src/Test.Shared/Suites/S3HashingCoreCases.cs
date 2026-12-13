namespace Test.Shared.Suites
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Util;
    using PepperX.Core.Helpers;
    using PepperX.Core.S3;
    using Test.Shared.Suites.Warden;
    using Touchstone.Core;

    /// <summary>
    /// S31.1 and S31.2: the carry-less multiplication CRC-64/NVME and CRC-32C (System.IO.Hashing 11) give exactly the values of the
    /// slicing-by-8 CRC-64/NVME PepperX used before, of a bit-at-a-time CRC-32C, and of the AWS SDK, over random lengths
    /// up to 1 MiB, at unaligned offsets, and in incremental appends split anywhere; and S11's CRC combine still yields the
    /// CRC of the joined bytes. <see cref="HashHelper.CopyAndHashAsync"/>, with MD5 on a pool thread, yields the
    /// one-pass digests, and the <c>aws-chunked</c> decoder parses headers from its read-ahead (S31.3). Part of <c>S3Core</c>.
    /// </summary>
    internal static class S3HashingCoreCases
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
                new TestCaseDescriptor(SuiteId, "CrcCombineEquivalence", "The S11 CRC combine of two pieces equals the CRC of the joined bytes for each CRC algorithm", _ => CrcCombineAsync()),
                new TestCaseDescriptor(SuiteId, "CopyAndHashEquivalence", "S31.2: HashHelper.CopyAndHashAsync with MD5 on a pool thread copies every byte and yields the one-pass SHA-256 and MD5 at any size and read split, and surfaces a failing read", ct => CopyAndHashAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChunkedSourceReads", "S31.3: AwsChunkedStream reads a chunk header and its CRLFs from its read-ahead (a few source reads per chunk, not one per header byte) and returns several small buffered chunks in one read", ct => ChunkedSourceReadsAsync(ct))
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

        private static async Task CopyAndHashAsync(CancellationToken token)
        {
            Random random = new Random(3104);
            int[] sizes = new int[] { 0, 1, 65535, 65536, 65537, 524287, 524288, 524289, 1048576, 3 * 1048576 + 5, random.Next(0, 4 * 1048576) };
            foreach (int size in sizes)
            {
                byte[] data = new byte[size];
                random.NextBytes(data);
                string sha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
                string md5 = Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();
                foreach (int chunk in new int[] { 1 << 20, 65536, 8191, 997 })
                {
                    if (chunk < 65536 && size > 1048576) continue;
                    using (TrickleStream source = new TrickleStream(data, chunk))
                    using (MemoryStream sink = new MemoryStream())
                    {
                        HashResult result = await HashHelper.CopyAndHashAsync(source, sink, token).ConfigureAwait(false);
                        string label = size + " bytes in reads of " + chunk;
                        Check.Equal(sha, result.Sha256, "SHA-256 of " + label);
                        Check.Equal(md5, result.Md5, "MD5 of " + label);
                        Check.Equal((long)size, result.SizeBytes, "size of " + label);
                        Check.True(sink.ToArray().AsSpan().SequenceEqual(data), "bytes copied, " + label);
                    }
                }
            }

            byte[] failing = new byte[2 * 1048576];
            random.NextBytes(failing);
            using (FailingStream source = new FailingStream(failing))
            using (MemoryStream sink = new MemoryStream())
            {
                bool threw = false;
                try
                {
                    await HashHelper.CopyAndHashAsync(source, sink, token).ConfigureAwait(false);
                }
                catch (InvalidDataException)
                {
                    threw = true;
                }

                Check.True(threw, "the read that reaches the end throws through CopyAndHashAsync");
            }
        }

        private static async Task ChunkedSourceReadsAsync(CancellationToken token)
        {
            byte[] payload = new byte[16 * 65536 + 123];
            new Random(3105).NextBytes(payload);
            string extension = ";chunk-signature=" + new string('a', 64);
            byte[] framed = S3UploadModeCases.Frame(payload, 65536, extension, null);
            using (CountingStream source = new CountingStream(framed))
            using (AwsChunkedStream decoder = new AwsChunkedStream(source, payload.Length))
            using (MemoryStream sink = new MemoryStream())
            {
                await decoder.CopyToAsync(sink, 1 << 20, token).ConfigureAwait(false);
                Check.True(sink.ToArray().AsSpan().SequenceEqual(payload), "decoded");
                Check.True(decoder.IsComplete, "complete");
                Check.True(source.Reads <= 3 * 18, "at most three source reads per chunk (two expected): " + source.Reads + " for 18 chunks");
            }

            byte[] small = new byte[300];
            new Random(3106).NextBytes(small);
            using (AwsChunkedStream decoder = new AwsChunkedStream(new MemoryStream(S3UploadModeCases.Frame(small, 3, null, null), false), small.Length))
            {
                byte[] buffer = new byte[4096];
                int first = await decoder.ReadAsync(buffer, token).ConfigureAwait(false);
                Check.True(first > 3, "one read returns several buffered 3-byte chunks: " + first);
                Check.True(buffer.AsSpan(0, first).SequenceEqual(small.AsSpan(0, first)), "in order");
            }
        }

        /// <summary>
        /// A memory stream that counts reads.
        /// </summary>
        private sealed class CountingStream : MemoryStream
        {
            public CountingStream(byte[] data)
                : base(data, false)
            {
            }

            public int Reads { get; private set; }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                Reads++;
                return base.ReadAsync(buffer, cancellationToken);
            }
        }

        /// <summary>
        /// A stream whose read at the end throws, as a checksum stream does on a mismatch.
        /// </summary>
        private sealed class FailingStream : MemoryStream
        {
            public FailingStream(byte[] data)
                : base(data, false)
            {
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (Position >= Length) throw new InvalidDataException("checksum mismatch");
                return base.ReadAsync(buffer, cancellationToken);
            }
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
