namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Exceptions;
    using PepperX.Core.S3;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// Chunk and trailer signature verification (S19 in <c>S3_IMPROVEMENTS_PLAN.md</c>). <see cref="BuildCore"/> checks
    /// <see cref="SigV4ChunkVerifier"/> and <see cref="AwsChunkedStream"/> without a server (part of
    /// <see cref="S3CoreSuite"/>): Amazon's published chunk signature example, bodies signed by the independent
    /// <see cref="S3RawSigner"/>, and every way to tamper with one. <see cref="Build"/> runs a node with
    /// <c>S3.AllowAnonymous</c> false (part of <see cref="S3ProtocolSuite"/>, so Durable and Memory): a tampered chunk,
    /// chunk signature, trailer, or trailer signature is <c>403 SignatureDoesNotMatch</c>, a truncated body
    /// <c>400 IncompleteBody</c>, and each stores nothing; AWSSDK.S3 in both signed streaming modes round-trips.
    /// </summary>
    public static class S3ChunkSignatureCases
    {
        #region Private-Members

        private const string CoreSuiteId = "S3Core";
        private const string SuiteId = "S3Protocol";
        private const string AccessKey = "chunksig-access";
        private const string SecretKey = "chunksig-secret-key";
        private const string Region = "us-west-1";
        private const string ExampleSecret = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";

        #endregion

        #region Public-Methods

        /// <summary>
        /// The cases without a server, for <see cref="S3CoreSuite"/>.
        /// </summary>
        /// <returns>Test cases.</returns>
        public static List<TestCaseDescriptor> BuildCore()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(CoreSuiteId, "ChunkSignatureVector", "SigV4ChunkVerifier reproduces Amazon's published STREAMING-AWS4-HMAC-SHA256-PAYLOAD example (seed, two data chunks, terminal chunk), and AwsChunkedStream decodes and verifies it", ct => VectorAsync(ct)),
                new TestCaseDescriptor(CoreSuiteId, "ChunkSignatureTampering", "With a SignatureVerifier, AwsChunkedStream accepts correctly signed bodies (whole and one byte at a time) and refuses with AwsChunkedSignatureException a changed data byte, a forged or missing chunk signature, a forged terminal chunk, a changed or added trailer field, a changed or missing trailer signature, and a trailer on the untrailered mode, before the read that returns 0", ct => TamperingAsync(ct)),
                new TestCaseDescriptor(CoreSuiteId, "ChunkSignatureSetting", "S3.VerifyChunkSignatures defaults to true and PEPPERX_S3_VERIFY_CHUNK_SIGNATURES overrides it; SigV4ChunkVerifier.ForRequest applies only to the two signed streaming modes", _ => SettingAsync())
            };
        }

        /// <summary>
        /// The cases against a node, for <see cref="S3ProtocolSuite"/>.
        /// </summary>
        /// <returns>Test cases.</returns>
        public static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "ChunkSignaturesAuthenticated", "S19: with S3.AllowAnonymous false, signed streaming PutObject and UploadPart have every chunk and the trailer verified; a flipped data byte, a forged chunk or terminal chunk signature, a missing chunk signature, a changed trailer value, and a changed or missing trailer signature are 403 SignatureDoesNotMatch, a truncated body 400 IncompleteBody, and none stores anything or changes an existing object", ct => AuthenticatedAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChunkSignaturesSdk", "S19: with S3.AllowAnonymous false, AWSSDK.S3 at its defaults (STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER) and with checksums off (STREAMING-AWS4-HMAC-SHA256-PAYLOAD) has PutObject and UploadPart verified chunk by chunk and stores byte-identical objects", ct => SdkAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChunkSignaturesDocuments", "S19: with S3.AllowAnonymous false, the chunk signatures of a signed streaming document body are verified before the operation runs, for every document-body operation: PutObjectTagging, PutBucketTagging, DeleteObjects, PutBucketAcl, PutObjectAcl, PutBucketOwnershipControls, PutBucketLifecycleConfiguration, PutBucketVersioning, CompleteMultipartUpload, and CreateBucket with a flipped byte in a chunk are 403 SignatureDoesNotMatch and change nothing, and signed correctly they run", ct => DocumentsAsync(ct)),
                new TestCaseDescriptor(SuiteId, "SignedPayloadOverArrayLimit", "S26 finding: with S3.AllowAnonymous false, a Signature Version 4 PutObject whose payload hash is signed (x-amz-content-sha256 a hex digest) and whose Content-Length is over the largest .NET array (3 GiB) is 400 EntityTooLarge with ProposedSize and MaxSizeAllowed, not a silent 500, and stores nothing; UNSIGNED-PAYLOAD at the same declared size is not refused for its size", ct => SignedPayloadOverArrayLimitAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChunkSignaturesSettingOff", "S19: with S3.VerifyChunkSignatures false only the seed signature is checked, so a forged chunk signature is stored as before", ct => SettingOffAsync(ct))
            };
        }

        /// <summary>
        /// AWSSDK.S3 PutObject (small and multi-chunk) and a two-part multipart upload against a node with
        /// authentication on, at the SDK's defaults and with request checksums off, each read back byte for byte; checks
        /// that the SDK sent both signed streaming modes.
        /// </summary>
        /// <param name="url">The node's S3 endpoint.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task SdkSignedModesAsync(string url, string accessKey, string secretKey, CancellationToken ct)
        {
            foreach (bool checksums in new bool[] { true, false })
            {
                ModeRecorder recorder = new ModeRecorder();
                AmazonS3Config config = new AmazonS3Config
                {
                    ServiceURL = url,
                    ForcePathStyle = true,
                    UseHttp = true,
                    AuthenticationRegion = Region,
                    MaxErrorRetry = 0,
                    HttpClientFactory = recorder
                };
                if (!checksums) config.RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED;
                using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config))
                {
                    await S3UploadModeCases.SdkRoundTripAsync(s3, DbTest.NewContainerName(), ct).ConfigureAwait(false);
                }

                string expected = checksums ? SigV4.StreamingPayloadTrailer : SigV4.StreamingPayload;
                Check.True(recorder.Modes.Contains(expected), "AWSSDK.S3 " + (checksums ? "at its defaults" : "with checksums off") + " sent " + expected + "; sent " + String.Join(", ", recorder.Modes.Distinct()));
            }
        }

        #endregion

        #region Core-Cases

        private static async Task VectorAsync(CancellationToken ct)
        {
            // Amazon S3 API Reference, "Signature calculations for the Authorization header: Transferring payload in
            // multiple chunks": 66560 bytes of 'a' sent as a 65536-byte chunk, a 1024-byte chunk, and the terminal chunk.
            byte[] key = SigV4.SigningKey(ExampleSecret, "20130524", "us-east-1", "s3");
            string amzDate = "20130524T000000Z";
            string scope = "20130524/us-east-1/s3/aws4_request";
            string seed = "4f232c4386841ef735655705268965c44a0e4690baa4adea153f7db9fa80a0a9";
            string[] expected =
            {
                "ad80c730a21e5b8d04586a2213dd63b9a0e99e0e2307b0ade35a65485a288648",
                "0055627c9e194cb4542bae2aa5492e3c1575bbb81b612b7d234b86a503ef5497",
                "b6c6ea8a5354eaf15b3cb7646744f4275b71ea724fed81ceb9323e279d449df9"
            };
            byte[][] chunks = { Enumerable.Repeat((byte)'a', 65536).ToArray(), Enumerable.Repeat((byte)'a', 1024).ToArray(), Array.Empty<byte>() };

            string previous = seed;
            for (int i = 0; i < chunks.Length; i++)
            {
                string computed = SigV4ChunkVerifier.ComputeChunkSignature(key, amzDate, scope, previous, SHA256.HashData(chunks[i]));
                Check.Equal(expected[i], computed, "chunk " + (i + 1) + " signature");
                previous = computed;
            }

            using (MemoryStream framed = new MemoryStream())
            {
                for (int i = 0; i < chunks.Length; i++)
                {
                    Ascii(framed, chunks[i].Length.ToString("x", CultureInfo.InvariantCulture) + ";chunk-signature=" + expected[i] + "\r\n");
                    framed.Write(chunks[i], 0, chunks[i].Length);
                    Ascii(framed, "\r\n");
                }

                SigV4ChunkVerifier verifier = new SigV4ChunkVerifier(key, amzDate, scope, seed, false);
                using (AwsChunkedStream decoder = new AwsChunkedStream(new MemoryStream(framed.ToArray(), false), 66560) { SignatureVerifier = verifier })
                {
                    byte[] decoded = await ReadAllAsync(decoder, 8192, ct).ConfigureAwait(false);
                    Check.Equal(66560, decoded.Length, "decoded length");
                    Check.True(decoder.IsComplete, "complete");
                    Check.Equal(3L, verifier.ChunksVerified, "three chunks verified");
                    Check.Equal(expected[2], verifier.PreviousSignature, "the chain ends at the terminal chunk");
                }

                byte[] wrongSeed = framed.ToArray();
                SigV4ChunkVerifier other = new SigV4ChunkVerifier(key, amzDate, scope, new string('0', 64), false);
                await ExpectRefusedAsync(wrongSeed, other, 66560, "another seed signature", ct).ConfigureAwait(false);
            }
        }

        private static async Task TamperingAsync(CancellationToken ct)
        {
            DateTime now = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
            string amzDate = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string scope = amzDate.Substring(0, 8) + "/" + Region + "/s3/aws4_request";
            byte[] key = SigV4.SigningKey(SecretKey, amzDate.Substring(0, 8), Region, "s3");
            string seed = new string('5', 64);
            List<byte[]> chunks = new List<byte[]> { RandomNumberGenerator.GetBytes(1000), RandomNumberGenerator.GetBytes(1000), RandomNumberGenerator.GetBytes(321) };
            byte[] payload = chunks.SelectMany(c => c).ToArray();
            string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, payload);
            string otherCrc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, Encoding.ASCII.GetBytes("other"));

            byte[] signedBody = S3RawSigner.SignedChunkedBody(chunks, seed, SecretKey, Region, now, -1);
            byte[] trailerBody = S3RawSigner.SignedChunkedTrailerBody(chunks, seed, SecretKey, Region, now, new List<string> { "x-amz-checksum-crc32:" + crc });
            Func<bool, SigV4ChunkVerifier> verifier = trailer => new SigV4ChunkVerifier(key, amzDate, scope, seed, trailer);

            // Correct bodies, read whole and one byte at a time.
            foreach (int readSize in new int[] { 65536, 1 })
            {
                using (AwsChunkedStream decoder = new AwsChunkedStream(new MemoryStream(signedBody, false), payload.Length) { SignatureVerifier = verifier(false) })
                {
                    Check.True((await ReadAllAsync(decoder, readSize, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(payload), "signed body, reads of " + readSize);
                }

                using (AwsChunkedStream decoder = new AwsChunkedStream(new MemoryStream(trailerBody, false), payload.Length) { SignatureVerifier = verifier(true) })
                {
                    Check.True((await ReadAllAsync(decoder, readSize, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(payload), "signed trailer body, reads of " + readSize);
                    Check.Equal(crc, decoder.Trailers["x-amz-checksum-crc32"], "trailer read");
                }
            }

            // Every chunk: a flipped data byte, a forged signature, a missing signature.
            for (int i = 0; i <= chunks.Count; i++)
            {
                if (i < chunks.Count)
                {
                    await ExpectRefusedAsync(FlipDataByte(signedBody, i), verifier(false), payload.Length, "a flipped byte in chunk " + i, ct).ConfigureAwait(false);
                    await ExpectRefusedAsync(FlipDataByte(trailerBody, i), verifier(true), payload.Length, "a flipped byte in chunk " + i + " (trailer mode)", ct).ConfigureAwait(false);
                }

                await ExpectRefusedAsync(ForgeSignature(signedBody, i), verifier(false), payload.Length, "a forged signature on chunk " + i + (i == chunks.Count ? " (terminal)" : ""), ct).ConfigureAwait(false);
                await ExpectRefusedAsync(ForgeSignature(trailerBody, i), verifier(true), payload.Length, "a forged signature on chunk " + i + " (trailer mode)", ct).ConfigureAwait(false);
                await ExpectRefusedAsync(StripSignature(signedBody, i), verifier(false), payload.Length, "no signature on chunk " + i, ct).ConfigureAwait(false);
            }

            // A forged signature by S3RawSigner's own tamper option, and a refusal before the next chunk is read.
            byte[] forgedMiddle = S3RawSigner.SignedChunkedBody(chunks, seed, SecretKey, Region, now, 1);
            using (AwsChunkedStream decoder = new AwsChunkedStream(new MemoryStream(forgedMiddle, false), payload.Length) { SignatureVerifier = verifier(false) })
            {
                Exception? caught = await CatchAsync(() => ReadAllAsync(decoder, 65536, ct)).ConfigureAwait(false);
                Check.True(caught is AwsChunkedSignatureException, "forged middle chunk: " + caught);
                Check.Equal(2000L, decoder.DecodedLength, "refused at the end of the forged chunk, before the next one is read");
                Check.False(decoder.IsComplete, "not complete");
                Exception? again = await CatchAsync(() => ReadAllAsync(decoder, 65536, ct)).ConfigureAwait(false);
                Check.True(again is AwsChunkedSignatureException, "a later read throws again: " + again);
            }

            // DrainOnSignatureFailure reads the rest of the body (up to its limit) before throwing, so a client gets the error.
            foreach (long limit in new long[] { 1 << 20, 10 })
            {
                using (MemoryStream source = new MemoryStream(forgedMiddle, false))
                using (AwsChunkedStream decoder = new AwsChunkedStream(source, payload.Length) { SignatureVerifier = verifier(false), DrainOnSignatureFailure = limit })
                {
                    Exception? caught = await CatchAsync(() => ReadAllAsync(decoder, 65536, ct)).ConfigureAwait(false);
                    Check.True(caught is AwsChunkedSignatureException, "drain " + limit + ": refused");
                    int failedAt = Chunks(forgedMiddle)[2].Header;
                    // S31.3: the decoder reads up to ReadAheadBytes of the source ahead of where it refuses the body.
                    long least = Math.Min(forgedMiddle.Length, failedAt + limit);
                    long most = Math.Min(forgedMiddle.Length, failedAt + limit + AwsChunkedStream.ReadAheadBytes);
                    Check.True(source.Position >= least && source.Position <= most, "drain " + limit + ": the rest of the body read, up to the limit (and the read-ahead): " + source.Position + " in " + least + " to " + most);
                }
            }

            // The trailer: its value changed, its signature changed or missing, a field added, a second signature.
            string text = Encoding.Latin1.GetString(trailerBody);
            await ExpectRefusedAsync(Latin1(text.Replace("x-amz-checksum-crc32:" + crc, "x-amz-checksum-crc32:" + otherCrc, StringComparison.Ordinal)), verifier(true), payload.Length, "a changed trailer value", ct).ConfigureAwait(false);
            int sigAt = text.IndexOf("x-amz-trailer-signature:", StringComparison.Ordinal) + "x-amz-trailer-signature:".Length;
            char first = text[sigAt];
            await ExpectRefusedAsync(Latin1(text.Substring(0, sigAt) + (first == '0' ? '1' : '0') + text.Substring(sigAt + 1)), verifier(true), payload.Length, "a changed trailer signature", ct).ConfigureAwait(false);
            int lineStart = text.IndexOf("x-amz-trailer-signature:", StringComparison.Ordinal);
            await ExpectRefusedAsync(Latin1(text.Substring(0, lineStart) + "\r\n"), verifier(true), payload.Length, "no trailer signature", ct).ConfigureAwait(false);
            await ExpectRefusedAsync(Latin1(text.Substring(0, lineStart) + "x-amz-meta-added:1\r\n" + text.Substring(lineStart)), verifier(true), payload.Length, "a trailer field added", ct).ConfigureAwait(false);

            // STREAMING-AWS4-HMAC-SHA256-PAYLOAD signs no trailer, so a trailer (with or without a signature) is refused.
            await ExpectRefusedAsync(trailerBody, verifier(false), payload.Length, "a trailer on the untrailered mode", ct).ConfigureAwait(false);
            string untrailered = Encoding.Latin1.GetString(signedBody);
            await ExpectRefusedAsync(Latin1(untrailered.Substring(0, untrailered.Length - 2) + "x-amz-checksum-crc32:" + crc + "\r\n\r\n"), verifier(false), payload.Length, "an unsigned trailer on the untrailered mode", ct).ConfigureAwait(false);

            // The trailer mode requires its signature even with no trailer fields.
            byte[] noTrailer = S3RawSigner.SignedChunkedTrailerBody(chunks, seed, SecretKey, Region, now, new List<string>());
            using (AwsChunkedStream decoder = new AwsChunkedStream(new MemoryStream(noTrailer, false), payload.Length) { SignatureVerifier = verifier(true) })
            {
                Check.True((await ReadAllAsync(decoder, 4096, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(payload), "an empty trailer, signed");
            }

            // Without a verifier nothing is checked (S3.AllowAnonymous true, or S3.VerifyChunkSignatures false).
            using (AwsChunkedStream decoder = new AwsChunkedStream(new MemoryStream(forgedMiddle, false), payload.Length))
            {
                Check.True((await ReadAllAsync(decoder, 4096, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(payload), "no verifier: a forged signature is not checked");
            }
        }

        private static async Task SettingAsync()
        {
            Check.True(new S3Settings().VerifyChunkSignatures, "S3.VerifyChunkSignatures defaults to true");
            string? before = Environment.GetEnvironmentVariable("PEPPERX_S3_VERIFY_CHUNK_SIGNATURES");
            try
            {
                PepperXSettings settings = new PepperXSettings();
                Environment.SetEnvironmentVariable("PEPPERX_S3_VERIFY_CHUNK_SIGNATURES", "false");
                SettingsManager.ApplyEnvironmentOverrides(settings);
                Check.False(settings.S3.VerifyChunkSignatures, "false from the environment");
                Environment.SetEnvironmentVariable("PEPPERX_S3_VERIFY_CHUNK_SIGNATURES", "true");
                SettingsManager.ApplyEnvironmentOverrides(settings);
                Check.True(settings.S3.VerifyChunkSignatures, "true from the environment");
            }
            finally
            {
                Environment.SetEnvironmentVariable("PEPPERX_S3_VERIFY_CHUNK_SIGNATURES", before);
            }

            foreach (KeyValuePair<string, bool?> mode in new Dictionary<string, bool?>
            {
                { SigV4.StreamingPayload, false },
                { SigV4.StreamingPayloadTrailer, true },
                { SigV4.StreamingUnsignedPayloadTrailer, null },
                { SigV4.UnsignedPayload, null },
                { S3RawSigner.EmptySha256, null }
            })
            {
                SigV4Signature signature = new SigV4Signature { AccessKey = AccessKey, ScopeDate = "20261212", Region = Region, Service = "s3", Terminator = "aws4_request", Signature = new string('1', 64), AmzDate = "20261212T100000Z", PayloadHash = mode.Key };
                SigV4ChunkVerifier? verifier = SigV4ChunkVerifier.ForRequest(signature, SecretKey);
                if (mode.Value == null)
                {
                    Check.True(verifier == null, mode.Key + ": no chunk signatures to verify");
                }
                else
                {
                    Check.True(verifier != null, mode.Key + ": verified");
                    Check.Equal(mode.Value.Value, verifier!.SignsTrailer, mode.Key + ": trailer signed");
                }

                signature.IsPresigned = true;
                Check.True(SigV4ChunkVerifier.ForRequest(signature, SecretKey) == null, mode.Key + " presigned: none");
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }

        #endregion

        #region Server-Cases

        private static async Task AuthenticatedAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await StartAsync(true, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            using (AmazonS3Client s3 = S3UploadModeCases.DefaultClient(server.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string url = server.S3ServiceUrl!;
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);

                byte[] payload = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 17);
                byte[] small = RandomNumberGenerator.GetBytes(3000);

                // Correct bodies in both signed modes, a multi-chunk one large enough that the node streams it.
                using (HttpResponseMessage put = await PutSignedAsync(http, url, bucket, "signed.bin", null, payload, 65536, false, null, ct).ConfigureAwait(false))
                {
                    await ExpectStatusAsync(put, 200, "STREAMING-AWS4-HMAC-SHA256-PAYLOAD, every chunk signed correctly", ct).ConfigureAwait(false);
                }

                await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "signed.bin", payload, ct).ConfigureAwait(false);
                using (HttpResponseMessage put = await PutSignedAsync(http, url, bucket, "trailer.bin", null, payload, 65536, true, null, ct).ConfigureAwait(false))
                {
                    await ExpectStatusAsync(put, 200, "STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER, every chunk and the trailer signed correctly", ct).ConfigureAwait(false);
                }

                await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "trailer.bin", payload, ct).ConfigureAwait(false);

                // A flipped byte in a middle chunk of the large body: refused mid-stream with the error, not a reset.
                using (HttpResponseMessage put = await PutSignedAsync(http, url, bucket, "flipped-large", null, payload, 65536, false, b => FlipDataByte(b, 20), ct).ConfigureAwait(false))
                {
                    await S3UploadModeCases.ExpectErrorAsync(put, 403, "SignatureDoesNotMatch", "a flipped byte in chunk 20 of 49", ct).ConfigureAwait(false);
                }

                // Each tampering of a small body, in the mode it applies to.
                string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, small);
                string otherCrc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, Encoding.ASCII.GetBytes("other"));
                List<(string Label, bool Trailer, Func<byte[], byte[]> Tamper)> tamperings = new List<(string, bool, Func<byte[], byte[]>)>
                {
                    ("a flipped byte in the first chunk", false, b => FlipDataByte(b, 0)),
                    ("a flipped byte in the middle chunk (trailer mode)", true, b => FlipDataByte(b, 1)),
                    ("a forged middle chunk signature", false, b => ForgeSignature(b, 1)),
                    ("a forged terminal chunk signature", false, b => ForgeSignature(b, 3)),
                    ("a forged terminal chunk signature (trailer mode)", true, b => ForgeSignature(b, 3)),
                    ("a missing chunk signature", false, b => StripSignature(b, 0)),
                    ("a changed trailer value", true, b => Latin1(Encoding.Latin1.GetString(b).Replace("x-amz-checksum-crc32:" + crc, "x-amz-checksum-crc32:" + otherCrc, StringComparison.Ordinal))),
                    ("a changed trailer signature", true, b => ChangeTrailerSignature(b)),
                    ("a missing trailer signature", true, b => RemoveTrailerSignature(b)),
                    ("a trailer on STREAMING-AWS4-HMAC-SHA256-PAYLOAD", false, b => AddUnsignedTrailer(b, "x-amz-meta-added:1"))
                };

                foreach ((string label, bool trailer, Func<byte[], byte[]> tamper) in tamperings)
                {
                    using (HttpResponseMessage put = await PutSignedAsync(http, url, bucket, "tampered", null, small, 1024, trailer, tamper, ct).ConfigureAwait(false))
                    {
                        await S3UploadModeCases.ExpectErrorAsync(put, 403, "SignatureDoesNotMatch", label, ct).ConfigureAwait(false);
                    }
                }

                // A body cut before its terminal chunk.
                using (HttpResponseMessage put = await PutSignedAsync(http, url, bucket, "tampered", null, small, 1024, true, b => Truncate(b), ct).ConfigureAwait(false))
                {
                    await S3UploadModeCases.ExpectErrorAsync(put, 400, "IncompleteBody", "a body cut before its terminal chunk", ct).ConfigureAwait(false);
                }

                await ExpectMissingAsync(s3, bucket, "tampered", ct).ConfigureAwait(false);
                await ExpectMissingAsync(s3, bucket, "flipped-large", ct).ConfigureAwait(false);

                // A refused overwrite leaves the object as it was.
                using (HttpResponseMessage put = await PutSignedAsync(http, url, bucket, "signed.bin", null, small, 1024, true, b => FlipDataByte(b, 2), ct).ConfigureAwait(false))
                {
                    await S3UploadModeCases.ExpectErrorAsync(put, 403, "SignatureDoesNotMatch", "a tampered overwrite", ct).ConfigureAwait(false);
                }

                await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "signed.bin", payload, ct).ConfigureAwait(false);

                // UploadPart: a tampered part is refused and not recorded; the same part signed correctly completes.
                InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp.bin" }, ct).ConfigureAwait(false);
                string query = "partNumber=1&uploadId=" + Uri.EscapeDataString(init.UploadId);
                using (HttpResponseMessage part = await PutSignedAsync(http, url, bucket, "mp.bin", query, payload, 65536, true, b => FlipDataByte(b, 30), ct).ConfigureAwait(false))
                {
                    await S3UploadModeCases.ExpectErrorAsync(part, 403, "SignatureDoesNotMatch", "UploadPart with a flipped byte", ct).ConfigureAwait(false);
                }

                ListPartsResponse parts = await s3.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "mp.bin", UploadId = init.UploadId }, ct).ConfigureAwait(false);
                Check.Equal(0, parts.Parts?.Count ?? 0, "the refused part was not recorded");

                string etag;
                using (HttpResponseMessage part = await PutSignedAsync(http, url, bucket, "mp.bin", query, payload, 65536, true, null, ct).ConfigureAwait(false))
                {
                    await ExpectStatusAsync(part, 200, "UploadPart signed correctly", ct).ConfigureAwait(false);
                    etag = part.Headers.ETag?.Tag ?? String.Empty;
                }

                CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = "mp.bin", UploadId = init.UploadId };
                complete.AddPartETags(new List<PartETag> { new PartETag(1, etag) });
                await s3.CompleteMultipartUploadAsync(complete, ct).ConfigureAwait(false);
                await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "mp.bin", payload, ct).ConfigureAwait(false);

                foreach (string key in new string[] { "signed.bin", "trailer.bin", "mp.bin" })
                {
                    await s3.DeleteObjectAsync(bucket, key, ct).ConfigureAwait(false);
                }

                await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
            }
        }

        private static async Task DocumentsAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await StartAsync(true, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            using (AmazonS3Client s3 = S3UploadModeCases.DefaultClient(server.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string url = server.S3ServiceUrl!;
                string bucket = DbTest.NewContainerName();
                string newBucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "doc.txt", ContentBody = "document" }, ct).ConfigureAwait(false);
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "keep.txt", ContentBody = "keep" }, ct).ConfigureAwait(false);

                string ownerAcl = "<AccessControlPolicy xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Owner><ID>pepperx</ID></Owner><AccessControlList><Grant><Grantee xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"CanonicalUser\"><ID>pepperx</ID></Grantee><Permission>FULL_CONTROL</Permission></Grant></AccessControlList></AccessControlPolicy>";
                string tagging = "<Tagging><TagSet><Tag><Key>signed</Key><Value>yes</Value></Tag></TagSet></Tagging>";
                string lifecycle = "<LifecycleConfiguration><Rule><ID>signed</ID><Filter><Prefix></Prefix></Filter><Status>Enabled</Status><NoncurrentVersionExpiration><NoncurrentDays>30</NoncurrentDays></NoncurrentVersionExpiration></Rule></LifecycleConfiguration>";
                string versioning = "<VersioningConfiguration xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Status>Enabled</Status></VersioningConfiguration>";
                string ownership = "<OwnershipControls xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Rule><ObjectOwnership>BucketOwnerEnforced</ObjectOwnership></Rule></OwnershipControls>";
                string delete = "<Delete><Object><Key>keep.txt</Key></Object><Quiet>true</Quiet></Delete>";
                string createBucket = "<CreateBucketConfiguration xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><LocationConstraint>" + Region + "</LocationConstraint></CreateBucketConfiguration>";

                // Each document with a flipped byte in its second chunk is refused before its operation runs.
                List<(string Label, HttpMethod Method, string Path, string? Query, string Body)> documents = new List<(string, HttpMethod, string, string?, string)>
                {
                    ("PutObjectTagging", HttpMethod.Put, bucket + "/doc.txt", "tagging", tagging),
                    ("PutBucketTagging", HttpMethod.Put, bucket, "tagging", tagging),
                    ("DeleteObjects", HttpMethod.Post, bucket, "delete", delete),
                    ("PutBucketAcl", HttpMethod.Put, bucket, "acl", ownerAcl),
                    ("PutObjectAcl", HttpMethod.Put, bucket + "/doc.txt", "acl", ownerAcl),
                    ("PutBucketOwnershipControls", HttpMethod.Put, bucket, "ownershipControls", ownership),
                    ("PutBucketLifecycleConfiguration", HttpMethod.Put, bucket, "lifecycle", lifecycle),
                    ("PutBucketVersioning", HttpMethod.Put, bucket, "versioning", versioning),
                    ("CreateBucket", HttpMethod.Put, newBucket, null, createBucket)
                };

                foreach ((string label, HttpMethod method, string path, string? query, string body) in documents)
                {
                    using (HttpResponseMessage response = await SendSignedAsync(http, method, url, path, query, Encoding.UTF8.GetBytes(body), 64, false, b => FlipDataByte(b, 1), ct).ConfigureAwait(false))
                    {
                        await S3UploadModeCases.ExpectErrorAsync(response, 403, "SignatureDoesNotMatch", label + " with a flipped byte in chunk 2", ct).ConfigureAwait(false);
                    }
                }

                GetObjectTaggingResponse objectTags = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "doc.txt" }, ct).ConfigureAwait(false);
                Check.Equal(0, objectTags.Tagging?.Count ?? 0, "a refused PutObjectTagging set no tags");
                AmazonS3Exception? noTags = await CatchAsync(() => s3.GetBucketTaggingAsync(new GetBucketTaggingRequest { BucketName = bucket }, ct)).ConfigureAwait(false) as AmazonS3Exception;
                Check.Equal("NoSuchTagSet", noTags?.ErrorCode, "a refused PutBucketTagging set no tags");
                ListObjectsV2Response kept = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "keep.txt" }, ct).ConfigureAwait(false);
                Check.Equal(1, kept.S3Objects?.Count ?? 0, "a refused DeleteObjects deleted nothing");
                GetBucketVersioningResponse unversioned = await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                Check.True(unversioned.VersioningConfig?.Status == null || unversioned.VersioningConfig.Status == VersionStatus.Off, "a refused PutBucketVersioning left versioning off, got " + unversioned.VersioningConfig?.Status);
                int rules = -1;
                Exception? noLifecycle = await CatchAsync(async () => rules = (await s3.GetLifecycleConfigurationAsync(new GetLifecycleConfigurationRequest { BucketName = bucket }, ct).ConfigureAwait(false)).Configuration?.Rules?.Count ?? 0).ConfigureAwait(false);
                Check.True(rules == 0 || (noLifecycle as AmazonS3Exception)?.ErrorCode == "NoSuchLifecycleConfiguration", "a refused lifecycle PUT stored no rule (rules " + rules + ", " + noLifecycle?.Message + ")");
                Check.False(await BucketExistsAsync(s3, newBucket, ct).ConfigureAwait(false), "a refused CreateBucket created nothing");

                // CompleteMultipartUpload: a tampered body is refused and the upload stays open.
                byte[] part = RandomNumberGenerator.GetBytes(4096);
                InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp.bin" }, ct).ConfigureAwait(false);
                UploadPartResponse uploaded = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp.bin", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(part) }, ct).ConfigureAwait(false);
                string complete = "<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>" + uploaded.ETag + "</ETag></Part></CompleteMultipartUpload>";
                string completeQuery = "uploadId=" + Uri.EscapeDataString(init.UploadId);
                using (HttpResponseMessage response = await SendSignedAsync(http, HttpMethod.Post, url, bucket + "/mp.bin", completeQuery, Encoding.UTF8.GetBytes(complete), 64, true, b => FlipDataByte(b, 1), ct).ConfigureAwait(false))
                {
                    await S3UploadModeCases.ExpectErrorAsync(response, 403, "SignatureDoesNotMatch", "CompleteMultipartUpload with a flipped byte (trailer mode)", ct).ConfigureAwait(false);
                }

                await ExpectMissingAsync(s3, bucket, "mp.bin", ct).ConfigureAwait(false);

                // Signed correctly, each operation runs.
                List<(string Label, HttpMethod Method, string Path, string? Query, string Body, bool Trailer)> signed = new List<(string, HttpMethod, string, string?, string, bool)>
                {
                    ("PutObjectTagging", HttpMethod.Put, bucket + "/doc.txt", "tagging", tagging, false),
                    ("PutBucketTagging", HttpMethod.Put, bucket, "tagging", tagging, true),
                    ("PutBucketAcl", HttpMethod.Put, bucket, "acl", ownerAcl, false),
                    ("PutObjectAcl", HttpMethod.Put, bucket + "/doc.txt", "acl", ownerAcl, false),
                    ("PutBucketOwnershipControls", HttpMethod.Put, bucket, "ownershipControls", ownership, false),
                    ("CompleteMultipartUpload", HttpMethod.Post, bucket + "/mp.bin", completeQuery, complete, true),
                    ("DeleteObjects", HttpMethod.Post, bucket, "delete", delete, false),
                    ("CreateBucket", HttpMethod.Put, newBucket, null, createBucket, false)
                };

                foreach ((string label, HttpMethod method, string path, string? query, string body, bool trailer) in signed)
                {
                    using (HttpResponseMessage response = await SendSignedAsync(http, method, url, path, query, Encoding.UTF8.GetBytes(body), 64, trailer, null, ct).ConfigureAwait(false))
                    {
                        string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.True((int)response.StatusCode >= 200 && (int)response.StatusCode < 300, label + " signed correctly: status " + (int)response.StatusCode + ", body " + text);
                    }
                }

                objectTags = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "doc.txt" }, ct).ConfigureAwait(false);
                Check.True(objectTags.Tagging?.Count == 1 && objectTags.Tagging[0].Key == "signed", "PutObjectTagging stored the signed tag");
                GetBucketTaggingResponse bucketTags = await s3.GetBucketTaggingAsync(new GetBucketTaggingRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                Check.True(bucketTags.TagSet?.Count == 1 && bucketTags.TagSet[0].Key == "signed", "PutBucketTagging stored the signed tag");
                kept = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "keep.txt" }, ct).ConfigureAwait(false);
                Check.Equal(0, kept.S3Objects?.Count ?? 0, "DeleteObjects deleted keep.txt");
                await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "mp.bin", part, ct).ConfigureAwait(false);
                Check.True(await BucketExistsAsync(s3, newBucket, ct).ConfigureAwait(false), "CreateBucket created the bucket");

                await s3.DeleteBucketAsync(newBucket, ct).ConfigureAwait(false);
                foreach (string key in new string[] { "doc.txt", "mp.bin" }) await s3.DeleteObjectAsync(bucket, key, ct).ConfigureAwait(false);
                await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
            }
        }

        private static async Task SignedPayloadOverArrayLimitAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await StartAsync(true, ct).ConfigureAwait(false))
            using (AmazonS3Client s3 = S3UploadModeCases.DefaultClient(server.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                Uri endpoint = new Uri(server.S3ServiceUrl!);
                long declared = 3L * 1024 * 1024 * 1024;

                // The client declares 3 GiB, sends a little, and closes its side: the node answers from the headers alone.
                string signed = await RawPutAsync(endpoint, bucket, "big.bin", declared, new string('a', 64), ct).ConfigureAwait(false);
                Check.True(signed.StartsWith("HTTP/1.1 400", StringComparison.Ordinal), "signed payload over the array limit: 400, got " + FirstLine(signed));
                Check.True(signed.Contains("<Code>EntityTooLarge</Code>", StringComparison.Ordinal), "EntityTooLarge, got " + signed);
                Check.True(signed.Contains("<ProposedSize>" + declared + "</ProposedSize>", StringComparison.Ordinal), "ProposedSize is the declared length");
                Check.True(signed.Contains("<MaxSizeAllowed>" + Array.MaxLength + "</MaxSizeAllowed>", StringComparison.Ordinal), "MaxSizeAllowed is the array limit");

                // UNSIGNED-PAYLOAD at the same size passes this check (the forged signature is what refuses it).
                string unsigned = await RawPutAsync(endpoint, bucket, "big.bin", declared, "UNSIGNED-PAYLOAD", ct).ConfigureAwait(false);
                Check.False(unsigned.Contains("<Code>EntityTooLarge</Code>", StringComparison.Ordinal), "UNSIGNED-PAYLOAD is not refused for its size, got " + FirstLine(unsigned));
                Check.True(unsigned.StartsWith("HTTP/1.1 403", StringComparison.Ordinal), "UNSIGNED-PAYLOAD with a forged signature: 403, got " + FirstLine(unsigned));

                await ExpectMissingAsync(s3, bucket, "big.bin", ct).ConfigureAwait(false);
                await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
            }
        }

        private static async Task<string> RawPutAsync(Uri endpoint, string bucket, string key, long contentLength, string contentSha256, CancellationToken ct)
        {
            string date = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string head = "PUT /" + bucket + "/" + key + " HTTP/1.1\r\n"
                + "Host: " + endpoint.Authority + "\r\n"
                + "x-amz-date: " + date + "\r\n"
                + "x-amz-content-sha256: " + contentSha256 + "\r\n"
                + "Authorization: AWS4-HMAC-SHA256 Credential=" + AccessKey + "/" + date.Substring(0, 8) + "/" + Region + "/s3/aws4_request, SignedHeaders=host;x-amz-content-sha256;x-amz-date, Signature=" + new string('0', 64) + "\r\n"
                + "Content-Length: " + contentLength.ToString(CultureInfo.InvariantCulture) + "\r\n"
                + "Connection: close\r\n\r\n";
            using (System.Net.Sockets.TcpClient tcp = new System.Net.Sockets.TcpClient())
            {
                await tcp.ConnectAsync(endpoint.Host, endpoint.Port, ct).ConfigureAwait(false);
                using (System.Net.Sockets.NetworkStream stream = tcp.GetStream())
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
                    await stream.WriteAsync(new byte[4096], ct).ConfigureAwait(false);
                    tcp.Client.Shutdown(System.Net.Sockets.SocketShutdown.Send);
                    using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    using (MemoryStream response = new MemoryStream())
                    {
                        limit.CancelAfter(TimeSpan.FromSeconds(30));
                        try
                        {
                            await stream.CopyToAsync(response, limit.Token).ConfigureAwait(false);
                        }
                        catch (IOException)
                        {
                            // The node may reset after answering; what arrived is the answer.
                        }

                        return Encoding.UTF8.GetString(response.ToArray());
                    }
                }
            }
        }

        private static string FirstLine(string text)
        {
            int end = text.IndexOf('\r');
            return end < 0 ? text : text.Substring(0, end);
        }

        private static async Task<bool> BucketExistsAsync(AmazonS3Client s3, string bucket, CancellationToken ct)
        {
            ListBucketsResponse buckets = await s3.ListBucketsAsync(new ListBucketsRequest(), ct).ConfigureAwait(false);
            return buckets.Buckets?.Any(b => b.BucketName == bucket) == true;
        }

        private static async Task SdkAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await StartAsync(true, ct).ConfigureAwait(false))
            {
                await SdkSignedModesAsync(server.S3ServiceUrl!, AccessKey, SecretKey, ct).ConfigureAwait(false);
            }
        }

        private static async Task SettingOffAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            using (AmazonS3Client s3 = S3UploadModeCases.DefaultClient(server.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                byte[] small = RandomNumberGenerator.GetBytes(3000);
                using (HttpResponseMessage put = await PutSignedAsync(http, server.S3ServiceUrl!, bucket, "forged", null, small, 1024, false, b => ForgeSignature(b, 1), ct).ConfigureAwait(false))
                {
                    await ExpectStatusAsync(put, 200, "a forged chunk signature with S3.VerifyChunkSignatures false", ct).ConfigureAwait(false);
                }

                await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "forged", small, ct).ConfigureAwait(false);

                // The seed signature is still checked.
                using (HttpResponseMessage put = await PutSignedAsync(http, server.S3ServiceUrl!, bucket, "seed", null, small, 1024, false, null, ct, "not-the-secret").ConfigureAwait(false))
                {
                    await S3UploadModeCases.ExpectErrorAsync(put, 403, "SignatureDoesNotMatch", "a seed signature made with another secret", ct).ConfigureAwait(false);
                }

                await s3.DeleteObjectAsync(bucket, "forged", ct).ConfigureAwait(false);
                await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
            }
        }

        #endregion

        #region Helpers

        private static async Task<RestTestServer> StartAsync(bool verify, CancellationToken ct)
        {
            return await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
                s.S3.MultipartMinPartBytes = 0;
                s.S3.VerifyChunkSignatures = verify;
            }, ct).ConfigureAwait(false);
        }

        private static Task<HttpResponseMessage> PutSignedAsync(HttpClient http, string url, string bucket, string key, string? query, byte[] payload, int chunkSize, bool trailer, Func<byte[], byte[]>? tamper, CancellationToken ct, string? signingSecret = null)
        {
            return SendSignedAsync(http, HttpMethod.Put, url, bucket + "/" + key, query, payload, chunkSize, trailer, tamper, ct, signingSecret);
        }

        private static async Task<HttpResponseMessage> SendSignedAsync(HttpClient http, HttpMethod method, string url, string path, string? query, byte[] payload, int chunkSize, bool trailer, Func<byte[], byte[]>? tamper, CancellationToken ct, string? signingSecret = null)
        {
            Uri target = new Uri(url + "/" + path + (query != null ? "?" + query : ""));
            DateTime now = DateTime.UtcNow;
            Dictionary<string, string> extra = new Dictionary<string, string> { { "x-amz-decoded-content-length", payload.Length.ToString(CultureInfo.InvariantCulture) } };
            if (trailer) extra["x-amz-trailer"] = "x-amz-checksum-crc32";
            string secret = signingSecret ?? SecretKey;
            Dictionary<string, string> headers = S3RawSigner.SignHeaders(method.Method, target, trailer ? SigV4.StreamingPayloadTrailer : SigV4.StreamingPayload, extra, AccessKey, secret, Region, now);
            string seed = S3RawSigner.SignatureOf(headers["Authorization"]);
            List<byte[]> chunks = new List<byte[]>();
            for (int offset = 0; offset < payload.Length; offset += chunkSize)
            {
                chunks.Add(payload.AsSpan(offset, Math.Min(chunkSize, payload.Length - offset)).ToArray());
            }

            byte[] body = trailer
                ? S3RawSigner.SignedChunkedTrailerBody(chunks, seed, secret, Region, now, new List<string> { "x-amz-checksum-crc32:" + S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, payload) })
                : S3RawSigner.SignedChunkedBody(chunks, seed, secret, Region, now, -1);
            if (tamper != null) body = tamper(body);

            using (HttpRequestMessage request = new HttpRequestMessage(method, target))
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "aws-chunked");
                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectStatusAsync(HttpResponseMessage response, int status, string label, CancellationToken ct)
        {
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Check.Equal(status, (int)response.StatusCode, label + ": " + body);
        }

        private static async Task ExpectMissingAsync(AmazonS3Client s3, string bucket, string key, CancellationToken ct)
        {
            try
            {
                await s3.GetObjectMetadataAsync(bucket, key, ct).ConfigureAwait(false);
                throw new InvalidOperationException("a refused upload stored " + key);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(404, (int)ex.StatusCode, "nothing stored at " + key);
            }
        }

        private static async Task ExpectRefusedAsync(byte[] framed, SigV4ChunkVerifier verifier, long decodedLength, string label, CancellationToken ct)
        {
            using (AwsChunkedStream decoder = new AwsChunkedStream(new MemoryStream(framed, false), decodedLength) { SignatureVerifier = verifier })
            {
                Exception? caught = await CatchAsync(() => ReadAllAsync(decoder, 4096, ct)).ConfigureAwait(false);
                Check.True(caught is AwsChunkedSignatureException, label + ": AwsChunkedSignatureException, got " + (caught?.GetType().Name ?? "none") + " " + caught?.Message);
                Check.False(decoder.IsComplete, label + ": the end of the payload was never returned");
                Check.Equal(403, ((AwsChunkedSignatureException)caught!).StatusCode, label + ": 403");
            }
        }

        private static async Task<Exception?> CatchAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        private static async Task<byte[]> ReadAllAsync(AwsChunkedStream decoder, int readSize, CancellationToken ct)
        {
            using (MemoryStream output = new MemoryStream())
            {
                byte[] buffer = new byte[readSize];
                while (true)
                {
                    int read = await decoder.ReadAsync(buffer.AsMemory(0, readSize), ct).ConfigureAwait(false);
                    if (read == 0) return output.ToArray();
                    output.Write(buffer, 0, read);
                }
            }
        }

        /// <summary>
        /// The offsets of each chunk header line's start, its data's start, and its data's length.
        /// </summary>
        private static List<(int Header, int Data, int Length)> Chunks(byte[] framed)
        {
            List<(int, int, int)> found = new List<(int, int, int)>();
            int position = 0;
            while (position < framed.Length)
            {
                int end = IndexOfCrlf(framed, position);
                string line = Encoding.ASCII.GetString(framed, position, end - position);
                int semicolon = line.IndexOf(';');
                int size = Int32.Parse(semicolon >= 0 ? line.Substring(0, semicolon) : line, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
                found.Add((position, end + 2, size));
                if (size == 0) break;
                position = end + 2 + size + 2;
            }

            return found;
        }

        private static int IndexOfCrlf(byte[] data, int from)
        {
            for (int i = from; i + 1 < data.Length; i++)
            {
                if (data[i] == (byte)'\r' && data[i + 1] == (byte)'\n') return i;
            }

            throw new InvalidOperationException("no CRLF after " + from);
        }

        internal static byte[] FlipDataByte(byte[] framed, int chunk)
        {
            (int _, int data, int length) = Chunks(framed)[chunk];
            byte[] copy = (byte[])framed.Clone();
            copy[data + length / 2] ^= 0x01;
            return copy;
        }

        internal static byte[] ForgeSignature(byte[] framed, int chunk)
        {
            (int header, int data, int _) = Chunks(framed)[chunk];
            string text = Encoding.Latin1.GetString(framed);
            string line = text.Substring(header, data - 2 - header);
            int at = line.IndexOf("chunk-signature=", StringComparison.Ordinal) + "chunk-signature=".Length;
            char c = line[at];
            string forged = line.Substring(0, at) + (c == 'f' ? 'e' : 'f') + line.Substring(at + 1);
            return Latin1(text.Substring(0, header) + forged + text.Substring(data - 2));
        }

        internal static byte[] StripSignature(byte[] framed, int chunk)
        {
            (int header, int data, int _) = Chunks(framed)[chunk];
            string text = Encoding.Latin1.GetString(framed);
            string line = text.Substring(header, data - 2 - header);
            return Latin1(text.Substring(0, header) + line.Substring(0, line.IndexOf(';')) + text.Substring(data - 2));
        }

        internal static byte[] ChangeTrailerSignature(byte[] framed)
        {
            string text = Encoding.Latin1.GetString(framed);
            int at = text.IndexOf("x-amz-trailer-signature:", StringComparison.Ordinal) + "x-amz-trailer-signature:".Length;
            return Latin1(text.Substring(0, at) + (text[at] == '0' ? '1' : '0') + text.Substring(at + 1));
        }

        internal static byte[] RemoveTrailerSignature(byte[] framed)
        {
            string text = Encoding.Latin1.GetString(framed);
            return Latin1(text.Substring(0, text.IndexOf("x-amz-trailer-signature:", StringComparison.Ordinal)) + "\r\n");
        }

        internal static byte[] AddUnsignedTrailer(byte[] framed, string line)
        {
            string text = Encoding.Latin1.GetString(framed);
            return Latin1(text.Substring(0, text.Length - 2) + line + "\r\n\r\n");
        }

        internal static byte[] Truncate(byte[] framed)
        {
            (int header, int _, int _) = Chunks(framed)[^1];
            return framed.AsSpan(0, header).ToArray();
        }

        internal static byte[] Latin1(string text)
        {
            return Encoding.Latin1.GetBytes(text);
        }

        private static void Ascii(MemoryStream output, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            output.Write(bytes, 0, bytes.Length);
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// An AWS SDK HTTP client factory that records the <c>x-amz-content-sha256</c> of every request.
        /// </summary>
        internal sealed class ModeRecorder : HttpClientFactory
        {
            internal ConcurrentQueue<string> Modes { get; } = new ConcurrentQueue<string>();

            public override HttpClient CreateHttpClient(IClientConfig clientConfig)
            {
                return new HttpClient(new Recorder(Modes) { InnerHandler = new SocketsHttpHandler() }) { Timeout = TimeSpan.FromMinutes(2) };
            }

            public override bool UseSDKHttpClientCaching(IClientConfig clientConfig)
            {
                return false;
            }

            private sealed class Recorder : DelegatingHandler
            {
                private readonly ConcurrentQueue<string> _Modes;

                internal Recorder(ConcurrentQueue<string> modes)
                {
                    _Modes = modes;
                }

                protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                {
                    IEnumerable<string>? values;
                    if (request.Headers.TryGetValues("x-amz-content-sha256", out values)) foreach (string value in values) _Modes.Enqueue(value);
                    return base.SendAsync(request, cancellationToken);
                }
            }
        }

        #endregion
    }
}
