namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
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
    using Amazon.S3.Transfer;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using Touchstone.Core;

    /// <summary>
    /// S19.3 (<c>S3_IMPROVEMENTS_PLAN.md</c>): chunk and trailer signatures verified by Warden as it forwards a signed
    /// streaming upload, through Switchboard's request body filter, to a node that verifies nothing
    /// (<c>S3.AllowAnonymous</c> true). The cases of <see cref="WardenS3EndToEndSuite"/> named <c>ChunkSignatures</c>,
    /// <c>ChunkSignaturesSdkModes</c>, and <c>ChunkSignaturesSettingOff</c>.
    /// </summary>
    public static class WardenS3ChunkSignatureCases
    {
        #region Private-Members

        private const string Origin = "http://127.0.0.1:5173";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Correct and tampered bodies in both signed modes, raw: stored byte for byte or refused with 403 and nothing
        /// stored; truncated, presigned, unsigned-trailer, and multipart variants; the counters and the audit trail.
        /// </summary>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAsync(CancellationToken ct)
        {
            List<string> seen = new List<string>();
            object gate = new object();
            using (MeterListener listener = Listen(seen, gate))
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-chunks" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@chunks.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                string ak = admin.Credential.AccessKey;
                string sk = admin.SecretKey;
                h.Settings.Management.CorsOrigins = new List<string> { Origin };
                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    const string bucket = "chunks";
                    await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                    byte[] payload = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 17);
                    byte[] small = RandomNumberGenerator.GetBytes(3000);

                    // Correct bodies in both signed modes, large enough to stream past Switchboard's in-memory limit.
                    foreach (bool trailer in new bool[] { false, true })
                    {
                        string key = trailer ? "trailer.bin" : "signed.bin";
                        using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, bucket, key, null, payload, 65536, trailer, null, ak, sk, null, ct).ConfigureAwait(false))
                        {
                            await ExpectStatusAsync(put, 200, (trailer ? SigV4.StreamingPayloadTrailer : SigV4.StreamingPayload) + " through Warden, every signature correct", ct).ConfigureAwait(false);
                        }

                        await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, key, payload, ct).ConfigureAwait(false);
                    }

                    // A small body (filtered in memory, before the node is contacted) in both modes, and one chunk.
                    using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, bucket, "small.bin", null, small, 1024, true, null, ak, sk, null, ct).ConfigureAwait(false))
                    {
                        await ExpectStatusAsync(put, 200, "a small trailer-mode body", ct).ConfigureAwait(false);
                    }

                    await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "small.bin", small, ct).ConfigureAwait(false);
                    using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, bucket, "empty.bin", null, Array.Empty<byte>(), 1024, false, null, ak, sk, null, ct).ConfigureAwait(false))
                    {
                        await ExpectStatusAsync(put, 200, "an empty body (only the terminal chunk)", ct).ConfigureAwait(false);
                    }

                    await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "empty.bin", Array.Empty<byte>(), ct).ConfigureAwait(false);

                    // A flipped byte in chunk 20 of 49: refused mid-stream with the error (not a reset), nothing stored.
                    long failures = await h.FailuresAsync(admin.Credential.Id, ct).ConfigureAwait(false);
                    using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, bucket, "flipped-large", null, payload, 65536, false, b => S3ChunkSignatureCases.FlipDataByte(b, 20), ak, sk, Origin, ct).ConfigureAwait(false))
                    {
                        string xml = await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(403, (int)put.StatusCode, "a flipped byte in chunk 20 of 49 through Warden: " + xml);
                        Check.True(xml.Contains("<Code>SignatureDoesNotMatch</Code>", StringComparison.Ordinal) && xml.Contains("chunk 21", StringComparison.Ordinal), "SignatureDoesNotMatch names the chunk: " + xml);
                        Check.True(xml.Contains("<Resource>/" + bucket + "/flipped-large</Resource>", StringComparison.Ordinal), "the error names the frontend bucket: " + xml);
                        Check.True(put.Headers.Contains("x-amz-request-id"), "the refusal has x-amz-request-id");
                        Check.Equal(Origin, HeaderOf(put, "Access-Control-Allow-Origin"), "a page can read the refusal");
                    }

                    await h.ExpectAuditedAsync(admin.Credential.Id, failures, "a tampered chunk", ct).ConfigureAwait(false);

                    // Each tampering of a small body, in the mode it applies to.
                    string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, small);
                    string otherCrc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, Encoding.ASCII.GetBytes("other"));
                    List<(string Label, bool Trailer, Func<byte[], byte[]> Tamper)> tamperings = new List<(string, bool, Func<byte[], byte[]>)>
                    {
                        ("a flipped byte in the first chunk", false, b => S3ChunkSignatureCases.FlipDataByte(b, 0)),
                        ("a flipped byte in the middle chunk (trailer mode)", true, b => S3ChunkSignatureCases.FlipDataByte(b, 1)),
                        ("a flipped byte in the last data chunk", false, b => S3ChunkSignatureCases.FlipDataByte(b, 2)),
                        ("a forged middle chunk signature", false, b => S3ChunkSignatureCases.ForgeSignature(b, 1)),
                        ("a forged terminal chunk signature", false, b => S3ChunkSignatureCases.ForgeSignature(b, 3)),
                        ("a forged terminal chunk signature (trailer mode)", true, b => S3ChunkSignatureCases.ForgeSignature(b, 3)),
                        ("a missing chunk signature", false, b => S3ChunkSignatureCases.StripSignature(b, 0)),
                        ("a changed trailer value", true, b => S3ChunkSignatureCases.Latin1(Encoding.Latin1.GetString(b).Replace("x-amz-checksum-crc32:" + crc, "x-amz-checksum-crc32:" + otherCrc, StringComparison.Ordinal))),
                        ("a changed trailer signature", true, b => S3ChunkSignatureCases.ChangeTrailerSignature(b)),
                        ("a missing trailer signature", true, b => S3ChunkSignatureCases.RemoveTrailerSignature(b)),
                        ("a trailer on STREAMING-AWS4-HMAC-SHA256-PAYLOAD", false, b => S3ChunkSignatureCases.AddUnsignedTrailer(b, "x-amz-meta-added:1"))
                    };

                    foreach ((string label, bool trailer, Func<byte[], byte[]> tamper) in tamperings)
                    {
                        using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, bucket, "tampered", null, small, 1024, trailer, tamper, ak, sk, null, ct).ConfigureAwait(false))
                        {
                            await S3UploadModeCases.ExpectErrorAsync(put, 403, "SignatureDoesNotMatch", label + " through Warden", ct).ConfigureAwait(false);
                        }
                    }

                    // Chunks signed with another secret after a correct seed signature.
                    using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, bucket, "tampered", null, small, 1024, true, null, ak, sk, null, ct, chunkSecret: "not-the-secret").ConfigureAwait(false))
                    {
                        await S3UploadModeCases.ExpectErrorAsync(put, 403, "SignatureDoesNotMatch", "chunks signed with another secret", ct).ConfigureAwait(false);
                    }

                    // A body cut before its terminal chunk: the held chunk is never forwarded.
                    using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, bucket, "tampered", null, small, 1024, true, b => S3ChunkSignatureCases.Truncate(b), ak, sk, null, ct).ConfigureAwait(false))
                    {
                        await S3UploadModeCases.ExpectErrorAsync(put, 400, "IncompleteBody", "a body cut before its terminal chunk", ct).ConfigureAwait(false);
                    }

                    await ExpectMissingAsync(s3, bucket, "tampered", ct).ConfigureAwait(false);
                    await ExpectMissingAsync(s3, bucket, "flipped-large", ct).ConfigureAwait(false);

                    // A refused overwrite leaves the object as it was.
                    using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, bucket, "signed.bin", null, payload, 65536, true, b => S3ChunkSignatureCases.FlipDataByte(b, 47), ak, sk, null, ct).ConfigureAwait(false))
                    {
                        await S3UploadModeCases.ExpectErrorAsync(put, 403, "SignatureDoesNotMatch", "a tampered overwrite (chunk 48 of 49)", ct).ConfigureAwait(false);
                    }

                    await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "signed.bin", payload, ct).ConfigureAwait(false);

                    // UploadPart: a tampered part is refused and not recorded; the same part signed correctly completes.
                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp.bin" }, ct).ConfigureAwait(false);
                    string query = "partNumber=1&uploadId=" + Uri.EscapeDataString(init.UploadId);
                    using (HttpResponseMessage part = await PutSignedAsync(http, h.S3Url, bucket, "mp.bin", query, payload, 65536, true, b => S3ChunkSignatureCases.FlipDataByte(b, 30), ak, sk, null, ct).ConfigureAwait(false))
                    {
                        await S3UploadModeCases.ExpectErrorAsync(part, 403, "SignatureDoesNotMatch", "UploadPart with a flipped byte", ct).ConfigureAwait(false);
                    }

                    ListPartsResponse parts = await s3.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "mp.bin", UploadId = init.UploadId }, ct).ConfigureAwait(false);
                    Check.Equal(0, parts.Parts?.Count ?? 0, "the refused part was not recorded");
                    string etag;
                    using (HttpResponseMessage part = await PutSignedAsync(http, h.S3Url, bucket, "mp.bin", query, payload, 65536, true, null, ak, sk, null, ct).ConfigureAwait(false))
                    {
                        await ExpectStatusAsync(part, 200, "UploadPart signed correctly", ct).ConfigureAwait(false);
                        etag = part.Headers.ETag?.Tag ?? String.Empty;
                    }

                    CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = "mp.bin", UploadId = init.UploadId };
                    complete.AddPartETags(new List<PartETag> { new PartETag(1, etag) });
                    await s3.CompleteMultipartUploadAsync(complete, ct).ConfigureAwait(false);
                    await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "mp.bin", payload, ct).ConfigureAwait(false);

                    // STREAMING-UNSIGNED-PAYLOAD-TRAILER has no chunk signatures: forwarded unfiltered, and the node still
                    // checks its trailer checksum.
                    Uri port = new Uri(h.S3Url);
                    string crc64 = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, small);
                    string otherCrc64 = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, Encoding.ASCII.GetBytes("other"));
                    byte[] framed = S3UploadModeCases.Frame(small, 1024, null, "x-amz-checksum-crc64nvme:" + crc64 + "\r\n\r\n");
                    using (HttpResponseMessage put = await S3UploadModeCases.SignedUnsignedTrailerAsync(http, port.Port, "/" + bucket + "/unsigned.bin", "", framed, small.Length, ak, sk, null, ct).ConfigureAwait(false))
                    {
                        await ExpectStatusAsync(put, 200, SigV4.StreamingUnsignedPayloadTrailer + " through Warden", ct).ConfigureAwait(false);
                    }

                    await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "unsigned.bin", small, ct).ConfigureAwait(false);
                    byte[] wrongTrailer = S3UploadModeCases.Frame(small, 1024, null, "x-amz-checksum-crc64nvme:" + otherCrc64 + "\r\n\r\n");
                    using (HttpResponseMessage put = await S3UploadModeCases.SignedUnsignedTrailerAsync(http, port.Port, "/" + bucket + "/unsigned-bad.bin", "", wrongTrailer, small.Length, ak, sk, null, ct).ConfigureAwait(false))
                    {
                        await S3UploadModeCases.ExpectErrorAsync(put, 400, "BadDigest", "an unsigned trailer with a wrong checksum (the node's check)", ct).ConfigureAwait(false);
                    }

                    await ExpectMissingAsync(s3, bucket, "unsigned-bad.bin", ct).ConfigureAwait(false);

                    // Presigned uploads: an ordinary one works; one claiming a signed streaming body has no chain to verify.
                    string presigned = S3RawSigner.PresignV4("PUT", new Uri(h.S3Url + "/" + bucket + "/presigned.bin"), ak, sk, WardenHarness.S3Region, DateTime.UtcNow, 300);
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, presigned))
                    {
                        request.Content = new ByteArrayContent(small);
                        using (HttpResponseMessage put = await http.SendAsync(request, ct).ConfigureAwait(false))
                        {
                            await ExpectStatusAsync(put, 200, "a presigned PUT", ct).ConfigureAwait(false);
                        }
                    }

                    await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "presigned.bin", small, ct).ConfigureAwait(false);
                    string presignedStreaming = S3RawSigner.PresignV4("PUT", new Uri(h.S3Url + "/" + bucket + "/presigned-streaming.bin"), ak, sk, WardenHarness.S3Region, DateTime.UtcNow, 300);
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, presignedStreaming))
                    {
                        request.Content = new ByteArrayContent(S3UploadModeCases.Frame(small, 1024, ";chunk-signature=" + new string('a', 64), null));
                        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "aws-chunked");
                        request.Headers.TryAddWithoutValidation(S3PayloadMode.ContentSha256Header, SigV4.StreamingPayload);
                        request.Headers.TryAddWithoutValidation("x-amz-decoded-content-length", small.Length.ToString(CultureInfo.InvariantCulture));
                        using (HttpResponseMessage put = await http.SendAsync(request, ct).ConfigureAwait(false))
                        {
                            await S3UploadModeCases.ExpectErrorAsync(put, 403, "SignatureDoesNotMatch", "a presigned PUT claiming STREAMING-AWS4-HMAC-SHA256-PAYLOAD", ct).ConfigureAwait(false);
                        }
                    }

                    await ExpectMissingAsync(s3, bucket, "presigned-streaming.bin", ct).ConfigureAwait(false);
                }

                listener.RecordObservableInstruments();
            }

            List<string> snapshot;
            lock (gate) snapshot = new List<string>(seen);
            Expect(snapshot, "warden_s3_chunk_signatures_total{operation=PutObject,outcome=verified}", "a verified upload is counted");
            Expect(snapshot, "warden_s3_chunk_signatures_total{operation=PutObject,outcome=failed}", "a refused upload is counted");
            Expect(snapshot, "warden_s3_chunk_signatures_total{operation=UploadPart,outcome=failed}", "a refused part is counted");
            Expect(snapshot, "warden_s3_chunk_signatures_total{operation=UploadPart,outcome=verified}", "a verified part is counted");
        }

        /// <summary>
        /// The AWS SDK for .NET's signed upload modes through Warden over HTTP, each recorded: at its defaults
        /// (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER</c>), with checksums off (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c>),
        /// and TransferUtility's multipart upload; every object byte for byte. Payload signing off
        /// (<c>STREAMING-UNSIGNED-PAYLOAD-TRAILER</c>) needs HTTPS and is the <c>UploadModes</c> case, over Warden's TLS
        /// listener.
        /// </summary>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task SdkModesAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-chunk-sdk" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@chunk-sdk.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);

                // Defaults and checksums off: PutObject, a 3-part multipart upload, and the reads, asserting the mode sent.
                await S3ChunkSignatureCases.SdkSignedModesAsync(h.S3Url, admin.Credential.AccessKey, admin.SecretKey, ct).ConfigureAwait(false);

                S3ChunkSignatureCases.ModeRecorder factory = new S3ChunkSignatureCases.ModeRecorder();
                AmazonS3Config config = new AmazonS3Config
                {
                    ServiceURL = h.S3Url,
                    ForcePathStyle = true,
                    UseHttp = true,
                    AuthenticationRegion = WardenHarness.S3Region,
                    MaxErrorRetry = 0,
                    HttpClientFactory = factory
                };

                using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials(admin.Credential.AccessKey, admin.SecretKey), config))
                {
                    await s3.PutBucketAsync("sdk-modes", ct).ConfigureAwait(false);
                    byte[] large = RandomNumberGenerator.GetBytes(12 * 1024 * 1024 + 5);
                    using (TransferUtility transfer = new TransferUtility(s3))
                    {
                        TransferUtilityUploadRequest upload = new TransferUtilityUploadRequest { BucketName = "sdk-modes", Key = "transfer", InputStream = new MemoryStream(large), PartSize = 5 * 1024 * 1024 };
                        await transfer.UploadAsync(upload, ct).ConfigureAwait(false);
                    }

                    await S3UploadModeCases.ExpectSdkBodyAsync(s3, "sdk-modes", "transfer", large, ct).ConfigureAwait(false);
                    Check.True(factory.Modes.Contains(SigV4.StreamingPayloadTrailer), "TransferUtility sent signed chunks with a trailer: " + String.Join(", ", factory.Modes.Distinct()));
                    await s3.DeleteObjectAsync("sdk-modes", "transfer", ct).ConfigureAwait(false);
                    await s3.DeleteBucketAsync("sdk-modes", ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// <c>DataPlane.S3Protocol.VerifyChunkSignatures</c> through <c>PUT /v1.0/settings</c>: on by default; off, a forged
        /// chunk signature is stored (only the seed signature is checked, as before S19.3) and a wrong seed signature is
        /// still refused; on again, the forged chunk is refused, live.
        /// </summary>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task SettingOffAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-chunk-off" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@chunk-off.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                string ak = admin.Credential.AccessKey;
                string sk = admin.SecretKey;
                Dictionary<string, string> bearer = WardenHarness.Bearer(await h.AdminTokenAsync(ct).ConfigureAwait(false), null);

                WardenRestReply read = await h.HttpAsync(HttpMethod.Get, h.ManagementUrl + "/v1.0/settings", bearer, null, ct).ConfigureAwait(false);
                using (JsonDocument doc = read.Json())
                {
                    Check.True(doc.RootElement.GetProperty("dataPlane").GetProperty("s3Protocol").GetProperty("verifyChunkSignatures").GetBoolean(), "verifyChunkSignatures defaults to true: " + read.Body);
                }

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("off", ct).ConfigureAwait(false);
                    byte[] small = RandomNumberGenerator.GetBytes(3000);
                    Func<byte[], byte[]> forge = b => S3ChunkSignatureCases.ForgeSignature(b, 1);
                    using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, "off", "forged", null, small, 1024, false, forge, ak, sk, null, ct).ConfigureAwait(false))
                    {
                        await S3UploadModeCases.ExpectErrorAsync(put, 403, "SignatureDoesNotMatch", "a forged chunk signature with the setting on", ct).ConfigureAwait(false);
                    }

                    List<string> applied = await PutSettingsAsync(h, bearer, "{\"dataPlane\":{\"s3Protocol\":{\"verifyChunkSignatures\":false}}}", ct).ConfigureAwait(false);
                    Check.True(applied.Contains("DataPlane.S3Protocol.VerifyChunkSignatures"), "verifyChunkSignatures applies live: " + String.Join(",", applied));
                    Check.False(h.Settings.DataPlane.S3Protocol.VerifyChunkSignatures, "the running settings changed");
                    using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, "off", "forged", null, small, 1024, false, forge, ak, sk, null, ct).ConfigureAwait(false))
                    {
                        await ExpectStatusAsync(put, 200, "a forged chunk signature with the setting off", ct).ConfigureAwait(false);
                    }

                    await S3UploadModeCases.ExpectSdkBodyAsync(s3, "off", "forged", small, ct).ConfigureAwait(false);
                    using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, "off", "seed", null, small, 1024, false, null, ak, "not-the-secret", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(403, (int)put.StatusCode, "a seed signature made with another secret is still refused: " + await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    }

                    applied = await PutSettingsAsync(h, bearer, "{\"dataPlane\":{\"s3Protocol\":{\"verifyChunkSignatures\":true}}}", ct).ConfigureAwait(false);
                    Check.True(applied.Contains("DataPlane.S3Protocol.VerifyChunkSignatures"), "turned back on live");
                    using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, "off", "forged-again", null, small, 1024, false, forge, ak, sk, null, ct).ConfigureAwait(false))
                    {
                        await S3UploadModeCases.ExpectErrorAsync(put, 403, "SignatureDoesNotMatch", "a forged chunk signature once on again", ct).ConfigureAwait(false);
                    }

                    await ExpectMissingAsync(s3, "off", "forged-again", ct).ConfigureAwait(false);
                    await s3.DeleteObjectAsync("off", "forged", ct).ConfigureAwait(false);
                    await s3.DeleteBucketAsync("off", ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// The bytes Warden holds while a chunk is checked count against <c>DataPlane.HookBufferBudgetBytes</c>: with a
        /// budget smaller than the filter's buffers, a signed streaming upload is refused with <c>503 SlowDown</c> and
        /// <c>Retry-After</c>, nothing is stored, and an upload without chunk signatures still works.
        /// </summary>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task BudgetAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = w => w.DataPlane.HookBufferBudgetBytes = 96 * 1024;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-chunk-budget" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@chunk-budget.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("budget", ct).ConfigureAwait(false);
                    byte[] payload = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
                    foreach (int size in new int[] { 3000, payload.Length })
                    {
                        byte[] body = payload.AsSpan(0, size).ToArray();
                        using (HttpResponseMessage put = await PutSignedAsync(http, h.S3Url, "budget", "held", null, body, 65536, true, null, admin.Credential.AccessKey, admin.SecretKey, null, ct).ConfigureAwait(false))
                        {
                            string xml = await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(503, (int)put.StatusCode, "a " + size + "-byte signed streaming upload over the hook buffer budget: " + xml);
                            Check.True(xml.Contains("<Code>SlowDown</Code>", StringComparison.Ordinal), "SlowDown: " + xml);
                            Check.Equal("1", HeaderOf(put, "Retry-After"), "Retry-After");
                        }
                    }

                    await ExpectMissingAsync(s3, "budget", "held", ct).ConfigureAwait(false);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = "budget", Key = "plain", ContentBody = "plain", UseChunkEncoding = false }, ct).ConfigureAwait(false);
                    await s3.DeleteObjectAsync("budget", "plain", ct).ConfigureAwait(false);
                    await s3.DeleteBucketAsync("budget", ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// A signed streaming <c>PutObject</c> signed by hand: the seed signature over the headers, each chunk chained from
        /// it (with <paramref name="chunkSecret"/> when given, to sign the chunks with another key), and for the trailer
        /// mode a CRC32 trailer with its signature.
        /// </summary>
        internal static async Task<HttpResponseMessage> PutSignedAsync(HttpClient http, string url, string bucket, string key, string? query, byte[] payload, int chunkSize, bool trailer, Func<byte[], byte[]>? tamper, string accessKey, string secretKey, string? origin, CancellationToken ct, string? chunkSecret = null)
        {
            Uri target = new Uri(url.TrimEnd('/') + "/" + bucket + "/" + key + (query != null ? "?" + query : ""));
            DateTime now = DateTime.UtcNow;
            Dictionary<string, string> extra = new Dictionary<string, string> { { "x-amz-decoded-content-length", payload.Length.ToString(CultureInfo.InvariantCulture) } };
            if (trailer) extra["x-amz-trailer"] = "x-amz-checksum-crc32";
            Dictionary<string, string> headers = S3RawSigner.SignHeaders("PUT", target, trailer ? SigV4.StreamingPayloadTrailer : SigV4.StreamingPayload, extra, accessKey, secretKey, WardenHarness.S3Region, now);
            string seed = S3RawSigner.SignatureOf(headers["Authorization"]);
            List<byte[]> chunks = new List<byte[]>();
            for (int offset = 0; offset < payload.Length; offset += chunkSize)
            {
                chunks.Add(payload.AsSpan(offset, Math.Min(chunkSize, payload.Length - offset)).ToArray());
            }

            string signing = chunkSecret ?? secretKey;
            byte[] body = trailer
                ? S3RawSigner.SignedChunkedTrailerBody(chunks, seed, signing, WardenHarness.S3Region, now, new List<string> { "x-amz-checksum-crc32:" + S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, payload) })
                : S3RawSigner.SignedChunkedBody(chunks, seed, signing, WardenHarness.S3Region, now, -1);
            if (tamper != null) body = tamper(body);

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, target))
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "aws-chunked");
                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                if (origin != null) request.Headers.TryAddWithoutValidation("Origin", origin);
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<WardenHarness> StartAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            return await WardenHarness.StartAsync(options, ct).ConfigureAwait(false);
        }

        private static MeterListener Listen(List<string> seen, object gate)
        {
            MeterListener listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == WardenTelemetry.SourceName && instrument.Name == WardenTelemetry.S3ChunkSignaturesTotal) l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
            {
                SortedDictionary<string, string> labels = new SortedDictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, object?> tag in tags) labels[tag.Key] = tag.Value?.ToString() ?? String.Empty;
                lock (gate) seen.Add(instrument.Name + "{" + String.Join(",", labels.Select(l => l.Key + "=" + l.Value)) + "}");
            });
            listener.Start();
            return listener;
        }

        private static void Expect(List<string> seen, string series, string label)
        {
            Check.True(seen.Contains(series), label + ": " + series + " (seen: " + String.Join("; ", new HashSet<string>(seen)) + ")");
        }

        private static async Task<List<string>> PutSettingsAsync(WardenHarness h, Dictionary<string, string> bearer, string json, CancellationToken ct)
        {
            WardenRestReply reply = await h.HttpAsync(HttpMethod.Put, h.ManagementUrl + "/v1.0/settings", bearer, new StringContent(json, Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
            Check.Equal(200, reply.Status, "PUT /v1.0/settings " + json + ": " + reply);
            List<string> applied = new List<string>();
            using (JsonDocument doc = reply.Json())
            {
                foreach (JsonElement field in doc.RootElement.GetProperty("appliedLive").EnumerateArray()) applied.Add(field.GetString() ?? String.Empty);
            }

            return applied;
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
                throw new InvalidOperationException("Assertion failed: " + key + " was stored");
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(404, (int)ex.StatusCode, key + " was not stored");
            }
        }

        private static string? HeaderOf(HttpResponseMessage response, string name)
        {
            if (response.Headers.TryGetValues(name, out IEnumerable<string>? values)) return String.Join(",", values);
            if (response.Content.Headers.TryGetValues(name, out IEnumerable<string>? content)) return String.Join(",", content);
            return null;
        }

        #endregion
    }
}
