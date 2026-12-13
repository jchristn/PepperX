namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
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
    using Touchstone.Core;

    /// <summary>
    /// Multipart checksums through Warden (S11 in <c>S3_IMPROVEMENTS_PLAN.md</c>): <c>x-amz-checksum-algorithm</c> and
    /// <c>x-amz-checksum-type</c> reach the node on <c>CreateMultipartUpload</c>; part checksums, <c>ListParts</c>, the
    /// <c>CompleteMultipartUpload</c> result (<c>COMPOSITE</c> and <c>FULL_OBJECT</c>), <c>400 InvalidPart</c> for a wrong
    /// part checksum, and a part read's checksum come back as on the node; TransferUtility at its defaults validates its
    /// download; a browser may send <c>x-amz-checksum-type</c> and read <c>x-amz-checksum-algorithm</c>. The case of
    /// <see cref="WardenS3EndToEndSuite"/> named <c>MultipartChecksums</c>.
    /// </summary>
    public static class WardenS3MultipartChecksumCases
    {
        #region Private-Members

        private const string Origin = "http://127.0.0.1:5173";
        private const string Bucket = "mpchecksums";
        private const int MiB = 1024 * 1024;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the case.
        /// </summary>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = w => w.Management.CorsOrigins = new List<string> { Origin };
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                int port = h.Settings.DataPlane.S3.Port;
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-mpchecksum" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@mpchecksum.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                byte[][] pieces = new byte[][] { RandomNumberGenerator.GetBytes(5 * MiB + 1), RandomNumberGenerator.GetBytes(5 * MiB), RandomNumberGenerator.GetBytes(999) };
                byte[] whole = pieces.SelectMany(p => p).ToArray();

                AmazonS3Config config = new AmazonS3Config
                {
                    ServiceURL = h.S3Url,
                    ForcePathStyle = true,
                    UseHttp = true,
                    AuthenticationRegion = WardenHarness.S3Region,
                    MaxErrorRetry = 0
                };

                using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials(admin.Credential.AccessKey, admin.SecretKey), config))
                using (TransferUtility transfer = new TransferUtility(s3))
                {
                    await s3.PutBucketAsync(Bucket, ct).ConfigureAwait(false);

                    // CRC32 COMPOSITE: part checksums listed and checked; the composite result and the part read's checksum.
                    List<string> crcs = pieces.Select(p => S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, p)).ToList();
                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = Bucket, Key = "composite", ChecksumAlgorithm = ChecksumAlgorithm.CRC32, ChecksumType = ChecksumType.COMPOSITE }, ct).ConfigureAwait(false);
                    Check.Equal("COMPOSITE", init.ChecksumType?.Value, "CreateMultipartUpload ChecksumType through Warden");
                    Check.Equal("CRC32", init.ChecksumAlgorithm?.Value, "CreateMultipartUpload ChecksumAlgorithm through Warden");
                    List<PartETag> parts = await UploadPartsAsync(s3, "composite", init.UploadId, pieces, ChecksumAlgorithm.CRC32, ct).ConfigureAwait(false);
                    Check.Equal(crcs[1], parts[1].ChecksumCRC32, "UploadPart returns the part's CRC32 through Warden");
                    ListPartsResponse listed = await s3.ListPartsAsync(new ListPartsRequest { BucketName = Bucket, Key = "composite", UploadId = init.UploadId }, ct).ConfigureAwait(false);
                    Check.Equal(crcs[2], listed.Parts[2].ChecksumCRC32, "ListParts reports part 3's CRC32 through Warden");
                    Check.Equal("COMPOSITE", listed.ChecksumType?.Value, "ListParts ChecksumType through Warden");

                    List<PartETag> wrong = parts.Select(p => new PartETag { PartNumber = p.PartNumber, ETag = p.ETag, ChecksumCRC32 = crcs[0] }).ToList();
                    try
                    {
                        await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = Bucket, Key = "composite", UploadId = init.UploadId, PartETags = wrong }, ct).ConfigureAwait(false);
                        throw new Exception("Assertion failed: a wrong part checksum was accepted through Warden");
                    }
                    catch (AmazonS3Exception ex)
                    {
                        Check.Equal(400, (int)ex.StatusCode, "a wrong part checksum: status");
                        Check.Equal("InvalidPart", ex.ErrorCode, "a wrong part checksum: " + ex.Message);
                    }

                    CompleteMultipartUploadResponse done = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = Bucket, Key = "composite", UploadId = init.UploadId, PartETags = parts }, ct).ConfigureAwait(false);
                    string composite = S3MultipartChecksum.Composite(S3ChecksumAlgorithmEnum.Crc32, crcs);
                    Check.Equal(composite, done.ChecksumCRC32, "CompleteMultipartUpload ChecksumCRC32 through Warden");
                    Check.Equal("COMPOSITE", done.ChecksumType?.Value, "CompleteMultipartUpload ChecksumType through Warden");
                    using (GetObjectResponse part = await s3.GetObjectAsync(new GetObjectRequest { BucketName = Bucket, Key = "composite", PartNumber = 2, ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false))
                    using (MemoryStream read = new MemoryStream())
                    {
                        await part.ResponseStream.CopyToAsync(read, ct).ConfigureAwait(false);
                        Check.True(read.ToArray().AsSpan().SequenceEqual(pieces[1]), "part 2 bytes (validated)");
                        Check.Equal(crcs[1], part.ChecksumCRC32, "a part read reports the part's CRC32 through Warden");
                    }

                    // CRC64NVME FULL_OBJECT: the combined checksum, validated on download.
                    InitiateMultipartUploadResponse full = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = Bucket, Key = "full", ChecksumAlgorithm = ChecksumAlgorithm.CRC64NVME }, ct).ConfigureAwait(false);
                    Check.Equal("FULL_OBJECT", full.ChecksumType?.Value, "CRC64NVME defaults to FULL_OBJECT through Warden");
                    List<PartETag> fullParts = await UploadPartsAsync(s3, "full", full.UploadId, pieces, ChecksumAlgorithm.CRC64NVME, ct).ConfigureAwait(false);
                    CompleteMultipartUploadResponse fullDone = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = Bucket, Key = "full", UploadId = full.UploadId, PartETags = fullParts }, ct).ConfigureAwait(false);
                    Check.Equal(S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, whole), fullDone.ChecksumCRC64NVME, "the combined CRC64NVME through Warden");
                    await ExpectValidatedAsync(s3, "full", whole, ct).ConfigureAwait(false);

                    // TransferUtility at its defaults.
                    await transfer.UploadAsync(new TransferUtilityUploadRequest { BucketName = Bucket, Key = "transfer", InputStream = new MemoryStream(whole), PartSize = 5 * MiB }, ct).ConfigureAwait(false);
                    await ExpectValidatedAsync(s3, "transfer", whole, ct).ConfigureAwait(false);
                }

                // A browser may send x-amz-checksum-type and read x-amz-checksum-algorithm.
                using (HttpRequestMessage preflight = new HttpRequestMessage(HttpMethod.Options, "http://127.0.0.1:" + port + "/" + Bucket + "/k?uploads"))
                {
                    preflight.Headers.TryAddWithoutValidation("Origin", Origin);
                    preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "POST");
                    using (HttpResponseMessage reply = await h.Http.SendAsync(preflight, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)reply.StatusCode, "preflight");
                        string allowed = reply.Headers.TryGetValues("Access-Control-Allow-Headers", out IEnumerable<string>? values) ? String.Join(",", values) : String.Empty;
                        foreach (string name in new string[] { "x-amz-checksum-algorithm", "x-amz-checksum-type" })
                        {
                            Check.True(allowed.Contains(name, StringComparison.OrdinalIgnoreCase), "the default preflight allows " + name + ": " + allowed);
                        }
                        string exposed = reply.Headers.TryGetValues("Access-Control-Expose-Headers", out IEnumerable<string>? exposedValues) ? String.Join(",", exposedValues) : String.Empty;
                        if (exposed.Length > 0) Check.True(exposed.Contains("x-amz-checksum-algorithm", StringComparison.OrdinalIgnoreCase), "x-amz-checksum-algorithm is exposed: " + exposed);
                    }
                }

                using (HttpRequestMessage create = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + port + "/" + Bucket + "/browser?uploads"))
                {
                    SigV4Request signed = new SigV4Request();
                    signed.Method = "POST";
                    signed.RawPath = "/" + Bucket + "/browser";
                    signed.RawQuery = "uploads";
                    Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    headers["Host"] = "127.0.0.1:" + port;
                    headers["x-amz-checksum-algorithm"] = "CRC32C";
                    headers["x-amz-checksum-type"] = "FULL_OBJECT";
                    signed.Headers = headers;
                    WardenS3Suite.SignHeader(signed, admin.Credential.AccessKey, admin.SecretKey, DateTime.UtcNow);
                    foreach (KeyValuePair<string, string> header in signed.Headers)
                    {
                        if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) create.Headers.Host = header.Value;
                        else create.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }

                    create.Headers.TryAddWithoutValidation("Origin", Origin);
                    using (HttpResponseMessage reply = await h.Http.SendAsync(create, ct).ConfigureAwait(false))
                    {
                        string xml = await reply.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(200, (int)reply.StatusCode, "CreateMultipartUpload from a browser origin: " + xml);
                        string exposed = reply.Headers.TryGetValues("Access-Control-Expose-Headers", out IEnumerable<string>? values) ? String.Join(",", values) : String.Empty;
                        Check.True(exposed.Contains("x-amz-checksum-algorithm", StringComparison.OrdinalIgnoreCase) && exposed.Contains("x-amz-checksum-type", StringComparison.OrdinalIgnoreCase), "the upload's checksum headers are exposed: " + exposed);
                        Check.Equal("CRC32C", reply.Headers.TryGetValues("x-amz-checksum-algorithm", out IEnumerable<string>? algorithm) ? algorithm.First() : null, "x-amz-checksum-algorithm came back through Warden");
                        Check.Equal("FULL_OBJECT", reply.Headers.TryGetValues("x-amz-checksum-type", out IEnumerable<string>? type) ? type.First() : null, "x-amz-checksum-type came back through Warden");
                    }
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<List<PartETag>> UploadPartsAsync(AmazonS3Client s3, string key, string uploadId, byte[][] pieces, ChecksumAlgorithm algorithm, CancellationToken ct)
        {
            List<PartETag> parts = new List<PartETag>();
            for (int i = 0; i < pieces.Length; i++)
            {
                UploadPartResponse up = await s3.UploadPartAsync(new UploadPartRequest { BucketName = Bucket, Key = key, UploadId = uploadId, PartNumber = i + 1, InputStream = new MemoryStream(pieces[i]), ChecksumAlgorithm = algorithm }, ct).ConfigureAwait(false);
                parts.Add(new PartETag { PartNumber = i + 1, ETag = up.ETag, ChecksumCRC32 = up.ChecksumCRC32, ChecksumCRC32C = up.ChecksumCRC32C, ChecksumCRC64NVME = up.ChecksumCRC64NVME, ChecksumSHA1 = up.ChecksumSHA1, ChecksumSHA256 = up.ChecksumSHA256 });
            }

            return parts;
        }

        private static async Task ExpectValidatedAsync(AmazonS3Client s3, string key, byte[] whole, CancellationToken ct)
        {
            using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = Bucket, Key = key, ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false))
            using (MemoryStream read = new MemoryStream())
            {
                await get.ResponseStream.CopyToAsync(read, ct).ConfigureAwait(false);
                Check.True(read.ToArray().AsSpan().SequenceEqual(whole), key + ": bytes (validated)");
            }
        }

        #endregion
    }
}
