namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Reflection;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Xml.Linq;
    using Amazon.S3;
    using Amazon.S3.Model;
    using Amazon.S3.Transfer;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.S3;
    using Touchstone.Core;

    /// <summary>
    /// Multipart checksums (S11 in <c>S3_IMPROVEMENTS_PLAN.md</c>): <c>CreateMultipartUpload</c> records and returns
    /// <c>x-amz-checksum-algorithm</c> and <c>x-amz-checksum-type</c>; <c>UploadPart</c> verifies, stores, and returns each
    /// part's checksum and <c>UploadPartCopy</c> computes it; <c>ListParts</c> reports them;
    /// <c>CompleteMultipartUpload</c> checks the listed part checksums (<c>400 InvalidPart</c>) and stores a
    /// <c>COMPOSITE</c> (<c>-N</c>) or <c>FULL_OBJECT</c> (CRCs combined) checksum, which <c>HeadObject</c> and
    /// <c>GetObject</c> report, and a part read reports the part's own; the CRC combination agrees with AWSSDK.S3's own CRCs
    /// and its download validation. Part of <see cref="S3ProtocolSuite"/>, so it runs in Durable and Memory mode.
    /// </summary>
    public static class S3MultipartChecksumCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const int MiB = 1024 * 1024;
        private const string AccessKey = "mpck-access";
        private const string SecretKey = "mpck-secret";

        private static readonly S3ChecksumAlgorithmEnum[] _Crcs = new S3ChecksumAlgorithmEnum[] { S3ChecksumAlgorithmEnum.Crc32, S3ChecksumAlgorithmEnum.Crc32c, S3ChecksumAlgorithmEnum.Crc64Nvme };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Test cases.</returns>
        public static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "MultipartChecksumCore", "S11: S3MultipartChecksum combines CRC32, CRC32C, and CRC64NVME part checksums into the whole object's (checked against AWSSDK.S3's own CRCs for random splits, empty and one-byte parts, and very large lengths), computes the composite checksum with -N, and knows which types each algorithm allows", ct => CoreAsync(ct)),
                new TestCaseDescriptor(SuiteId, "MultipartChecksumCreate", "S11.1: CreateMultipartUpload records x-amz-checksum-algorithm and x-amz-checksum-type and returns them (CRC64NVME defaults to FULL_OBJECT, the others to COMPOSITE); FULL_OBJECT with SHA1 or SHA256, COMPOSITE with CRC64NVME, a type without an algorithm, and malformed values are 400 InvalidRequest; no algorithm returns neither header", ct => CreateAsync(ct)),
                new TestCaseDescriptor(SuiteId, "MultipartChecksumParts", "S11.2: UploadPart verifies the part's checksum (header or trailer; a wrong one is 400 BadDigest and keeps the part already staged), refuses another algorithm (400 InvalidRequest), computes it when none is sent, and returns it; UploadPartCopy computes it into CopyPartResult; ListParts reports ChecksumAlgorithm, ChecksumType, and each part's; an upload without an algorithm only verifies", ct => PartsAsync(ct)),
                new TestCaseDescriptor(SuiteId, "MultipartChecksumComplete", "S11.3, S11.4: CompleteMultipartUpload stores COMPOSITE (-N) and FULL_OBJECT (combined) checksums for every allowed algorithm, returns them in the result, HeadObject and GetObject report them, and a part read of a COMPOSITE object reports the part's own (a FULL_OBJECT object's part reports none, S01.4 MPC-6); a wrong part checksum is 400 InvalidPart and a missing one (COMPOSITE) 400 InvalidRequest with the upload kept; the whole-object header is checked (BadDigest); a type or algorithm header that differs is 400 InvalidRequest; an upload without an algorithm (and a REST multipart completion) gets the CRC64NVME default, and any part checksum listed for it is 400 InvalidPart (MPC-5); CopyObject of a composite object gets a FULL_OBJECT checksum of the same algorithm (CHK-5)", ct => CompleteAsync(ct)),
                new TestCaseDescriptor(SuiteId, "MultipartChecksumSdk", "S11.5: AWSSDK.S3 TransferUtility at its defaults and with SHA256, CRC32C, and CRC64NVME forced, and the low-level API with ChecksumType FULL_OBJECT, upload; GetObject with ChecksumMode ENABLED validates the whole object (FULL_OBJECT) and each part read, on an anonymous node and with S3.AllowAnonymous false", ct => SdkAsync(ct))
            };
        }

        #endregion

        #region Private-Methods

        private static Task CoreAsync(CancellationToken ct)
        {
            Random random = new Random(1100);
            byte[] data = RandomNumberGenerator.GetBytes(3 * MiB + 101);
            foreach (S3ChecksumAlgorithmEnum algorithm in _Crcs)
            {
                string name = S3ChecksumAlgorithm.Name(algorithm);
                string whole = SdkCrc(algorithm, data);
                Check.Equal(whole, S3ChecksumAlgorithm.ComputeBase64(algorithm, data), name + ": PepperX and AWSSDK.S3 agree on the whole object's CRC");

                for (int trial = 0; trial < 12; trial++)
                {
                    // Random cuts, including an empty part and a one-byte part on some trials.
                    List<int> cuts = new List<int> { 0, data.Length };
                    int count = 1 + random.Next(6);
                    for (int i = 0; i < count; i++) cuts.Add(random.Next(data.Length + 1));
                    if (trial % 3 == 0) cuts.Add(cuts[1]);
                    if (trial % 4 == 1) cuts.Add(1);
                    cuts.Sort();
                    List<string> checksums = new List<string>();
                    List<long> sizes = new List<long>();
                    for (int i = 0; i + 1 < cuts.Count; i++)
                    {
                        byte[] piece = data.AsSpan(cuts[i], cuts[i + 1] - cuts[i]).ToArray();
                        checksums.Add(SdkCrc(algorithm, piece));
                        sizes.Add(piece.Length);
                    }
                    Check.Equal(whole, S3MultipartChecksum.CombineFullObject(algorithm, checksums, sizes), name + ": combined from " + checksums.Count + " parts (trial " + trial + ")");
                }

                // One part is itself; the empty object is zero.
                Check.Equal(whole, S3MultipartChecksum.CombineFullObject(algorithm, new List<string> { whole }, new List<long> { data.Length }), name + ": one part");
                Check.Equal(SdkCrc(algorithm, Array.Empty<byte>()), S3MultipartChecksum.CombineFullObject(algorithm, new List<string> { SdkCrc(algorithm, Array.Empty<byte>()) }, new List<long> { 0 }), name + ": empty");

                // Lengths past what a test can hold: combining is associative, so (a.b).c and a.(b.c) agree.
                ulong a = 0x1234567890ABCDEFUL & Mask(algorithm);
                ulong b = 0x0FEDCBA987654321UL & Mask(algorithm);
                ulong c = 0x1111222233334444UL & Mask(algorithm);
                long lb = 5L * 1024 * MiB * 1024 + 3;
                long lc = 7L * 1024 * MiB + 9;
                ulong left = S3MultipartChecksum.Combine(algorithm, S3MultipartChecksum.Combine(algorithm, a, b, lb), c, lc);
                ulong right = S3MultipartChecksum.Combine(algorithm, a, S3MultipartChecksum.Combine(algorithm, b, c, lc), lb + lc);
                Check.Equal(left, right, name + ": combining is associative for terabyte lengths");
            }

            // Composite: the algorithm over the binary part checksums, with -N.
            byte[] p1 = RandomNumberGenerator.GetBytes(1000);
            byte[] p2 = RandomNumberGenerator.GetBytes(2000);
            foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
            {
                string c1 = S3ChecksumAlgorithm.ComputeBase64(algorithm, p1);
                string c2 = S3ChecksumAlgorithm.ComputeBase64(algorithm, p2);
                byte[] joined = Convert.FromBase64String(c1).Concat(Convert.FromBase64String(c2)).ToArray();
                Check.Equal(S3ChecksumAlgorithm.ComputeBase64(algorithm, joined) + "-2", S3MultipartChecksum.Composite(algorithm, new List<string> { c1, c2 }), S3ChecksumAlgorithm.Name(algorithm) + ": composite");
            }

            Check.True(S3MultipartChecksum.SupportsFullObject(S3ChecksumAlgorithmEnum.Crc64Nvme) && !S3MultipartChecksum.SupportsFullObject(S3ChecksumAlgorithmEnum.Sha256), "FULL_OBJECT is for CRCs");
            Check.True(!S3MultipartChecksum.SupportsComposite(S3ChecksumAlgorithmEnum.Crc64Nvme) && S3MultipartChecksum.SupportsComposite(S3ChecksumAlgorithmEnum.Sha1), "COMPOSITE is not for CRC64NVME");
            Check.Equal(ChecksumTypeEnum.FullObject, S3MultipartChecksum.DefaultType(S3ChecksumAlgorithmEnum.Crc64Nvme), "CRC64NVME defaults to FULL_OBJECT");
            Check.Equal(ChecksumTypeEnum.Composite, S3MultipartChecksum.DefaultType(S3ChecksumAlgorithmEnum.Crc32), "CRC32 defaults to COMPOSITE");
            ChecksumTypeEnum parsed;
            Check.True(S3MultipartChecksum.TryParseType("full_object", out parsed) && parsed == ChecksumTypeEnum.FullObject, "FULL_OBJECT parses without regard to case");
            Check.False(S3MultipartChecksum.TryParseType("PARTIAL", out parsed), "an unknown type does not parse");
            InvalidChecksumException refused = Expect<InvalidChecksumException>(() => S3MultipartChecksum.RequireAllowed(S3ChecksumAlgorithmEnum.Sha256, ChecksumTypeEnum.FullObject), "FULL_OBJECT with SHA256");
            Check.Equal("The FULL_OBJECT checksum type cannot be used with the sha256 checksum algorithm.", refused.Message, "the refusal names the type and algorithm");
            Expect<InvalidChecksumException>(() => S3MultipartChecksum.RequireAllowed(S3ChecksumAlgorithmEnum.Crc64Nvme, ChecksumTypeEnum.Composite), "COMPOSITE with CRC64NVME");
            Expect<ArgumentException>(() => S3MultipartChecksum.CombineFullObject(S3ChecksumAlgorithmEnum.Sha1, new List<string> { "AAAA" }, new List<long> { 1 }), "SHA1 does not combine");
            Expect<ArgumentException>(() => S3MultipartChecksum.CombineFullObject(S3ChecksumAlgorithmEnum.Crc32, new List<string> { "%%%" }, new List<long> { 1 }), "a malformed part checksum");
            return Task.CompletedTask;
        }

        private static async Task CreateAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
                {
                    string name = S3ChecksumAlgorithm.Name(algorithm);
                    string expectedType = algorithm == S3ChecksumAlgorithmEnum.Crc64Nvme ? "FULL_OBJECT" : "COMPOSITE";
                    using (HttpResponseMessage created = await SendAsync(http, HttpMethod.Post, url + "/c-" + name + "?uploads", null, Headers("x-amz-checksum-algorithm", name), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)created.StatusCode, name + ": CreateMultipartUpload " + await created.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                        Check.Equal(name, HeaderOf(created, "x-amz-checksum-algorithm"), name + ": returns the algorithm");
                        Check.Equal(expectedType, HeaderOf(created, "x-amz-checksum-type"), name + ": returns the default type");
                    }

                    // CRC32 and CRC32C allow both types, CRC64NVME only FULL_OBJECT, SHA1 and SHA256 only COMPOSITE.
                    string allowed = S3MultipartChecksum.SupportsFullObject(algorithm) ? "FULL_OBJECT" : "COMPOSITE";
                    string? refused = !S3MultipartChecksum.SupportsFullObject(algorithm) ? "FULL_OBJECT" : (!S3MultipartChecksum.SupportsComposite(algorithm) ? "COMPOSITE" : null);
                    using (HttpResponseMessage typed = await SendAsync(http, HttpMethod.Post, url + "/t-" + name + "?uploads", null, Headers("x-amz-checksum-algorithm", name.ToLowerInvariant(), "x-amz-checksum-type", allowed), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)typed.StatusCode, name + " " + allowed + ": CreateMultipartUpload");
                        Check.Equal(allowed, HeaderOf(typed, "x-amz-checksum-type"), name + ": returns the type asked for");
                    }

                    if (refused != null)
                    {
                        await ExpectErrorAsync(http, HttpMethod.Post, url + "/r-" + name + "?uploads", Headers("x-amz-checksum-algorithm", name, "x-amz-checksum-type", refused), 400, "InvalidRequest",
                            "The " + refused + " checksum type cannot be used with the " + name.ToLowerInvariant() + " checksum algorithm.", name + " " + refused, ct).ConfigureAwait(false);
                    }
                }

                await ExpectErrorAsync(http, HttpMethod.Post, url + "/x?uploads", Headers("x-amz-checksum-type", "FULL_OBJECT"), 400, "InvalidRequest", null, "a type without an algorithm", ct).ConfigureAwait(false);
                await ExpectErrorAsync(http, HttpMethod.Post, url + "/x?uploads", Headers("x-amz-checksum-algorithm", "MD5"), 400, "InvalidRequest", "Value for x-amz-checksum-algorithm header is invalid.", "an unknown algorithm", ct).ConfigureAwait(false);
                await ExpectErrorAsync(http, HttpMethod.Post, url + "/x?uploads", Headers("x-amz-checksum-algorithm", "CRC32", "x-amz-checksum-type", "PARTIAL"), 400, "InvalidRequest", "Value for x-amz-checksum-type header is invalid.", "an unknown type", ct).ConfigureAwait(false);

                using (HttpResponseMessage plain = await SendAsync(http, HttpMethod.Post, url + "/plain?uploads", null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)plain.StatusCode, "CreateMultipartUpload without an algorithm");
                    Check.Equal(null, HeaderOf(plain, "x-amz-checksum-algorithm"), "no algorithm header without an algorithm");
                    Check.Equal(null, HeaderOf(plain, "x-amz-checksum-type"), "no type header without an algorithm");
                }
            }, ct).ConfigureAwait(false);
        }

        private static async Task PartsAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                byte[] part1 = RandomNumberGenerator.GetBytes(5 * MiB);
                byte[] part2 = RandomNumberGenerator.GetBytes(1000);
                byte[] other = RandomNumberGenerator.GetBytes(1000);

                foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
                {
                    string name = S3ChecksumAlgorithm.Name(algorithm);
                    string header = S3ChecksumAlgorithm.HeaderName(algorithm);
                    string key = url + "/p-" + name.ToLowerInvariant();
                    string uploadId = await CreateUploadAsync(http, key, name, null, ct).ConfigureAwait(false);
                    string c1 = S3ChecksumAlgorithm.ComputeBase64(algorithm, part1);
                    string c2 = S3ChecksumAlgorithm.ComputeBase64(algorithm, part2);

                    // Part 1 with its checksum in a header: verified, returned.
                    using (HttpResponseMessage up = await SendAsync(http, HttpMethod.Put, key + "?partNumber=1&uploadId=" + uploadId, part1, Headers(header, c1), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)up.StatusCode, name + ": UploadPart 1 " + await up.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                        Check.Equal(c1, HeaderOf(up, header), name + ": UploadPart returns the part's checksum");
                    }

                    // Part 2 with no checksum: computed and returned.
                    using (HttpResponseMessage up = await SendAsync(http, HttpMethod.Put, key + "?partNumber=2&uploadId=" + uploadId, part2, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)up.StatusCode, name + ": UploadPart 2");
                        Check.Equal(c2, HeaderOf(up, header), name + ": a part sent without a checksum gets one computed");
                    }

                    // A wrong value is BadDigest and keeps the staged part 2; another algorithm is InvalidRequest.
                    await ExpectErrorAsync(http, HttpMethod.Put, key + "?partNumber=2&uploadId=" + uploadId, other, Headers(header, c2), 400, "BadDigest",
                        "The " + name + " you specified did not match the calculated checksum.", name + ": wrong part checksum", ct).ConfigureAwait(false);
                    S3ChecksumAlgorithmEnum another = algorithm == S3ChecksumAlgorithmEnum.Sha256 ? S3ChecksumAlgorithmEnum.Crc32 : S3ChecksumAlgorithmEnum.Sha256;
                    await ExpectErrorAsync(http, HttpMethod.Put, key + "?partNumber=2&uploadId=" + uploadId, other, Headers(S3ChecksumAlgorithm.HeaderName(another), S3ChecksumAlgorithm.ComputeBase64(another, other)), 400, "InvalidRequest",
                        "Checksum Type mismatch occurred, expected checksum Type: " + name.ToLowerInvariant() + ", actual checksum Type: " + S3ChecksumAlgorithm.Name(another).ToLowerInvariant(), name + ": another algorithm", ct).ConfigureAwait(false);

                    // ListParts reports the algorithm, type, and each part's checksum (part 2 still the first upload).
                    XElement list = await ListPartsAsync(http, key, uploadId, ct).ConfigureAwait(false);
                    Check.Equal(name, Child(list, "ChecksumAlgorithm"), name + ": ListParts ChecksumAlgorithm");
                    Check.Equal(algorithm == S3ChecksumAlgorithmEnum.Crc64Nvme ? "FULL_OBJECT" : "COMPOSITE", Child(list, "ChecksumType"), name + ": ListParts ChecksumType");
                    List<XElement> parts = list.Elements().Where(e => e.Name.LocalName == "Part").ToList();
                    Check.Equal(2, parts.Count, name + ": two parts listed");
                    Check.Equal(c1, Child(parts[0], "Checksum" + name), name + ": part 1's checksum listed");
                    Check.Equal(c2, Child(parts[1], "Checksum" + name), name + ": a refused upload kept part 2's checksum");
                    await AbortAsync(http, key, uploadId, ct).ConfigureAwait(false);
                }

                // A trailer (STREAMING-UNSIGNED-PAYLOAD-TRAILER) carries the part checksum too.
                string trailerKey = url + "/p-trailer";
                string trailerUpload = await CreateUploadAsync(http, trailerKey, "CRC32C", null, ct).ConfigureAwait(false);
                string crc32c = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32c, part2);
                using (HttpResponseMessage up = await PutTrailerAsync(http, trailerKey + "?partNumber=1&uploadId=" + trailerUpload, part2, "x-amz-checksum-crc32c", "x-amz-checksum-crc32c:" + crc32c + "\r\n\r\n", ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)up.StatusCode, "UploadPart with a CRC32C trailer " + await up.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    Check.Equal(crc32c, HeaderOf(up, "x-amz-checksum-crc32c"), "the trailer's checksum is returned");
                }
                using (HttpResponseMessage up = await PutTrailerAsync(http, trailerKey + "?partNumber=1&uploadId=" + trailerUpload, other, "x-amz-checksum-crc32c", "x-amz-checksum-crc32c:" + crc32c + "\r\n\r\n", ct).ConfigureAwait(false))
                {
                    await ExpectErrorAsync(up, 400, "BadDigest", null, "a wrong trailer checksum", ct).ConfigureAwait(false);
                }
                await AbortAsync(http, trailerKey, trailerUpload, ct).ConfigureAwait(false);

                // UploadPartCopy computes the part's checksum of the bytes copied.
                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/source", part1, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)put.StatusCode, "PutObject source");
                }
                string copyKey = url + "/p-copy";
                string copyUpload = await CreateUploadAsync(http, copyKey, "SHA1", null, ct).ConfigureAwait(false);
                string bucket = url.Substring(url.LastIndexOf('/') + 1);
                using (HttpResponseMessage copied = await SendAsync(http, HttpMethod.Put, copyKey + "?partNumber=1&uploadId=" + copyUpload, null, Headers("x-amz-copy-source", "/" + bucket + "/source", "x-amz-copy-source-range", "bytes=0-999"), ct).ConfigureAwait(false))
                {
                    string xml = await copied.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)copied.StatusCode, "UploadPartCopy " + xml);
                    Check.Equal(S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha1, part1.AsSpan(0, 1000)), Child(XDocument.Parse(xml).Root!, "ChecksumSHA1"), "CopyPartResult ChecksumSHA1 of the range");
                }
                await AbortAsync(http, copyKey, copyUpload, ct).ConfigureAwait(false);

                // An upload without an algorithm verifies a part's checksum but lists none.
                string plainKey = url + "/p-plain";
                string plainUpload = await CreateUploadAsync(http, plainKey, null, null, ct).ConfigureAwait(false);
                string crc32 = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, part2);
                using (HttpResponseMessage up = await SendAsync(http, HttpMethod.Put, plainKey + "?partNumber=1&uploadId=" + plainUpload, part2, Headers("x-amz-checksum-crc32", crc32), ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)up.StatusCode, "UploadPart with a CRC32 on an upload without an algorithm");
                    Check.Equal(crc32, HeaderOf(up, "x-amz-checksum-crc32"), "the verified checksum is returned");
                }
                await ExpectErrorAsync(http, HttpMethod.Put, plainKey + "?partNumber=1&uploadId=" + plainUpload, other, Headers("x-amz-checksum-crc32", crc32), 400, "BadDigest", null, "a wrong CRC32 on an upload without an algorithm", ct).ConfigureAwait(false);
                XElement plainList = await ListPartsAsync(http, plainKey, plainUpload, ct).ConfigureAwait(false);
                Check.Equal(null, Child(plainList, "ChecksumAlgorithm"), "no ChecksumAlgorithm for an upload without one");
                Check.Equal(null, Child(plainList.Elements().First(e => e.Name.LocalName == "Part"), "ChecksumCRC32"), "no part checksum listed for an upload without an algorithm");
                await AbortAsync(http, plainKey, plainUpload, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task CompleteAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                byte[][] pieces = new byte[][] { RandomNumberGenerator.GetBytes(5 * MiB + 3), RandomNumberGenerator.GetBytes(5 * MiB), RandomNumberGenerator.GetBytes(777) };
                byte[] whole = pieces.SelectMany(p => p).ToArray();
                string bucket = url.Substring(url.LastIndexOf('/') + 1);

                foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
                {
                    foreach (ChecksumTypeEnum type in new ChecksumTypeEnum[] { ChecksumTypeEnum.Composite, ChecksumTypeEnum.FullObject })
                    {
                        bool allowed = type == ChecksumTypeEnum.FullObject ? S3MultipartChecksum.SupportsFullObject(algorithm) : S3MultipartChecksum.SupportsComposite(algorithm);
                        if (!allowed) continue;
                        string name = S3ChecksumAlgorithm.Name(algorithm);
                        string typeName = S3MultipartChecksum.TypeName(type);
                        string label = name + " " + typeName;
                        string header = S3ChecksumAlgorithm.HeaderName(algorithm);
                        string key = url + "/o-" + name.ToLowerInvariant() + "-" + typeName.ToLowerInvariant();
                        string uploadId = await CreateUploadAsync(http, key, name, typeName, ct).ConfigureAwait(false);
                        List<string> etags = new List<string>();
                        List<string> checksums = new List<string>();
                        for (int i = 0; i < pieces.Length; i++)
                        {
                            etags.Add(await UploadPartAsync(http, key, uploadId, i + 1, pieces[i], null, ct).ConfigureAwait(false));
                            checksums.Add(S3ChecksumAlgorithm.ComputeBase64(algorithm, pieces[i]));
                        }

                        string expected = type == ChecksumTypeEnum.Composite
                            ? S3ChecksumAlgorithm.ComputeBase64(algorithm, checksums.SelectMany(Convert.FromBase64String).ToArray()) + "-3"
                            : S3ChecksumAlgorithm.ComputeBase64(algorithm, whole);

                        // A wrong part checksum is InvalidPart; a missing one on a COMPOSITE upload is InvalidRequest; the
                        // upload stays open after both.
                        List<string> wrong = new List<string>(checksums);
                        wrong[1] = checksums[0];
                        await ExpectCompleteErrorAsync(http, key, uploadId, CompleteBody(etags, name, wrong), null, 400, "InvalidPart", label + ": a wrong part checksum", ct).ConfigureAwait(false);
                        if (type == ChecksumTypeEnum.Composite)
                        {
                            await ExpectCompleteErrorAsync(http, key, uploadId, CompleteBody(etags, null, null), null, 400, "InvalidRequest", label + ": part checksums missing", ct,
                                "The upload was created using a " + name.ToLowerInvariant() + " checksum. The complete request must include the checksum for each part. It was missing for part 1 in the request.").ConfigureAwait(false);
                        }
                        await ExpectCompleteErrorAsync(http, key, uploadId, CompleteBody(etags, name, checksums), Headers("x-amz-checksum-type", type == ChecksumTypeEnum.Composite ? "FULL_OBJECT" : "COMPOSITE"), 400, "InvalidRequest", label + ": another type", ct,
                            "The upload was created using the " + typeName + " checksum mode. The complete request must use the same checksum mode.").ConfigureAwait(false);
                        S3ChecksumAlgorithmEnum another = algorithm == S3ChecksumAlgorithmEnum.Crc32 ? S3ChecksumAlgorithmEnum.Crc32c : S3ChecksumAlgorithmEnum.Crc32;
                        await ExpectCompleteErrorAsync(http, key, uploadId, CompleteBody(etags, name, checksums), Headers(S3ChecksumAlgorithm.HeaderName(another), S3ChecksumAlgorithm.ComputeBase64(another, whole)), 400, "InvalidRequest", label + ": another algorithm's whole-object checksum", ct).ConfigureAwait(false);
                        string wrongWhole = type == ChecksumTypeEnum.Composite ? checksums[0] + "-3" : checksums[0];
                        await ExpectCompleteErrorAsync(http, key, uploadId, CompleteBody(etags, name, checksums), Headers(header, wrongWhole), 400, "BadDigest", label + ": a wrong whole-object checksum", ct,
                            "The " + name.ToLowerInvariant() + " you specified did not match the calculated checksum.").ConfigureAwait(false);

                        // The right one completes (with the whole-object header for FULL_OBJECT, and the part checksums
                        // left out, which FULL_OBJECT allows).
                        Dictionary<string, string>? completeHeaders = type == ChecksumTypeEnum.FullObject ? Headers(header, expected, "x-amz-checksum-type", typeName) : null;
                        string body = type == ChecksumTypeEnum.FullObject ? CompleteBody(etags, null, null) : CompleteBody(etags, name, checksums);
                        using (HttpResponseMessage done = await SendAsync(http, HttpMethod.Post, key + "?uploadId=" + uploadId, Encoding.UTF8.GetBytes(body), completeHeaders, ct).ConfigureAwait(false))
                        {
                            string xml = await done.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(200, (int)done.StatusCode, label + ": CompleteMultipartUpload " + xml);
                            XElement root = XDocument.Parse(xml).Root!;
                            Check.Equal(expected, Child(root, "Checksum" + name), label + ": CompleteMultipartUploadResult checksum");
                            Check.Equal(typeName, Child(root, "ChecksumType"), label + ": CompleteMultipartUploadResult type");
                        }

                        using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, key, null, Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(expected, HeaderOf(head, header), label + ": HeadObject checksum");
                            Check.Equal(typeName, HeaderOf(head, "x-amz-checksum-type"), label + ": HeadObject type");
                        }
                        using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, key, null, Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
                        {
                            Check.Equal(expected, HeaderOf(get, header), label + ": GetObject checksum");
                            Check.True((await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).AsSpan().SequenceEqual(whole), label + ": GetObject bytes");
                        }
                        for (int i = 0; i < pieces.Length; i++)
                        {
                            using (HttpResponseMessage part = await SendAsync(http, HttpMethod.Get, key + "?partNumber=" + (i + 1), null, Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
                            {
                                Check.Equal(206, (int)part.StatusCode, label + ": part " + (i + 1));
                                // S01.4 MPC-6: a COMPOSITE object's part reports its own checksum and COMPOSITE; a FULL_OBJECT
                                // object's part reports no checksum and no type.
                                bool composite = typeName == "COMPOSITE";
                                Check.Equal(composite ? checksums[i] : null, HeaderOf(part, header), label + ": part " + (i + 1) + (composite ? " reports its own checksum" : " reports no checksum"));
                                Check.Equal(composite ? typeName : null, HeaderOf(part, "x-amz-checksum-type"), label + ": part " + (i + 1) + (composite ? " reports COMPOSITE" : " reports no type"));
                            }
                            using (HttpResponseMessage part = await SendAsync(http, HttpMethod.Head, key + "?partNumber=" + (i + 1), null, Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
                            {
                                Check.Equal(typeName == "COMPOSITE" ? checksums[i] : null, HeaderOf(part, header), label + ": HeadObject part " + (i + 1));
                            }
                        }
                        using (HttpResponseMessage part = await SendAsync(http, HttpMethod.Get, key + "?partNumber=1", null, null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(null, HeaderOf(part, header), label + ": no part checksum without checksum mode");
                        }
                    }
                }

                // CHK-5: CopyObject of a composite CRC32 object gets the FULL_OBJECT CRC32 of the whole object.
                string source = "o-crc32-composite";
                using (HttpResponseMessage copied = await SendAsync(http, HttpMethod.Put, url + "/chk5-copy", null, Headers("x-amz-copy-source", "/" + bucket + "/" + source), ct).ConfigureAwait(false))
                {
                    string xml = await copied.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)copied.StatusCode, "CopyObject of a composite object " + xml);
                    XElement root = XDocument.Parse(xml).Root!;
                    Check.Equal(S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, whole), Child(root, "ChecksumCRC32"), "CopyObjectResult ChecksumCRC32 is the whole object's");
                    Check.Equal("FULL_OBJECT", Child(root, "ChecksumType"), "CopyObjectResult ChecksumType");
                    Check.Equal(null, Child(root, "ChecksumCRC64NVME"), "no CRC64NVME on the copy");
                }

                // No algorithm: the CRC64NVME default over the assembled bytes, reported by the result.
                string plainKey = url + "/o-plain";
                string plainUpload = await CreateUploadAsync(http, plainKey, null, null, ct).ConfigureAwait(false);
                List<string> plainEtags = new List<string>();
                for (int i = 0; i < pieces.Length; i++) plainEtags.Add(await UploadPartAsync(http, plainKey, plainUpload, i + 1, pieces[i], null, ct).ConfigureAwait(false));
                // S01.4 MPC-5: an upload without an algorithm stored no part checksums, so any listed one is InvalidPart
                // (Amazon S3's message), whether wrong or the part's real CRC64NVME; the upload stays open.
                await ExpectCompleteErrorAsync(http, plainKey, plainUpload, CompleteBody(plainEtags, "CRC32", new List<string> { "AAAAAA==", "AAAAAA==", "AAAAAA==" }), null, 400, "InvalidPart", "a listed CRC32 on an upload without an algorithm", ct,
                    "One or more of the specified parts could not be found.  The part may not have been uploaded, or the specified entity tag may not match the part's entity tag.").ConfigureAwait(false);
                await ExpectCompleteErrorAsync(http, plainKey, plainUpload, CompleteBody(plainEtags, "CRC64NVME", pieces.Select(piece => S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, piece)).ToList()), null, 400, "InvalidPart", "the parts' real CRC64NVME listed on an upload without an algorithm", ct).ConfigureAwait(false);
                using (HttpResponseMessage done = await SendAsync(http, HttpMethod.Post, plainKey + "?uploadId=" + plainUpload, Encoding.UTF8.GetBytes(CompleteBody(plainEtags, null, null)), null, ct).ConfigureAwait(false))
                {
                    string xml = await done.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)done.StatusCode, "an upload without an algorithm completes with no part checksums listed " + xml);
                    XElement root = XDocument.Parse(xml).Root!;
                    Check.Equal(S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, whole), Child(root, "ChecksumCRC64NVME"), "the CRC64NVME default in the result");
                    Check.Equal("FULL_OBJECT", Child(root, "ChecksumType"), "the default is FULL_OBJECT");
                }

                // No algorithm with a full-object header: verified over the assembled bytes and stored.
                string namedKey = url + "/o-named";
                string namedUpload = await CreateUploadAsync(http, namedKey, null, null, ct).ConfigureAwait(false);
                List<string> namedEtags = new List<string>();
                for (int i = 0; i < pieces.Length; i++) namedEtags.Add(await UploadPartAsync(http, namedKey, namedUpload, i + 1, pieces[i], null, ct).ConfigureAwait(false));
                string sha256 = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha256, whole);
                await ExpectCompleteErrorAsync(http, namedKey, namedUpload, CompleteBody(namedEtags, null, null), Headers("x-amz-checksum-sha256", S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha256, pieces[0])), 400, "BadDigest", "a wrong whole-object SHA256 on an upload without an algorithm", ct).ConfigureAwait(false);
                using (HttpResponseMessage done = await SendAsync(http, HttpMethod.Post, namedKey + "?uploadId=" + namedUpload, Encoding.UTF8.GetBytes(CompleteBody(namedEtags, null, null)), Headers("x-amz-checksum-sha256", sha256), ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)done.StatusCode, "the right whole-object SHA256 (after a refusal kept the upload)");
                }
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, namedKey, null, Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
                {
                    Check.Equal(sha256, HeaderOf(head, "x-amz-checksum-sha256"), "the verified SHA256 is stored");
                }

                // REST reports the composite checksum and the part count in the object's metadata (the part checksums are
                // not written to JSON, as the part sizes are not).
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                using (HttpResponseMessage meta = await server.Client.GetAsync("/v1.0/containers/" + bucket + "/object/metadata?key=o-sha256-composite", ct).ConfigureAwait(false))
                {
                    string json = await meta.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)meta.StatusCode, "REST metadata: " + json);
                    List<string> partSha256 = pieces.Select(p => S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha256, p)).ToList();
                    using (JsonDocument doc = JsonDocument.Parse(json))
                    {
                        Check.Equal(S3MultipartChecksum.Composite(S3ChecksumAlgorithmEnum.Sha256, partSha256), doc.RootElement.GetProperty("ChecksumValue").GetString(), "REST ChecksumValue: " + json);
                        Check.Equal("Composite", doc.RootElement.GetProperty("ChecksumType").GetString(), "REST ChecksumType: " + json);
                        Check.Equal(3, doc.RootElement.GetProperty("PartCount").GetInt32(), "REST PartCount: " + json);
                    }
                }

                // A multipart upload completed over REST gets the default CRC64NVME, which S3 HeadObject reports.
                string restUpload;
                using (HttpResponseMessage created = await server.Client.PostAsync("/v1.0/containers/" + bucket + "/multipart-uploads?key=o-rest", null, ct).ConfigureAwait(false))
                {
                    string json = await created.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.True(created.IsSuccessStatusCode, "REST multipart create: " + json);
                    using (JsonDocument doc = JsonDocument.Parse(json)) restUpload = doc.RootElement.GetProperty("UploadId").GetString()!;
                }
                List<string> restEtags = new List<string>();
                for (int i = 0; i < pieces.Length; i++)
                {
                    using (HttpResponseMessage part = await server.Client.PutAsync("/v1.0/containers/" + bucket + "/multipart-uploads/" + restUpload + "/parts/" + (i + 1), new ByteArrayContent(pieces[i]), ct).ConfigureAwait(false))
                    {
                        string json = await part.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.True(part.IsSuccessStatusCode, "REST part " + (i + 1) + ": " + json);
                        using (JsonDocument doc = JsonDocument.Parse(json)) restEtags.Add(doc.RootElement.GetProperty("ETag").GetString()!);
                    }
                }
                string restBody = "{\"Parts\":[" + String.Join(",", restEtags.Select((e, i) => "{\"PartNumber\":" + (i + 1) + ",\"ETag\":" + JsonSerializer.Serialize(e) + "}")) + "]}";
                using (HttpResponseMessage done = await server.Client.PostAsync("/v1.0/containers/" + bucket + "/multipart-uploads/" + restUpload + "/complete", new StringContent(restBody, Encoding.UTF8, "application/json"), ct).ConfigureAwait(false))
                {
                    Check.True(done.IsSuccessStatusCode, "REST complete: " + await done.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                }
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/o-rest", null, Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
                {
                    Check.Equal(S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, whole), HeaderOf(head, "x-amz-checksum-crc64nvme"), "a REST multipart object has the default CRC64NVME");
                    Check.Equal("FULL_OBJECT", HeaderOf(head, "x-amz-checksum-type"), "a REST multipart object's checksum is FULL_OBJECT");
                }
            }, ct).ConfigureAwait(false);
        }

        private static async Task SdkAsync(CancellationToken ct)
        {
            RestTestServer shared = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            await SdkCasesAsync(shared.S3ServiceUrl!, "pepperx", "pepperx", ct).ConfigureAwait(false);

            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
            }, ct).ConfigureAwait(false))
            {
                await SdkCasesAsync(server.S3ServiceUrl!, AccessKey, SecretKey, ct).ConfigureAwait(false);
            }
        }

        private static async Task SdkCasesAsync(string url, string accessKey, string secretKey, CancellationToken ct)
        {
            using (AmazonS3Client s3 = S3UploadModeCases.DefaultClient(url, accessKey, secretKey))
            using (TransferUtility transfer = new TransferUtility(s3))
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                byte[] data = RandomNumberGenerator.GetBytes(17 * MiB + 5);
                const long PartSize = 6 * MiB;
                List<string> keys = new List<string>();

                foreach (ChecksumAlgorithm? algorithm in new ChecksumAlgorithm?[] { null, ChecksumAlgorithm.SHA256, ChecksumAlgorithm.CRC32C, ChecksumAlgorithm.CRC64NVME })
                {
                    string label = algorithm?.Value ?? "default";
                    string key = "tu-" + label.ToLowerInvariant();
                    keys.Add(key);
                    TransferUtilityUploadRequest upload = new TransferUtilityUploadRequest { BucketName = bucket, Key = key, InputStream = new MemoryStream(data), PartSize = PartSize };
                    if (algorithm != null) upload.ChecksumAlgorithm = algorithm;
                    await transfer.UploadAsync(upload, ct).ConfigureAwait(false);

                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = key, ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false);
                    string? value = head.ChecksumCRC32 ?? head.ChecksumCRC32C ?? head.ChecksumCRC64NVME ?? head.ChecksumSHA1 ?? head.ChecksumSHA256;
                    Check.True(value != null, label + ": TransferUtility upload has a checksum");
                    if (algorithm == ChecksumAlgorithm.SHA256) Check.True(head.ChecksumSHA256 != null && head.ChecksumSHA256.EndsWith("-3", StringComparison.Ordinal), label + ": a composite SHA256 of 3 parts: " + head.ChecksumSHA256);
                    if (algorithm == ChecksumAlgorithm.CRC64NVME) Check.Equal(SdkCrc(S3ChecksumAlgorithmEnum.Crc64Nvme, data), head.ChecksumCRC64NVME, label + ": the CRC64NVME of the whole object");

                    using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key, ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false))
                    {
                        Check.True((await ReadAllAsync(get.ResponseStream, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(data), label + ": GetObject bytes (validated)");
                    }
                    for (int part = 1; part <= 3; part++)
                    {
                        using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key, PartNumber = part, ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false))
                        {
                            byte[] bytes = await ReadAllAsync(get.ResponseStream, ct).ConfigureAwait(false);
                            int start = (int)((part - 1) * PartSize);
                            Check.True(bytes.AsSpan().SequenceEqual(data.AsSpan(start, Math.Min((int)PartSize, data.Length - start))), label + ": part " + part + " bytes (validated)");
                        }
                    }
                }

                // Low level, FULL_OBJECT for each CRC: the combined checksum is what AWSSDK.S3 computes for the whole object,
                // and its download validation accepts it.
                foreach (S3ChecksumAlgorithmEnum crc in _Crcs)
                {
                    ChecksumAlgorithm sdkAlgorithm = ChecksumAlgorithm.FindValue(S3ChecksumAlgorithm.Name(crc));
                    string key = "full-" + S3ChecksumAlgorithm.Name(crc).ToLowerInvariant();
                    keys.Add(key);
                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = key, ChecksumAlgorithm = sdkAlgorithm, ChecksumType = ChecksumType.FULL_OBJECT }, ct).ConfigureAwait(false);
                    Check.Equal("FULL_OBJECT", init.ChecksumType?.Value, key + ": InitiateMultipartUpload ChecksumType");
                    List<PartETag> parts = new List<PartETag>();
                    int[] cuts = new int[] { 0, 5 * MiB + 1, 11 * MiB, data.Length };
                    for (int i = 0; i < 3; i++)
                    {
                        UploadPartResponse up = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = key, UploadId = init.UploadId, PartNumber = i + 1, InputStream = new MemoryStream(data, cuts[i], cuts[i + 1] - cuts[i]), ChecksumAlgorithm = sdkAlgorithm }, ct).ConfigureAwait(false);
                        parts.Add(new PartETag(up));
                    }
                    CompleteMultipartUploadResponse done = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = bucket, Key = key, UploadId = init.UploadId, PartETags = parts }, ct).ConfigureAwait(false);
                    string expected = SdkCrc(crc, data);
                    Check.Equal(expected, crc == S3ChecksumAlgorithmEnum.Crc32 ? done.ChecksumCRC32 : crc == S3ChecksumAlgorithmEnum.Crc32c ? done.ChecksumCRC32C : done.ChecksumCRC64NVME, key + ": the combined CRC is AWSSDK.S3's CRC of the whole object");
                    Check.Equal("FULL_OBJECT", done.ChecksumType?.Value, key + ": CompleteMultipartUpload ChecksumType");
                    using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key, ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false))
                    {
                        Check.True((await ReadAllAsync(get.ResponseStream, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(data), key + ": GetObject bytes (validated against the combined CRC)");
                    }
                }

                foreach (string key in keys) await s3.DeleteObjectAsync(bucket, key, ct).ConfigureAwait(false);
                await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The base64 CRC AWSSDK.S3 computes (its own implementation, not PepperX's).
        /// </summary>
        private static string SdkCrc(S3ChecksumAlgorithmEnum algorithm, byte[] data)
        {
            string method = algorithm switch
            {
                S3ChecksumAlgorithmEnum.Crc32 => "ComputeCRC32Hash",
                S3ChecksumAlgorithmEnum.Crc32c => "ComputeCRC32CHash",
                S3ChecksumAlgorithmEnum.Crc64Nvme => "ComputeCRC64NVMEHash",
                _ => throw new ArgumentException("Not a CRC: " + algorithm)
            };
            object instance = Amazon.Util.CryptoUtilFactory.CryptoInstance;
            MethodInfo? info = instance.GetType().GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[] { typeof(byte[]) }, null);
            if (info == null) throw new InvalidOperationException("AWSSDK.Core has no " + method);
            return (string)info.Invoke(instance, new object[] { data })!;
        }

        private static ulong Mask(S3ChecksumAlgorithmEnum algorithm)
        {
            return algorithm == S3ChecksumAlgorithmEnum.Crc64Nvme ? UInt64.MaxValue : UInt32.MaxValue;
        }

        private static async Task<string> CreateUploadAsync(HttpClient http, string key, string? algorithm, string? type, CancellationToken ct)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (algorithm != null) headers["x-amz-checksum-algorithm"] = algorithm;
            if (type != null) headers["x-amz-checksum-type"] = type;
            using (HttpResponseMessage created = await SendAsync(http, HttpMethod.Post, key + "?uploads", null, headers, ct).ConfigureAwait(false))
            {
                string xml = await created.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(200, (int)created.StatusCode, "CreateMultipartUpload " + key + ": " + xml);
                return Child(XDocument.Parse(xml).Root!, "UploadId")!;
            }
        }

        private static async Task<string> UploadPartAsync(HttpClient http, string key, string uploadId, int partNumber, byte[] body, IDictionary<string, string>? headers, CancellationToken ct)
        {
            using (HttpResponseMessage up = await SendAsync(http, HttpMethod.Put, key + "?partNumber=" + partNumber + "&uploadId=" + uploadId, body, headers, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)up.StatusCode, "UploadPart " + partNumber + " of " + key + ": " + await up.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                return HeaderOf(up, "ETag")!;
            }
        }

        private static async Task<XElement> ListPartsAsync(HttpClient http, string key, string uploadId, CancellationToken ct)
        {
            using (HttpResponseMessage list = await http.GetAsync(key + "?uploadId=" + uploadId, ct).ConfigureAwait(false))
            {
                string xml = await list.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(200, (int)list.StatusCode, "ListParts " + xml);
                return XDocument.Parse(xml).Root!;
            }
        }

        private static async Task AbortAsync(HttpClient http, string key, string uploadId, CancellationToken ct)
        {
            using (HttpResponseMessage aborted = await http.DeleteAsync(key + "?uploadId=" + uploadId, ct).ConfigureAwait(false))
            {
                Check.Equal(204, (int)aborted.StatusCode, "AbortMultipartUpload");
            }
        }

        private static string CompleteBody(List<string> etags, string? algorithm, List<string>? checksums)
        {
            StringBuilder xml = new StringBuilder("<CompleteMultipartUpload xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">");
            for (int i = 0; i < etags.Count; i++)
            {
                xml.Append("<Part><PartNumber>").Append(i + 1).Append("</PartNumber><ETag>").Append(System.Security.SecurityElement.Escape(etags[i])).Append("</ETag>");
                if (algorithm != null && checksums != null) xml.Append("<Checksum").Append(algorithm).Append('>').Append(checksums[i]).Append("</Checksum").Append(algorithm).Append('>');
                xml.Append("</Part>");
            }
            return xml.Append("</CompleteMultipartUpload>").ToString();
        }

        private static async Task ExpectCompleteErrorAsync(HttpClient http, string key, string uploadId, string body, IDictionary<string, string>? headers, int status, string code, string label, CancellationToken ct, string? message = null)
        {
            using (HttpResponseMessage response = await SendAsync(http, HttpMethod.Post, key + "?uploadId=" + uploadId, Encoding.UTF8.GetBytes(body), headers, ct).ConfigureAwait(false))
            {
                await ExpectErrorAsync(response, status, code, message, label, ct).ConfigureAwait(false);
            }
            using (HttpResponseMessage list = await http.GetAsync(key + "?uploadId=" + uploadId, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)list.StatusCode, label + ": the upload is still open");
            }
        }

        private static async Task<HttpResponseMessage> PutTrailerAsync(HttpClient http, string url, byte[] body, string trailerName, string trailer, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url))
            {
                request.Headers.TryAddWithoutValidation("x-amz-content-sha256", SigV4.StreamingUnsignedPayloadTrailer);
                request.Headers.TryAddWithoutValidation("x-amz-decoded-content-length", body.Length.ToString(CultureInfo.InvariantCulture));
                request.Headers.TryAddWithoutValidation("x-amz-trailer", trailerName);
                request.Content = new ByteArrayContent(S3UploadModeCases.Frame(body, 8192, null, trailer));
                request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "aws-chunked");
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task WithBucketAsync(Func<HttpClient, string, Task> body, CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    await body(http, server.S3ServiceUrl + "/" + bucket).ConfigureAwait(false);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, byte[]? body, IDictionary<string, string>? headers, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (body != null) request.Content = new ByteArrayContent(body);
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers)
                    {
                        if (request.Headers.TryAddWithoutValidation(header.Key, header.Value)) continue;
                        if (request.Content == null) request.Content = new ByteArrayContent(Array.Empty<byte>());
                        request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }

                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectErrorAsync(HttpClient http, HttpMethod method, string url, IDictionary<string, string> headers, int status, string code, string? message, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, null, headers, ct).ConfigureAwait(false))
            {
                await ExpectErrorAsync(response, status, code, message, label, ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectErrorAsync(HttpClient http, HttpMethod method, string url, byte[] body, IDictionary<string, string> headers, int status, string code, string? message, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, body, headers, ct).ConfigureAwait(false))
            {
                await ExpectErrorAsync(response, status, code, message, label, ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectErrorAsync(HttpResponseMessage response, int status, string code, string? message, string label, CancellationToken ct)
        {
            string xml = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Check.Equal(status, (int)response.StatusCode, label + ": status: " + xml);
            Check.True(xml.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": " + code + ": " + xml);
            if (message != null) Check.True(xml.Contains("<Message>" + message + "</Message>", StringComparison.Ordinal), label + ": message: " + xml);
        }

        private static string? Child(XElement element, string localName)
        {
            return element.Elements().FirstOrDefault(e => e.Name.LocalName == localName)?.Value;
        }

        private static string? HeaderOf(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            if (response.Content != null && response.Content.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            return null;
        }

        private static Dictionary<string, string> Headers(params string[] pairs)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) headers[pairs[i]] = pairs[i + 1];
            return headers;
        }

        private static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken ct)
        {
            using (MemoryStream copy = new MemoryStream())
            {
                await stream.CopyToAsync(copy, ct).ConfigureAwait(false);
                return copy.ToArray();
            }
        }

        private static T Expect<T>(Action action, string label) where T : Exception
        {
            try
            {
                action();
            }
            catch (T ex)
            {
                return ex;
            }

            throw new Exception("Assertion failed: " + label + " did not throw " + typeof(T).Name);
        }

        #endregion
    }
}
