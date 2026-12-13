namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;
    using PepperX.Core.S3;
    using Test.Shared.Suites.Warden;
    using Touchstone.Core;

    /// <summary>
    /// Verifies the S3 code shared by the node and Warden in <c>PepperX.Core.S3</c> (S00 in
    /// <c>S3_IMPROVEMENTS_PLAN.md</c>, D4): SigV4 from its Core home, the <c>aws-chunked</c> decoder including truncated
    /// and malformed bodies, and the flexible checksum algorithms against the AWS SDK test vectors. No server or
    /// database; the Warden suites cover SigV4 in depth (<c>WardenS3</c>, <c>WardenSigningVectors</c>).
    /// </summary>
    public static class S3CoreSuite
    {
        private const string SuiteId = "S3Core";
        private const string ExampleAccessKey = "AKIAIOSFODNN7EXAMPLE";
        private const string ExampleSecret = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";
        private const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

        /// <summary>
        /// Build the S3 core suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = Cases();
            cases.AddRange(S3UploadModeCoreCases.Build());
            cases.AddRange(S3PreconditionsCoreCases.Build());
            cases.AddRange(S3ChunkSignatureCases.BuildCore());
            cases.AddRange(S3PartNumberCoreCases.Build());
            cases.AddRange(S3PostCoreCases.Build());
            cases.AddRange(S3CorsCoreCases.Build());
            cases.AddRange(S3CrcEquivalenceCases.Build());
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "S3 core (shared by the node and Warden)",
                cases: cases);
        }

        private static List<TestCaseDescriptor> Cases()
        {
            return new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(SuiteId, "SigV4KnownAnswers", "SigV4 in PepperX.Core.S3 reproduces the Amazon S3 header and presigned examples", _ => SigV4KnownAnswersAsync()),
                    new TestCaseDescriptor(SuiteId, "SigV4ParseErrors", "SigV4 parse failures carry the S3ErrorCodes from Core", _ => SigV4ParseErrorsAsync()),
                    new TestCaseDescriptor(SuiteId, "ChunkedDecode", "AwsChunkedStream decodes signed, unsigned, trailer, and empty bodies, whole or trickled", ct => ChunkedDecodeAsync(ct)),
                    new TestCaseDescriptor(SuiteId, "ChunkedTruncated", "A body that ends before the terminal chunk throws AwsChunkedTruncatedException wherever it ends", ct => ChunkedTruncatedAsync(ct)),
                    new TestCaseDescriptor(SuiteId, "ChunkedMalformed", "Broken framing throws AwsChunkedFormatException", ct => ChunkedMalformedAsync(ct)),
                    new TestCaseDescriptor(SuiteId, "ChunkedHeaders", "IsAwsChunked reads Content-Encoding and the STREAMING payload hashes", _ => ChunkedHeadersAsync()),
                    new TestCaseDescriptor(SuiteId, "ChecksumVectors", "Each checksum algorithm matches the AWS SDK and catalog test vectors in base64", _ => ChecksumVectorsAsync()),
                    new TestCaseDescriptor(SuiteId, "ChecksumIncremental", "Incremental hashing equals one-shot hashing at any split, and the hasher resets", _ => ChecksumIncrementalAsync()),
                    new TestCaseDescriptor(SuiteId, "ChecksumNames", "Wire names, header names, digest lengths, parsing, and well-formedness", _ => ChecksumNamesAsync())
                };
        }

        private static Task SigV4KnownAnswersAsync()
        {
            // Amazon S3 API Reference, "Signature Calculations for the Authorization Header: Transferring Payload in a
            // Single Chunk" (GET Object) and "Authenticating Requests: Using Query Parameters".
            SigV4Request get = Request("GET", "/test.txt", "",
                "Host", "examplebucket.s3.amazonaws.com", "Range", "bytes=0-9", "x-amz-content-sha256", EmptySha256, "x-amz-date", "20130524T000000Z",
                "Authorization", SigV4.Algorithm + " Credential=" + ExampleAccessKey + "/20130524/us-east-1/s3/aws4_request,SignedHeaders=host;range;x-amz-content-sha256;x-amz-date,Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41");
            SigV4ParseResult parsed = SigV4.Parse(get);
            Check.True(parsed.IsValid, "GET Object parses: " + parsed.Message);
            Check.Equal("f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41", SigV4.Compute(get, parsed.Signature!, ExampleSecret), "GET Object signature");

            SigV4Request presigned = Request("GET", "/test.txt",
                "X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20130524%2Fus-east-1%2Fs3%2Faws4_request&X-Amz-Date=20130524T000000Z&X-Amz-Expires=86400&X-Amz-SignedHeaders=host&X-Amz-Signature=aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404",
                "Host", "examplebucket.s3.amazonaws.com");
            SigV4ParseResult presignedParsed = SigV4.Parse(presigned);
            Check.True(presignedParsed.IsValid, "presigned example parses: " + presignedParsed.Message);
            Check.True(presignedParsed.Signature!.IsPresigned, "presigned form");
            Check.Equal("aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404", SigV4.Compute(presigned, presignedParsed.Signature, ExampleSecret), "presigned signature");
            Check.True(SigV4.Matches("aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404", presignedParsed.Signature.Signature), "constant-time match");
            return Task.CompletedTask;
        }

        private static Task SigV4ParseErrorsAsync()
        {
            SigV4ParseResult none = SigV4.Parse(Request("GET", "/bucket/key", "", "Host", "127.0.0.1"));
            Check.False(none.Presented, "no authentication presented");

            SigV4ParseResult v2 = SigV4.Parse(Request("GET", "/", "", "Host", "127.0.0.1", "Authorization", "AWS AKID:c2lnbmF0dXJl"));
            Check.True(v2.Presented && !v2.IsValid, "Signature Version 2 is refused");
            Check.Equal(400, v2.StatusCode, "Signature Version 2 status");
            Check.Equal(S3ErrorCodes.InvalidRequest, v2.ErrorCode, "Signature Version 2 code");

            SigV4ParseResult bearer = SigV4.Parse(Request("GET", "/", "", "Host", "127.0.0.1", "Authorization", "Bearer abc"));
            Check.Equal(S3ErrorCodes.AuthorizationHeaderMalformed, bearer.ErrorCode, "a bearer token on the S3 port");
            return Task.CompletedTask;
        }

        private static async Task ChunkedDecodeAsync(CancellationToken ct)
        {
            byte[] payload = new byte[70000];
            new Random(70000).NextBytes(payload);
            string signature = ";chunk-signature=" + new string('a', 64);

            byte[] signed = Frame(payload, 65536, signature, null);
            Check.True(Same(payload, await DecodeAsync(signed, 0, ct).ConfigureAwait(false)), "signed chunks decode");
            Check.True(Same(payload, await DecodeAsync(signed, 7, ct).ConfigureAwait(false)), "signed chunks decode when trickled");
            Check.True(Same(payload, DecodeSync(signed)), "signed chunks decode synchronously");

            byte[] trailer = Frame(payload, 8192, null, "x-amz-checksum-crc64nvme:" + S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, payload) + "\r\n\r\n");
            Check.True(Same(payload, await DecodeAsync(trailer, 0, ct).ConfigureAwait(false)), "unsigned chunks with a trailer decode; the trailer is not payload");
            Check.True(Same(payload, await DecodeAsync(trailer, 3, ct).ConfigureAwait(false)), "unsigned chunks with a trailer decode when trickled");

            byte[] empty = Frame(Array.Empty<byte>(), 8192, signature, null);
            Check.Equal(0, (await DecodeAsync(empty, 0, ct).ConfigureAwait(false)).Length, "a zero-length object is just the terminal chunk");

            byte[] upper = Encoding.ASCII.GetBytes("A\r\n0123456789\r\n0\r\n\r\n");
            Check.Equal("0123456789", Encoding.ASCII.GetString(await DecodeAsync(upper, 0, ct).ConfigureAwait(false)), "uppercase hex size");

            using (MemoryStream source = new MemoryStream(Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\n\r\n")))
            using (AwsChunkedStream decoder = new AwsChunkedStream(source))
            {
                byte[] buffer = new byte[16];
                Check.Equal(3, await decoder.ReadAsync(buffer.AsMemory(0, 16), ct).ConfigureAwait(false), "first read");
                Check.Equal(0, await decoder.ReadAsync(buffer.AsMemory(0, 16), ct).ConfigureAwait(false), "end after the terminal chunk");
                Check.Equal(0, await decoder.ReadAsync(buffer.AsMemory(0, 16), ct).ConfigureAwait(false), "end stays end");
            }

            Check.Throws<ArgumentNullException>(() => new AwsChunkedStream(null!), "a null source");
        }

        private static async Task ChunkedTruncatedAsync(CancellationToken ct)
        {
            byte[] payload = Encoding.ASCII.GetBytes("hello, chunked world");
            byte[] full = Frame(payload, 8, ";chunk-signature=" + new string('b', 64), null);
            int terminal = IndexOf(full, Encoding.ASCII.GetBytes("0;chunk-signature="));
            Check.True(terminal > 0, "the terminal chunk is found");

            // Every cut before the terminal chunk's header is complete: nothing at all, mid size line, mid data, mid
            // CRLF, and a whole chunk with no terminal chunk after it.
            for (int cut = 0; cut < terminal + 5; cut++)
            {
                byte[] truncated = new byte[cut];
                Array.Copy(full, truncated, cut);
                await ExpectThrowsExactlyAsync<AwsChunkedTruncatedException>(truncated, "cut at " + cut, ct).ConfigureAwait(false);
            }

            byte[] whole = new byte[terminal];
            Array.Copy(full, whole, terminal);
            await ExpectThrowsExactlyAsync<AwsChunkedTruncatedException>(whole, "complete chunks without the terminal chunk", ct).ConfigureAwait(false);
            Check.Throws<AwsChunkedTruncatedException>(() => DecodeSync(whole), "synchronous read of a truncated body");

            AwsChunkedTruncatedException sample = new AwsChunkedTruncatedException("x");
            Check.Equal(400, sample.StatusCode, "maps to 400");
            Check.True(sample is AwsChunkedFormatException, "a truncated body is a framing error too");
        }

        private static async Task ChunkedMalformedAsync(CancellationToken ct)
        {
            string[] bodies = new string[]
            {
                "zz\r\nabc\r\n0\r\n\r\n",
                "\r\nabc\r\n0\r\n\r\n",
                "3\nabc\r\n0\r\n\r\n",
                "3\r\nabcXY0\r\n\r\n",
                "-3\r\nabc\r\n0\r\n\r\n",
                "FFFFFFFFFFFFFFFF\r\nabc\r\n0\r\n\r\n",
                "10000000000000000\r\nabc\r\n0\r\n\r\n",
                new string('1', 5000) + "\r\n"
            };

            foreach (string body in bodies)
            {
                string label = body.Length > 40 ? body.Substring(0, 20) + "..." : body.Replace("\r", "\\r").Replace("\n", "\\n");
                await ExpectThrowsExactlyAsync<AwsChunkedFormatException>(Encoding.ASCII.GetBytes(body), label, ct).ConfigureAwait(false);
            }

            Check.Equal(400, new AwsChunkedFormatException("x").StatusCode, "maps to 400");
        }

        private static Task ChunkedHeadersAsync()
        {
            Check.True(AwsChunkedStream.IsAwsChunked("aws-chunked", null), "Content-Encoding aws-chunked");
            Check.True(AwsChunkedStream.IsAwsChunked("gzip, AWS-CHUNKED", null), "aws-chunked in a list, any case");
            Check.True(AwsChunkedStream.IsAwsChunked(null, "STREAMING-UNSIGNED-PAYLOAD-TRAILER"), "unsigned streaming");
            Check.True(AwsChunkedStream.IsAwsChunked(null, SigV4.StreamingPayload), "signed streaming");
            Check.False(AwsChunkedStream.IsAwsChunked("gzip", "UNSIGNED-PAYLOAD"), "neither");
            Check.False(AwsChunkedStream.IsAwsChunked(null, null), "no headers");
            return Task.CompletedTask;
        }

        private static Task ChecksumVectorsAsync()
        {
            // AWS SDK flexible checksum test vectors ("Hello world" and the empty payload), and the CRC catalog check
            // values for "123456789".
            Vectors("Hello world", "i9aeUg==", "crUfeA==", "OOJZ0D8xKts=", "e1AsOh9IyGCa4hLN+2Od7jlnP14=", "ZOyIygCyaOW6GjVnihtTFtIS9PNmskdyMlNKiuyjfzw=");
            Vectors(String.Empty, "AAAAAA==", "AAAAAA==", "AAAAAAAAAAA=", "2jmj7l5rSw0yVb/vlWAYkK/YBwk=", "47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU=");

            byte[] check = Encoding.ASCII.GetBytes("123456789");
            Check.Equal(0xE3069283u, Crc32c.HashToUInt32(check), "CRC-32C check value");
            Check.Equal(0xAE8B14860A799888UL, Crc64Nvme.HashToUInt64(check), "CRC-64/NVME check value");
            Check.Equal(Convert.ToBase64String(new byte[] { 0xCB, 0xF4, 0x39, 0x26 }), S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, check), "CRC-32 check value, big-endian");
            Check.Equal(Convert.ToBase64String(new byte[] { 0xAE, 0x8B, 0x14, 0x86, 0x0A, 0x79, 0x98, 0x88 }), S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, check), "CRC-64/NVME rendered big-endian");

            // RFC 3720 (iSCSI) CRC-32C vectors.
            byte[] zeros = new byte[32];
            byte[] ones = new byte[32];
            byte[] ascending = new byte[32];
            for (int i = 0; i < 32; i++)
            {
                ones[i] = 0xFF;
                ascending[i] = (byte)i;
            }

            Check.Equal(0x8A9136AAu, Crc32c.HashToUInt32(zeros), "CRC-32C of 32 zero bytes");
            Check.Equal(0x62A8AB43u, Crc32c.HashToUInt32(ones), "CRC-32C of 32 0xFF bytes");
            Check.Equal(0x46DD794Eu, Crc32c.HashToUInt32(ascending), "CRC-32C of 0 to 31");

            // The table-driven CRC-64/NVME agrees with a bit-at-a-time reference on lengths around its 8-byte stride.
            Random random = new Random(64);
            for (int length = 0; length < 70; length++)
            {
                byte[] data = new byte[length];
                random.NextBytes(data);
                Check.Equal(ReferenceCrc64Nvme(data), Crc64Nvme.HashToUInt64(data), "CRC-64/NVME length " + length);
            }

            return Task.CompletedTask;
        }

        private static Task ChecksumIncrementalAsync()
        {
            byte[] data = new byte[100003];
            new Random(3).NextBytes(data);
            foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
            {
                string expected = S3ChecksumAlgorithm.ComputeBase64(algorithm, data);
                foreach (int split in new int[] { 0, 1, 7, 8, 9, 4096, 65537, data.Length })
                {
                    using (S3ChecksumHasher hasher = S3ChecksumAlgorithm.CreateHasher(algorithm))
                    {
                        hasher.Append(data, 0, split);
                        hasher.Append(new ReadOnlySpan<byte>(data, split, data.Length - split));
                        Check.Equal(expected, hasher.GetBase64AndReset(), algorithm + " split at " + split);
                        Check.Equal(S3ChecksumAlgorithm.ComputeBase64(algorithm, ReadOnlySpan<byte>.Empty), hasher.GetBase64AndReset(), algorithm + " resets after GetBase64AndReset");
                        hasher.Append(data);
                        byte[] digest = hasher.GetDigestAndReset();
                        Check.Equal(S3ChecksumAlgorithm.DigestLength(algorithm), digest.Length, algorithm + " digest length");
                        Check.Equal(expected, Convert.ToBase64String(digest), algorithm + " digest matches base64");
                    }
                }

                S3ChecksumHasher disposed = S3ChecksumAlgorithm.CreateHasher(algorithm);
                disposed.Dispose();
                disposed.Dispose();
                Check.Throws<ObjectDisposedException>(() => disposed.Append(data), algorithm + " refuses use after dispose");
            }

            Check.Throws<ArgumentException>(() => S3ChecksumAlgorithm.CreateHasher(S3ChecksumAlgorithmEnum.None), "no hasher for None");
            return Task.CompletedTask;
        }

        private static Task ChecksumNamesAsync()
        {
            Check.Equal(5, S3ChecksumAlgorithm.All.Count, "five algorithms");
            string[] names = new string[] { "CRC32", "CRC32C", "CRC64NVME", "SHA1", "SHA256" };
            int[] lengths = new int[] { 4, 4, 8, 20, 32 };
            for (int i = 0; i < names.Length; i++)
            {
                S3ChecksumAlgorithmEnum algorithm = S3ChecksumAlgorithm.All[i];
                Check.Equal(names[i], S3ChecksumAlgorithm.Name(algorithm), "name " + i);
                Check.Equal("x-amz-checksum-" + names[i].ToLowerInvariant(), S3ChecksumAlgorithm.HeaderName(algorithm), "header " + i);
                Check.Equal(lengths[i], S3ChecksumAlgorithm.DigestLength(algorithm), "length " + i);

                S3ChecksumAlgorithmEnum parsed;
                Check.True(S3ChecksumAlgorithm.TryParse(" " + names[i].ToLowerInvariant() + " ", out parsed) && parsed == algorithm, "parse " + names[i]);
                Check.True(S3ChecksumAlgorithm.TryParseHeaderName("X-Amz-Checksum-" + names[i], out parsed) && parsed == algorithm, "parse header " + names[i]);

                string value = S3ChecksumAlgorithm.ComputeBase64(algorithm, Encoding.ASCII.GetBytes("x"));
                Check.True(S3ChecksumAlgorithm.IsWellFormed(algorithm, value), names[i] + " value is well formed");
                Check.False(S3ChecksumAlgorithm.IsWellFormed(algorithm, Convert.ToBase64String(new byte[lengths[i] + 1])), names[i] + " too long");
                Check.False(S3ChecksumAlgorithm.IsWellFormed(algorithm, Convert.ToBase64String(new byte[lengths[i] - 1])), names[i] + " too short");
                Check.False(S3ChecksumAlgorithm.IsWellFormed(algorithm, "not base64!"), names[i] + " not base64");
                Check.False(S3ChecksumAlgorithm.IsWellFormed(algorithm, null), names[i] + " null");
            }

            S3ChecksumAlgorithmEnum none;
            Check.False(S3ChecksumAlgorithm.TryParse("MD5", out none), "MD5 is not a flexible checksum");
            Check.False(S3ChecksumAlgorithm.TryParse(null, out none), "null");
            Check.False(S3ChecksumAlgorithm.TryParse("None", out none), "None is not a wire name");
            Check.False(S3ChecksumAlgorithm.TryParseHeaderName("x-amz-checksum-algorithm", out none), "the algorithm header carries no value");
            Check.False(S3ChecksumAlgorithm.TryParseHeaderName("x-amz-checksum-type", out none), "the type header carries no value");
            Check.False(S3ChecksumAlgorithm.TryParseHeaderName("x-amz-checksum-mode", out none), "the mode header carries no value");
            Check.Equal(S3ChecksumAlgorithmEnum.None, none, "a failed parse yields None");
            Check.Throws<ArgumentException>(() => S3ChecksumAlgorithm.Name(S3ChecksumAlgorithmEnum.None), "None has no name");
            return Task.CompletedTask;
        }

        private static void Vectors(string text, string crc32, string crc32c, string crc64nvme, string sha1, string sha256)
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            string label = "\"" + text + "\" ";
            Check.Equal(crc32, S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, data), label + "CRC32");
            Check.Equal(crc32c, S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32c, data), label + "CRC32C");
            Check.Equal(crc64nvme, S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, data), label + "CRC64NVME");
            Check.Equal(sha1, S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha1, data), label + "SHA1");
            Check.Equal(sha256, S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha256, data), label + "SHA256");
        }

        private static bool Same(byte[] expected, byte[] actual)
        {
            return expected.AsSpan().SequenceEqual(actual);
        }

        private static ulong ReferenceCrc64Nvme(byte[] data)
        {
            ulong crc = 0xFFFFFFFFFFFFFFFFUL;
            foreach (byte b in data)
            {
                crc ^= b;
                for (int k = 0; k < 8; k++) crc = (crc & 1UL) != 0 ? (crc >> 1) ^ 0x9A6C9329AC4BC9B5UL : crc >> 1;
            }

            return crc ^ 0xFFFFFFFFFFFFFFFFUL;
        }

        private static byte[] Frame(byte[] payload, int chunkSize, string? extension, string? trailer)
        {
            using (MemoryStream output = new MemoryStream())
            {
                int offset = 0;
                while (offset < payload.Length)
                {
                    int size = Math.Min(chunkSize, payload.Length - offset);
                    WriteAscii(output, size.ToString("x") + (extension ?? String.Empty) + "\r\n");
                    output.Write(payload, offset, size);
                    WriteAscii(output, "\r\n");
                    offset += size;
                }

                WriteAscii(output, "0" + (extension ?? String.Empty) + "\r\n");
                WriteAscii(output, trailer ?? "\r\n");
                return output.ToArray();
            }
        }

        private static void WriteAscii(MemoryStream output, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            output.Write(bytes, 0, bytes.Length);
        }

        private static async Task<byte[]> DecodeAsync(byte[] framed, int trickle, CancellationToken ct)
        {
            Stream source = trickle > 0 ? new TrickleStream(framed, trickle) : new MemoryStream(framed, false);
            using (source)
            using (AwsChunkedStream decoder = new AwsChunkedStream(source))
            using (MemoryStream output = new MemoryStream())
            {
                await decoder.CopyToAsync(output, 4096, ct).ConfigureAwait(false);
                return output.ToArray();
            }
        }

        private static byte[] DecodeSync(byte[] framed)
        {
            using (MemoryStream source = new MemoryStream(framed, false))
            using (AwsChunkedStream decoder = new AwsChunkedStream(source))
            using (MemoryStream output = new MemoryStream())
            {
                decoder.CopyTo(output);
                return output.ToArray();
            }
        }

        private static async Task ExpectThrowsExactlyAsync<T>(byte[] framed, string label, CancellationToken ct) where T : Exception
        {
            Exception? caught = null;
            try
            {
                await DecodeAsync(framed, 0, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                caught = ex;
            }

            Check.True(caught != null, label + ": expected " + typeof(T).Name + ", nothing thrown");
            Check.Equal(typeof(T).Name, caught!.GetType().Name, label);
        }

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= haystack.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length && match; j++) match = haystack[i + j] == needle[j];
                if (match) return i;
            }

            return -1;
        }

        private static SigV4Request Request(string method, string path, string query, params string[] headers)
        {
            SigV4Request request = new SigV4Request();
            request.Method = method;
            request.RawPath = path;
            request.RawQuery = query;
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < headers.Length; i += 2) map[headers[i]] = headers[i + 1];
            request.Headers = map;
            return request;
        }
    }
}
