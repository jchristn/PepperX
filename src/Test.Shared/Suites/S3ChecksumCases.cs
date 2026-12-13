namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Exceptions;
    using PepperX.Core.S3;
    using PepperX.Core.Settings;
    using PepperX.Server.Api.S3;
    using Touchstone.Core;

    /// <summary>
    /// Flexible checksums on single-request uploads (S10 in <c>S3_IMPROVEMENTS_PLAN.md</c>): each of the five algorithms
    /// sent as an <c>x-amz-checksum-&lt;algorithm&gt;</c> header and as an <c>aws-chunked</c> trailer is verified as the
    /// body streams (a mismatch is <c>400 BadDigest</c> with Amazon S3's message and stores nothing), stored, returned by
    /// <c>PutObject</c>, and returned by <c>GetObject</c> and <c>HeadObject</c> with <c>x-amz-checksum-mode: ENABLED</c>
    /// for a whole-object read only; an upload with none gets CRC64NVME (D6, <c>S3.DefaultChecksumAlgorithm</c>);
    /// <c>CopyObject</c> keeps or recomputes; a structured value is verified but keeps none (D9); and AWSSDK.S3 at its
    /// defaults uploads and validates downloads. Part of <see cref="S3ProtocolSuite"/>, so it runs in Durable and Memory
    /// mode.
    /// </summary>
    public static class S3ChecksumCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string EnvelopeType = "application/vnd.pepperx.value+json";
        private const string AccessKey = "checksum-access";
        private const string SecretKey = "checksum-secret";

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
                new TestCaseDescriptor(SuiteId, "ChecksumCore", "S3PayloadChecksum and S3ChecksumStream: each algorithm from a header and a trailer, read whole and trickled; a mismatch is ChecksumMismatchException with Amazon S3's message at the end of the body; a malformed or missing value is InvalidChecksumException; S3FlexibleChecksum.FromRequest picks the header, the trailer, or the default and refuses conflicting requests; S3.DefaultChecksumAlgorithm and its environment override", ct => CoreAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChecksumHeader", "PutObject with x-amz-checksum-<algorithm> for each algorithm: the right value is stored and returned by PutObject, HeadObject, and GetObject with x-amz-checksum-mode ENABLED (not without it, not for a range); a wrong one is 400 BadDigest and leaves the object as it was; malformed, doubled, and conflicting requests are 400 InvalidRequest", ct => HeaderAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChecksumTrailer", "PutObject with each algorithm as an aws-chunked trailer (STREAMING-UNSIGNED-PAYLOAD-TRAILER): the right value is stored and returned; a wrong one is 400 BadDigest and a missing or malformed one 400 InvalidRequest, storing nothing", ct => TrailerAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChecksumDefault", "D6: PutObject without a checksum stores CRC64NVME (plain, aws-chunked, and empty bodies); REST reports it in the object's metadata; with S3.DefaultChecksumAlgorithm None nothing is computed", ct => DefaultAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChecksumCopy", "CopyObject keeps the source's full-object checksum, computes the one x-amz-checksum-algorithm names (a malformed name is 400 InvalidRequest), keeps the CRC64NVME a REST write stores (S10.6), and reports it in CopyObjectResult", ct => CopyAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChecksumStructured", "A structured PutObject with a checksum is verified against the envelope bytes (a wrong one is 400 BadDigest, nothing created) but keeps no checksum (D9)", ct => StructuredAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ChecksumSdk", "AWSSDK.S3 at its default checksum settings and with each ChecksumAlgorithm: PutObject returns the checksum, GetObject with ChecksumMode ENABLED returns and validates it, on an anonymous node and with S3.AllowAnonymous false", ct => SdkAsync(ct))
            };
        }

        #endregion

        #region Private-Methods

        private static async Task CoreAsync(CancellationToken ct)
        {
            byte[] body = RandomNumberGenerator.GetBytes(10000);
            foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
            {
                string name = S3ChecksumAlgorithm.Name(algorithm);
                string header = S3ChecksumAlgorithm.HeaderName(algorithm);
                string right = S3ChecksumAlgorithm.ComputeBase64(algorithm, body);
                string wrong = S3ChecksumAlgorithm.ComputeBase64(algorithm, new byte[] { 1, 2, 3 });

                foreach (int trickle in new int[] { 1, 7, 65536 })
                {
                    S3PayloadChecksum fromHeader = S3PayloadChecksum.FromHeader(algorithm, " " + right + " ");
                    Check.True(fromHeader.IsVerified && !fromHeader.IsTrailer, name + ": a header value is verified");
                    Check.Equal(header, fromHeader.ExpectedName, name + ": expected name");
                    byte[] copied = await DrainAsync(fromHeader.Wrap(new MemoryStream(body)), trickle, ct).ConfigureAwait(false);
                    Check.True(copied.AsSpan().SequenceEqual(body), name + ": passed through at " + trickle);
                    Check.Equal(right, fromHeader.Value, name + ": computed value at " + trickle);

                    S3PayloadChecksum mismatched = S3PayloadChecksum.FromHeader(algorithm, wrong);
                    string? completed = null;
                    Stream refusing = mismatched.Wrap(new MemoryStream(body), v => completed = v);
                    ChecksumMismatchException mismatch = await ExpectAsync<ChecksumMismatchException>(() => DrainAsync(refusing, trickle, ct), name + ": mismatch at " + trickle).ConfigureAwait(false);
                    Check.Equal("The " + name + " you specified did not match the calculated checksum.", mismatch.Message, name + ": Amazon S3's message");
                    Check.True(completed == null && mismatched.Value == null, name + ": nothing completed");
                    await ExpectAsync<ChecksumMismatchException>(() => Task.FromResult(refusing.Read(new byte[4], 0, 4)), name + ": a read after a refused end refuses again").ConfigureAwait(false);

                    // A trailer, read from the decoder when the body ends.
                    byte[] framed = S3UploadModeCases.Frame(body, 4096, null, header + ":" + right + "\r\n\r\n");
                    AwsChunkedStream decoder = new AwsChunkedStream(new MemoryStream(framed), body.Length);
                    S3PayloadChecksum fromTrailer = S3PayloadChecksum.FromTrailer(algorithm, decoder);
                    Check.True(fromTrailer.IsTrailer, name + ": trailer");
                    string? stamped = null;
                    copied = await DrainAsync(fromTrailer.Wrap(decoder, v => stamped = v), trickle, ct).ConfigureAwait(false);
                    Check.True(copied.AsSpan().SequenceEqual(body), name + ": trailer body at " + trickle);
                    Check.Equal(right, stamped, name + ": completed with the value at " + trickle);

                    byte[] wrongFramed = S3UploadModeCases.Frame(body, 4096, null, header + ":" + wrong + "\r\n\r\n");
                    AwsChunkedStream wrongDecoder = new AwsChunkedStream(new MemoryStream(wrongFramed), body.Length);
                    await ExpectAsync<ChecksumMismatchException>(() => DrainAsync(S3PayloadChecksum.FromTrailer(algorithm, wrongDecoder).Wrap(wrongDecoder), trickle, ct), name + ": wrong trailer at " + trickle).ConfigureAwait(false);
                }

                await ExpectAsync<InvalidChecksumException>(() => Task.FromResult(S3PayloadChecksum.FromHeader(algorithm, "not base64")), name + ": malformed header").ConfigureAwait(false);
                await ExpectAsync<InvalidChecksumException>(() => Task.FromResult(S3PayloadChecksum.FromHeader(algorithm, Convert.ToBase64String(new byte[S3ChecksumAlgorithm.DigestLength(algorithm) + 1]))), name + ": a digest one byte long").ConfigureAwait(false);

                byte[] missing = S3UploadModeCases.Frame(body, 4096, null, "x-amz-meta-other:1\r\n\r\n");
                AwsChunkedStream missingDecoder = new AwsChunkedStream(new MemoryStream(missing), body.Length);
                await ExpectAsync<InvalidChecksumException>(() => DrainAsync(S3PayloadChecksum.FromTrailer(algorithm, missingDecoder).Wrap(missingDecoder), 4096, ct), name + ": missing trailer").ConfigureAwait(false);
                byte[] malformed = S3UploadModeCases.Frame(body, 4096, null, header + ":AAAA\r\n\r\n");
                AwsChunkedStream malformedDecoder = new AwsChunkedStream(new MemoryStream(malformed), body.Length);
                await ExpectAsync<InvalidChecksumException>(() => DrainAsync(S3PayloadChecksum.FromTrailer(algorithm, malformedDecoder).Wrap(malformedDecoder), 4096, ct), name + ": malformed trailer").ConfigureAwait(false);

                S3PayloadChecksum computed = S3PayloadChecksum.Compute(algorithm);
                Check.False(computed.IsVerified, name + ": a computed checksum compares nothing");
                await DrainAsync(computed.Wrap(new MemoryStream(body)), 4096, ct).ConfigureAwait(false);
                Check.Equal(right, computed.Value, name + ": computed");
            }

            // The empty body: CRC64NVME of nothing is all zeros.
            S3PayloadChecksum empty = S3PayloadChecksum.Compute(S3ChecksumAlgorithmEnum.Crc64Nvme);
            await DrainAsync(empty.Wrap(new MemoryStream(Array.Empty<byte>())), 16, ct).ConfigureAwait(false);
            Check.Equal("AAAAAAAAAAA=", empty.Value, "CRC64NVME of an empty body");

            // S3FlexibleChecksum.FromRequest: which checksum a request carries.
            Stream plain = new MemoryStream(body);
            Check.True(S3FlexibleChecksum.FromRequest(new NameValueCollection(), plain, S3ChecksumAlgorithmEnum.None) == null, "none sent, no default: nothing");
            S3PayloadChecksum? byDefault = S3FlexibleChecksum.FromRequest(new NameValueCollection(), plain, S3ChecksumAlgorithmEnum.Crc64Nvme);
            Check.True(byDefault != null && byDefault.Algorithm == S3ChecksumAlgorithmEnum.Crc64Nvme && !byDefault.IsVerified, "none sent: the default, computed");
            string sha = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha256, body);
            S3PayloadChecksum? byHeader = S3FlexibleChecksum.FromRequest(Nvc("X-Amz-Checksum-SHA256", sha, "x-amz-sdk-checksum-algorithm", "sha256"), plain, S3ChecksumAlgorithmEnum.Crc64Nvme);
            Check.True(byHeader != null && byHeader.Algorithm == S3ChecksumAlgorithmEnum.Sha256 && byHeader.IsVerified, "a header, any case");
            AwsChunkedStream chunked = new AwsChunkedStream(new MemoryStream(S3UploadModeCases.Frame(body, 4096, null, null)), body.Length);
            S3PayloadChecksum? byTrailer = S3FlexibleChecksum.FromRequest(Nvc("x-amz-trailer", "x-amz-checksum-crc32c", "x-amz-sdk-checksum-algorithm", "CRC32C"), chunked, S3ChecksumAlgorithmEnum.Crc64Nvme);
            Check.True(byTrailer != null && byTrailer.Algorithm == S3ChecksumAlgorithmEnum.Crc32c && byTrailer.IsTrailer, "a trailer");
            Check.True(S3FlexibleChecksum.FromRequest(Nvc("x-amz-trailer", "x-amz-meta-other"), chunked, S3ChecksumAlgorithmEnum.None) == null, "a trailer that is not a checksum is ignored");

            await ExpectAsync<InvalidChecksumException>(() => Task.FromResult(S3FlexibleChecksum.FromRequest(Nvc("x-amz-checksum-sha256", sha, "x-amz-checksum-crc32", "AAAAAA=="), plain, S3ChecksumAlgorithmEnum.None)), "two headers").ConfigureAwait(false);
            await ExpectAsync<InvalidChecksumException>(() => Task.FromResult(S3FlexibleChecksum.FromRequest(Nvc("x-amz-checksum-sha256", sha, "x-amz-trailer", "x-amz-checksum-crc32"), chunked, S3ChecksumAlgorithmEnum.None)), "a header and a trailer").ConfigureAwait(false);
            await ExpectAsync<InvalidChecksumException>(() => Task.FromResult(S3FlexibleChecksum.FromRequest(Nvc("x-amz-checksum-sha256", sha, "x-amz-sdk-checksum-algorithm", "CRC32"), plain, S3ChecksumAlgorithmEnum.None)), "the SDK names another algorithm").ConfigureAwait(false);
            await ExpectAsync<InvalidChecksumException>(() => Task.FromResult(S3FlexibleChecksum.FromRequest(Nvc("x-amz-checksum-sha256", sha, "x-amz-sdk-checksum-algorithm", "MD5"), plain, S3ChecksumAlgorithmEnum.None)), "the SDK names no algorithm").ConfigureAwait(false);
            await ExpectAsync<InvalidChecksumException>(() => Task.FromResult(S3FlexibleChecksum.FromRequest(Nvc("x-amz-sdk-checksum-algorithm", "CRC32"), plain, S3ChecksumAlgorithmEnum.None)), "the SDK names an algorithm with no value").ConfigureAwait(false);
            await ExpectAsync<InvalidChecksumException>(() => Task.FromResult(S3FlexibleChecksum.FromRequest(Nvc("x-amz-trailer", "x-amz-checksum-crc32"), plain, S3ChecksumAlgorithmEnum.None)), "a trailer without aws-chunked").ConfigureAwait(false);
            await ExpectAsync<InvalidChecksumException>(() => Task.FromResult(S3FlexibleChecksum.FromRequest(Nvc("x-amz-checksum-crc32", "AAAA"), plain, S3ChecksumAlgorithmEnum.None)), "a malformed header").ConfigureAwait(false);
            await ExpectAsync<InvalidChecksumException>(() => Task.FromResult(S3FlexibleChecksum.CopyAlgorithm(Nvc("x-amz-checksum-algorithm", "MD5"))), "CopyObject with an algorithm that is not one").ConfigureAwait(false);
            Check.Equal(S3ChecksumAlgorithmEnum.Sha1, S3FlexibleChecksum.CopyAlgorithm(Nvc("x-amz-checksum-algorithm", "sha1")), "CopyObject algorithm");
            Check.True(S3FlexibleChecksum.ModeEnabled(Nvc("x-amz-checksum-mode", "enabled")), "checksum mode, any case");
            Check.False(S3FlexibleChecksum.ModeEnabled(Nvc("x-amz-checksum-mode", "DISABLED")), "checksum mode other than ENABLED");

            // S3.DefaultChecksumAlgorithm: CRC64NVME by default, None allowed, nothing else; the environment override.
            Check.Equal(S3ChecksumAlgorithmEnum.Crc64Nvme, new S3Settings().DefaultChecksumAlgorithm, "the default is CRC64NVME");
            S3Settings settings = new S3Settings();
            settings.DefaultChecksumAlgorithm = S3ChecksumAlgorithmEnum.None;
            await ExpectAsync<ArgumentOutOfRangeException>(() => { settings.DefaultChecksumAlgorithm = S3ChecksumAlgorithmEnum.Sha256; return Task.FromResult(0); }, "SHA256 is not a default").ConfigureAwait(false);
            string? before = Environment.GetEnvironmentVariable("PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM");
            try
            {
                PepperXSettings fromEnvironment = new PepperXSettings();
                Environment.SetEnvironmentVariable("PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM", "none");
                SettingsManager.ApplyEnvironmentOverrides(fromEnvironment);
                Check.Equal(S3ChecksumAlgorithmEnum.None, fromEnvironment.S3.DefaultChecksumAlgorithm, "none from the environment");
                Environment.SetEnvironmentVariable("PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM", "CRC64NVME");
                SettingsManager.ApplyEnvironmentOverrides(fromEnvironment);
                Check.Equal(S3ChecksumAlgorithmEnum.Crc64Nvme, fromEnvironment.S3.DefaultChecksumAlgorithm, "CRC64NVME from the environment");
                Environment.SetEnvironmentVariable("PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM", "SHA256");
                await ExpectAsync<ArgumentException>(() => { SettingsManager.ApplyEnvironmentOverrides(fromEnvironment); return Task.FromResult(0); }, "SHA256 from the environment").ConfigureAwait(false);
            }
            finally
            {
                Environment.SetEnvironmentVariable("PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM", before);
            }

            string json = System.Text.Json.JsonSerializer.Serialize(new S3Settings { DefaultChecksumAlgorithm = S3ChecksumAlgorithmEnum.None }, new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
            Check.True(json.Contains("\"DefaultChecksumAlgorithm\":\"None\"", StringComparison.Ordinal), "serialized by name: " + json);
        }

        private static async Task HeaderAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                byte[] body = RandomNumberGenerator.GetBytes(70000);
                byte[] other = RandomNumberGenerator.GetBytes(1000);
                foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
                {
                    string name = S3ChecksumAlgorithm.Name(algorithm);
                    string header = S3ChecksumAlgorithm.HeaderName(algorithm);
                    string right = S3ChecksumAlgorithm.ComputeBase64(algorithm, body);
                    string key = url + "/h-" + name.ToLowerInvariant();

                    using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, key, body, Headers(header, right, "x-amz-sdk-checksum-algorithm", name), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)put.StatusCode, name + ": PutObject " + await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                        Check.Equal(right, HeaderOf(put, header), name + ": PutObject returns the checksum");
                        Check.Equal("FULL_OBJECT", HeaderOf(put, "x-amz-checksum-type"), name + ": PutObject returns the type");
                    }

                    await ExpectChecksumAsync(http, key, header, right, name, ct).ConfigureAwait(false);

                    // A wrong value: BadDigest, the object as it was.
                    await ExpectErrorAsync(http, HttpMethod.Put, key, other, Headers(header, right), 400, "BadDigest", "The " + name + " you specified did not match the calculated checksum.", name + ": wrong value", ct).ConfigureAwait(false);
                    await ExpectBytesAsync(http, key, body, name + ": a refused overwrite changes nothing", ct).ConfigureAwait(false);
                    await ExpectErrorAsync(http, HttpMethod.Put, url + "/never", other, Headers(header, right), 400, "BadDigest", null, name + ": wrong value for a new key", ct).ConfigureAwait(false);
                    await ExpectErrorAsync(http, HttpMethod.Put, url + "/never", body, Headers(header, "%%%"), 400, "InvalidRequest", "Value for " + header + " header is invalid.", name + ": malformed value", ct).ConfigureAwait(false);
                    await ExpectErrorAsync(http, HttpMethod.Put, url + "/never", body, Headers(header, Convert.ToBase64String(new byte[S3ChecksumAlgorithm.DigestLength(algorithm) - 1])), 400, "InvalidRequest", null, name + ": a digest one byte short", ct).ConfigureAwait(false);
                }

                string crc32 = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, body);
                string sha1 = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha1, body);
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/never", body, Headers("x-amz-checksum-crc32", crc32, "x-amz-checksum-sha1", sha1), 400, "InvalidRequest", "Expecting a single x-amz-checksum- header. Multiple checksum Types are not allowed.", "two checksums", ct).ConfigureAwait(false);
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/never", body, Headers("x-amz-checksum-crc32", crc32, "x-amz-sdk-checksum-algorithm", "SHA1"), 400, "InvalidRequest", null, "x-amz-sdk-checksum-algorithm naming another algorithm", ct).ConfigureAwait(false);
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/never", body, Headers("x-amz-sdk-checksum-algorithm", "CRC32"), 400, "InvalidRequest", null, "x-amz-sdk-checksum-algorithm with no value", ct).ConfigureAwait(false);
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/never", body, Headers("x-amz-trailer", "x-amz-checksum-crc32"), 400, "InvalidRequest", null, "a trailer on a body that is not aws-chunked", ct).ConfigureAwait(false);
                await ExpectStatusAsync(http, HttpMethod.Get, url + "/never", 404, "no refused PutObject stored anything", ct).ConfigureAwait(false);

                // Content-MD5 and a checksum together: both are checked.
                string md5 = Convert.ToBase64String(MD5.HashData(body));
                using (HttpResponseMessage both = await SendAsync(http, HttpMethod.Put, url + "/both", body, Headers("x-amz-checksum-crc32", crc32, "Content-MD5", md5), ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)both.StatusCode, "Content-MD5 and a checksum");
                }

                await ExpectErrorAsync(http, HttpMethod.Put, url + "/both", other, Headers("x-amz-checksum-crc32", S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, other), "Content-MD5", md5), 400, "BadDigest", null, "a right checksum with a wrong Content-MD5", ct).ConfigureAwait(false);
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/both", other, Headers("x-amz-checksum-crc32", crc32, "Content-MD5", Convert.ToBase64String(MD5.HashData(other))), 400, "BadDigest", null, "a wrong checksum with a right Content-MD5", ct).ConfigureAwait(false);
                await ExpectBytesAsync(http, url + "/both", body, "neither refused overwrite changed the object", ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task TrailerAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                byte[] body = RandomNumberGenerator.GetBytes(70000);
                byte[] other = RandomNumberGenerator.GetBytes(70000);
                foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
                {
                    string name = S3ChecksumAlgorithm.Name(algorithm);
                    string header = S3ChecksumAlgorithm.HeaderName(algorithm);
                    string right = S3ChecksumAlgorithm.ComputeBase64(algorithm, body);
                    string key = url + "/t-" + name.ToLowerInvariant();

                    using (HttpResponseMessage put = await PutTrailerAsync(http, key, body, header, header + ":" + right + "\r\n\r\n", name, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)put.StatusCode, name + ": trailer PutObject " + await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                        Check.Equal(right, HeaderOf(put, header), name + ": PutObject returns the trailer's checksum");
                    }

                    await ExpectChecksumAsync(http, key, header, right, name + " (trailer)", ct).ConfigureAwait(false);

                    using (HttpResponseMessage wrong = await PutTrailerAsync(http, key, other, header, header + ":" + right + "\r\n\r\n", name, ct).ConfigureAwait(false))
                    {
                        await ExpectErrorAsync(wrong, 400, "BadDigest", "The " + name + " you specified did not match the calculated checksum.", name + ": wrong trailer", ct).ConfigureAwait(false);
                    }

                    await ExpectBytesAsync(http, key, body, name + ": a refused trailer overwrite changes nothing", ct).ConfigureAwait(false);

                    using (HttpResponseMessage missing = await PutTrailerAsync(http, url + "/never", body, header, "\r\n", name, ct).ConfigureAwait(false))
                    {
                        await ExpectErrorAsync(missing, 400, "MalformedTrailerError", "The request contained trailing data that was not well-formed or did not conform to our published schema.", name + ": the named trailer is missing (S01.4 CHK-4)", ct).ConfigureAwait(false);
                    }

                    using (HttpResponseMessage malformed = await PutTrailerAsync(http, url + "/never", body, header, header + ":AAAA\r\n\r\n", name, ct).ConfigureAwait(false))
                    {
                        await ExpectErrorAsync(malformed, 400, "InvalidRequest", "Value for " + header + " trailing header is invalid.", name + ": a malformed trailer", ct).ConfigureAwait(false);
                    }
                }

                await ExpectStatusAsync(http, HttpMethod.Get, url + "/never", 404, "no refused trailer upload stored anything", ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task DefaultAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                byte[] body = RandomNumberGenerator.GetBytes(5000);
                string crc64 = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, body);
                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/plain", body, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)put.StatusCode, "plain PutObject");
                    Check.Equal(crc64, HeaderOf(put, "x-amz-checksum-crc64nvme"), "PutObject returns the default CRC64NVME");
                    Check.Equal("FULL_OBJECT", HeaderOf(put, "x-amz-checksum-type"), "type");
                }

                await ExpectChecksumAsync(http, url + "/plain", "x-amz-checksum-crc64nvme", crc64, "default", ct).ConfigureAwait(false);

                // aws-chunked without a trailer, and an empty body.
                using (HttpResponseMessage chunked = await PutTrailerAsync(http, url + "/chunked", body, null, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)chunked.StatusCode, "aws-chunked PutObject without a trailer: " + await chunked.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    Check.Equal(crc64, HeaderOf(chunked, "x-amz-checksum-crc64nvme"), "aws-chunked: the default CRC64NVME");
                }

                using (HttpResponseMessage empty = await SendAsync(http, HttpMethod.Put, url + "/empty", Array.Empty<byte>(), null, ct).ConfigureAwait(false))
                {
                    Check.Equal("AAAAAAAAAAA=", HeaderOf(empty, "x-amz-checksum-crc64nvme"), "an empty object's CRC64NVME");
                }

                // REST (S07, S10.6) reports the stored checksum in the object's metadata.
                string bucket = url.Substring(url.LastIndexOf('/') + 1);
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                using (HttpResponseMessage meta = await server.Client.GetAsync("/v1.0/containers/" + bucket + "/object/metadata?key=plain", ct).ConfigureAwait(false))
                {
                    string json = await meta.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)meta.StatusCode, "REST metadata: " + json);
                    using (JsonDocument doc = JsonDocument.Parse(json))
                    {
                        Check.Equal(crc64, doc.RootElement.GetProperty("ChecksumValue").GetString(), "REST ChecksumValue: " + json);
                        Check.Equal("Crc64Nvme", doc.RootElement.GetProperty("ChecksumAlgorithm").GetString(), "REST ChecksumAlgorithm: " + json);
                        Check.Equal("FullObject", doc.RootElement.GetProperty("ChecksumType").GetString(), "REST ChecksumType: " + json);
                    }
                }
            }, ct).ConfigureAwait(false);

            // S3.DefaultChecksumAlgorithm None: nothing is computed, but a checksum sent is still verified and stored.
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s => s.S3.DefaultChecksumAlgorithm = S3ChecksumAlgorithmEnum.None, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                string url = server.S3ServiceUrl + "/" + DbTest.NewContainerName();
                await ExpectStatusAsync(http, HttpMethod.Put, url, 200, "bucket", ct).ConfigureAwait(false);
                byte[] body = Encoding.UTF8.GetBytes("no default checksum");
                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/k", body, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)put.StatusCode, "PutObject with the default off");
                    Check.False(put.Headers.Any(h => h.Key.StartsWith("x-amz-checksum-", StringComparison.OrdinalIgnoreCase)), "no checksum computed");
                }

                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/k", null, Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
                {
                    Check.False(head.Headers.Any(h => h.Key.StartsWith("x-amz-checksum-", StringComparison.OrdinalIgnoreCase)), "none stored");
                }

                string sha = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha256, body);
                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/sent", body, Headers("x-amz-checksum-sha256", sha), ct).ConfigureAwait(false))
                {
                    Check.Equal(sha, HeaderOf(put, "x-amz-checksum-sha256"), "a checksum sent is stored with the default off");
                }

                await ExpectErrorAsync(http, HttpMethod.Put, url + "/sent", Encoding.UTF8.GetBytes("other"), Headers("x-amz-checksum-sha256", sha), 400, "BadDigest", null, "and verified", ct).ConfigureAwait(false);
                foreach (string key in new string[] { "/k", "/sent" }) await ExpectStatusAsync(http, HttpMethod.Delete, url + key, 204, "delete", ct).ConfigureAwait(false);
                await ExpectStatusAsync(http, HttpMethod.Delete, url, 204, "bucket deleted", ct).ConfigureAwait(false);
            }
        }

        private static async Task CopyAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                string bucket = url.Substring(url.LastIndexOf('/') + 1);
                byte[] body = RandomNumberGenerator.GetBytes(40000);
                string sha1 = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha1, body);
                string sha256 = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha256, body);
                string crc64 = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, body);
                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/src", body, Headers("x-amz-checksum-sha1", sha1), ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)put.StatusCode, "source");
                }

                // COPY keeps the source's checksum.
                string kept = await CopyAsync(http, url + "/kept", bucket + "/src", null, ct).ConfigureAwait(false);
                Check.True(kept.Contains("<ChecksumSHA1>" + sha1 + "</ChecksumSHA1>", StringComparison.Ordinal), "CopyObjectResult carries the kept SHA1: " + kept);
                Check.True(kept.Contains("<ChecksumType>FULL_OBJECT</ChecksumType>", StringComparison.Ordinal), "CopyObjectResult type: " + kept);
                await ExpectChecksumAsync(http, url + "/kept", "x-amz-checksum-sha1", sha1, "copy kept", ct).ConfigureAwait(false);

                // REPLACE keeps it too.
                string replaced = await CopyAsync(http, url + "/replaced", bucket + "/src", Headers("x-amz-metadata-directive", "REPLACE", "x-amz-meta-color", "blue"), ct).ConfigureAwait(false);
                Check.True(replaced.Contains("<ChecksumSHA1>" + sha1 + "</ChecksumSHA1>", StringComparison.Ordinal), "REPLACE keeps the SHA1: " + replaced);

                // x-amz-checksum-algorithm computes a new checksum.
                string recomputed = await CopyAsync(http, url + "/sha256", bucket + "/src", Headers("x-amz-checksum-algorithm", "SHA256"), ct).ConfigureAwait(false);
                Check.True(recomputed.Contains("<ChecksumSHA256>" + sha256 + "</ChecksumSHA256>", StringComparison.Ordinal), "CopyObjectResult carries the new SHA256: " + recomputed);
                Check.False(recomputed.Contains("<ChecksumSHA1>", StringComparison.Ordinal), "and not the source's SHA1: " + recomputed);
                await ExpectChecksumAsync(http, url + "/sha256", "x-amz-checksum-sha256", sha256, "copy with SHA256", ct).ConfigureAwait(false);

                // A self-copy with REPLACE and a new algorithm.
                await CopyAsync(http, url + "/src", bucket + "/src", Headers("x-amz-metadata-directive", "REPLACE", "x-amz-checksum-algorithm", "CRC64NVME"), ct).ConfigureAwait(false);
                await ExpectChecksumAsync(http, url + "/src", "x-amz-checksum-crc64nvme", crc64, "self-copy with CRC64NVME", ct).ConfigureAwait(false);

                // A REST write stores the CRC64NVME default too (S10.6), and a copy of it reports that checksum.
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                using (HttpResponseMessage rest = await server.Client.PutAsync("/v1.0/containers/" + bucket + "/object?key=rest", new ByteArrayContent(body), ct).ConfigureAwait(false))
                {
                    Check.True(rest.IsSuccessStatusCode, "REST write: " + (int)rest.StatusCode);
                }

                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/rest", null, Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
                {
                    Check.Equal(crc64, HeaderOf(head, "x-amz-checksum-crc64nvme"), "a REST write stores the CRC64NVME default (S10.6)");
                }

                string fromRest = await CopyAsync(http, url + "/from-rest", bucket + "/rest", null, ct).ConfigureAwait(false);
                Check.True(fromRest.Contains("<ChecksumCRC64NVME>" + crc64 + "</ChecksumCRC64NVME>", StringComparison.Ordinal), "a copy of a REST-written source: CRC64NVME: " + fromRest);

                using (HttpResponseMessage bad = await SendAsync(http, HttpMethod.Put, url + "/never", null, Headers("x-amz-copy-source", "/" + bucket + "/src", "x-amz-checksum-algorithm", "MD5"), ct).ConfigureAwait(false))
                {
                    await ExpectErrorAsync(bad, 400, "InvalidRequest", "Value for x-amz-checksum-algorithm header is invalid.", "CopyObject with an algorithm that is not one", ct).ConfigureAwait(false);
                }

                await ExpectStatusAsync(http, HttpMethod.Get, url + "/never", 404, "the refused copy stored nothing", ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task StructuredAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                string bucket = url.Substring(url.LastIndexOf('/') + 1);
                byte[] envelope = Encoding.UTF8.GetBytes("{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\"}}");
                string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, envelope);
                Dictionary<string, string> wrong = Headers("x-amz-checksum-crc32", S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, new byte[] { 1 }), "Content-Type", EnvelopeType);
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/h", envelope, wrong, 400, "BadDigest", null, "a structured PutObject with a wrong CRC32", ct).ConfigureAwait(false);
                await ExpectStatusAsync(http, HttpMethod.Get, url + "/h", 404, "nothing created", ct).ConfigureAwait(false);

                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/h", envelope, Headers("x-amz-checksum-crc32", crc, "Content-Type", EnvelopeType), ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)put.StatusCode, "a structured PutObject with the right CRC32: " + await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    Check.Equal(null, HeaderOf(put, "x-amz-checksum-crc32"), "no checksum returned for a structured value");
                }

                Check.Equal("1", (await DataTypeApi.ReplyAsync(bucket, "h", "HGET", new object?[] { "a" }, ct).ConfigureAwait(false)).GetString(), "stored as a hash");
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/h", null, Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
                {
                    Check.False(head.Headers.Any(h => h.Key.StartsWith("x-amz-checksum-", StringComparison.OrdinalIgnoreCase)), "no checksum stored for a structured value (D9)");
                }

                // No default checksum is computed for a structured value either.
                using (HttpResponseMessage plain = await SendAsync(http, HttpMethod.Put, url + "/h2", envelope, Headers("Content-Type", EnvelopeType), ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)plain.StatusCode, "a structured PutObject without a checksum");
                    Check.False(plain.Headers.Any(h => h.Key.StartsWith("x-amz-checksum-", StringComparison.OrdinalIgnoreCase)), "no default checksum for a structured value");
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
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                byte[] body = RandomNumberGenerator.GetBytes(256 * 1024 + 3);
                List<string> keys = new List<string>();

                // Defaults: a CRC32 the SDK chose, as a trailer (streaming) or a header.
                foreach (bool chunked in new bool[] { true, false })
                {
                    string key = "default-" + (chunked ? "chunked" : "plain");
                    keys.Add(key);
                    PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, InputStream = new MemoryStream(body), UseChunkEncoding = chunked }, ct).ConfigureAwait(false);
                    string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, body);
                    Check.Equal(crc, put.ChecksumCRC32, key + ": the SDK's default CRC32 comes back");
                    using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key, ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false))
                    {
                        Check.True((await ReadAllAsync(get.ResponseStream, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(body), key + ": bytes (validated)");
                        Check.Equal(crc, get.ChecksumCRC32, key + ": GetObject returns the CRC32");
                    }
                }

                foreach (ChecksumAlgorithm algorithm in new ChecksumAlgorithm[] { ChecksumAlgorithm.CRC32, ChecksumAlgorithm.CRC32C, ChecksumAlgorithm.CRC64NVME, ChecksumAlgorithm.SHA1, ChecksumAlgorithm.SHA256 })
                {
                    S3ChecksumAlgorithmEnum ours;
                    Check.True(S3ChecksumAlgorithm.TryParse(algorithm.Value, out ours), algorithm.Value);
                    string expected = S3ChecksumAlgorithm.ComputeBase64(ours, body);
                    string key = "alg-" + algorithm.Value.ToLowerInvariant();
                    keys.Add(key);
                    PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, InputStream = new MemoryStream(body), ChecksumAlgorithm = algorithm }, ct).ConfigureAwait(false);
                    Check.Equal(expected, ResponseChecksum(put.ChecksumCRC32, put.ChecksumCRC32C, put.ChecksumCRC64NVME, put.ChecksumSHA1, put.ChecksumSHA256, ours), key + ": PutObject");
                    using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key, ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false))
                    {
                        Check.True((await ReadAllAsync(get.ResponseStream, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(body), key + ": bytes (validated)");
                        Check.Equal(expected, ResponseChecksum(get.ChecksumCRC32, get.ChecksumCRC32C, get.ChecksumCRC64NVME, get.ChecksumSHA1, get.ChecksumSHA256, ours), key + ": GetObject");
                    }

                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = key, ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false);
                    Check.Equal(expected, ResponseChecksum(head.ChecksumCRC32, head.ChecksumCRC32C, head.ChecksumCRC64NVME, head.ChecksumSHA1, head.ChecksumSHA256, ours), key + ": HeadObject");
                }

                // A wrong value the caller supplies is refused.
                try
                {
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "wrong", InputStream = new MemoryStream(body), ChecksumSHA256 = Convert.ToBase64String(new byte[32]) }, ct).ConfigureAwait(false);
                    throw new Exception("Assertion failed: a wrong ChecksumSHA256 was accepted");
                }
                catch (AmazonS3Exception ex)
                {
                    Check.Equal("BadDigest", ex.ErrorCode, "a wrong ChecksumSHA256: " + ex.Message);
                }

                foreach (string key in keys) await s3.DeleteObjectAsync(bucket, key, ct).ConfigureAwait(false);
                await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
            }
        }

        private static string? ResponseChecksum(string? crc32, string? crc32c, string? crc64, string? sha1, string? sha256, S3ChecksumAlgorithmEnum algorithm)
        {
            switch (algorithm)
            {
                case S3ChecksumAlgorithmEnum.Crc32: return crc32;
                case S3ChecksumAlgorithmEnum.Crc32c: return crc32c;
                case S3ChecksumAlgorithmEnum.Crc64Nvme: return crc64;
                case S3ChecksumAlgorithmEnum.Sha1: return sha1;
                default: return sha256;
            }
        }

        private static async Task ExpectChecksumAsync(HttpClient http, string url, string header, string value, string label, CancellationToken ct)
        {
            using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, null, Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)head.StatusCode, label + ": HeadObject");
                Check.Equal(value, HeaderOf(head, header), label + ": HeadObject with checksum mode");
                Check.Equal("FULL_OBJECT", HeaderOf(head, "x-amz-checksum-type"), label + ": HeadObject type");
            }

            using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, null, null, ct).ConfigureAwait(false))
            {
                Check.Equal(null, HeaderOf(head, header), label + ": no checksum without checksum mode");
            }

            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, null, Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)get.StatusCode, label + ": GetObject");
                Check.Equal(value, HeaderOf(get, header), label + ": GetObject with checksum mode");
            }

            using (HttpResponseMessage ranged = await SendAsync(http, HttpMethod.Get, url, null, Headers("x-amz-checksum-mode", "ENABLED", "Range", "bytes=0-9"), ct).ConfigureAwait(false))
            {
                Check.Equal(206, (int)ranged.StatusCode, label + ": ranged GetObject");
                Check.Equal(null, HeaderOf(ranged, header), label + ": no checksum for a range");
            }
        }

        private static async Task<string> CopyAsync(HttpClient http, string url, string source, Dictionary<string, string>? extra, CancellationToken ct)
        {
            Dictionary<string, string> headers = extra ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["x-amz-copy-source"] = "/" + source;
            using (HttpResponseMessage response = await SendAsync(http, HttpMethod.Put, url, null, headers, ct).ConfigureAwait(false))
            {
                string xml = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(200, (int)response.StatusCode, "CopyObject to " + url + ": " + xml);
                return xml;
            }
        }

        private static async Task<HttpResponseMessage> PutTrailerAsync(HttpClient http, string url, byte[] body, string? trailerName, string? trailer, string? sdkAlgorithm, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url))
            {
                request.Headers.TryAddWithoutValidation("x-amz-content-sha256", trailerName != null ? SigV4.StreamingUnsignedPayloadTrailer : SigV4.StreamingPayload);
                request.Headers.TryAddWithoutValidation("x-amz-decoded-content-length", body.Length.ToString(CultureInfo.InvariantCulture));
                if (trailerName != null) request.Headers.TryAddWithoutValidation("x-amz-trailer", trailerName);
                if (sdkAlgorithm != null) request.Headers.TryAddWithoutValidation("x-amz-sdk-checksum-algorithm", sdkAlgorithm);
                string? extension = trailerName != null ? null : ";chunk-signature=" + new string('a', 64);
                request.Content = new ByteArrayContent(S3UploadModeCases.Frame(body, 8192, extension, trailer));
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

        private static async Task ExpectStatusAsync(HttpClient http, HttpMethod method, string url, int status, string label, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (method == HttpMethod.Put) request.Content = new ByteArrayContent(Array.Empty<byte>());
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    Check.Equal(status, (int)response.StatusCode, label);
                }
            }
        }

        private static async Task ExpectBytesAsync(HttpClient http, string url, byte[] expected, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await http.GetAsync(url, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)response.StatusCode, label + ": read status");
                byte[] actual = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                Check.True(actual.AsSpan().SequenceEqual(expected), label);
            }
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

        private static NameValueCollection Nvc(string name, string value, params string[] more)
        {
            NameValueCollection headers = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            headers[name] = value;
            for (int i = 0; i + 1 < more.Length; i += 2) headers[more[i]] = more[i + 1];
            return headers;
        }

        private static async Task<byte[]> DrainAsync(Stream stream, int bufferSize, CancellationToken ct)
        {
            using (stream)
            using (MemoryStream copy = new MemoryStream())
            {
                byte[] buffer = new byte[bufferSize];
                while (true)
                {
                    int read = bufferSize % 2 == 1 ? await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false) : stream.Read(buffer, 0, buffer.Length);
                    if (read == 0) break;
                    copy.Write(buffer, 0, read);
                }

                return copy.ToArray();
            }
        }

        private static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken ct)
        {
            using (MemoryStream copy = new MemoryStream())
            {
                await stream.CopyToAsync(copy, ct).ConfigureAwait(false);
                return copy.ToArray();
            }
        }

        private static async Task<T> ExpectAsync<T>(Func<Task> action, string label) where T : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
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
