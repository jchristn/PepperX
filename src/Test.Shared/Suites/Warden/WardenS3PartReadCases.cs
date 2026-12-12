namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using Amazon.S3.Transfer;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Part-aware reads through Warden (S14 in <c>S3_IMPROVEMENTS_PLAN.md</c>): <c>partNumber</c> is not a subresource, so
    /// <c>GetObject?partNumber</c> and <c>HeadObject?partNumber</c> stay <c>Object:Read</c> (a viewer may read parts);
    /// AWSSDK.S3 reads a 3-part object part by part and with <c>TransferUtility</c>'s part-based download, byte for
    /// byte; <c>416 InvalidPartNumber</c> and the <c>Range</c> refusal come back from the node; a presigned part read from a
    /// browser page can read <c>Content-Range</c> and <c>x-amz-mp-parts-count</c>; nothing is audited as a failure. The
    /// case of <see cref="WardenS3EndToEndSuite"/> named <c>PartReads</c>.
    /// </summary>
    public static class WardenS3PartReadCases
    {
        #region Private-Members

        private const string Origin = "http://127.0.0.1:5173";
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
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-parts" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@parts.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(tenant.Id, "viewer@parts.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);

                List<byte[]> parts = new List<byte[]> { Pattern(5 * MiB + 3, 1), Pattern(5 * MiB + 5, 2), Pattern(777, 3) };
                byte[] all = parts.SelectMany(p => p).ToArray();
                string etag;

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("parts", ct).ConfigureAwait(false);
                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = "parts", Key = "m" }, ct).ConfigureAwait(false);
                    List<PartETag> etags = new List<PartETag>();
                    for (int i = 0; i < parts.Count; i++)
                    {
                        UploadPartResponse up = await s3.UploadPartAsync(new UploadPartRequest { BucketName = "parts", Key = "m", UploadId = init.UploadId, PartNumber = i + 1, InputStream = new MemoryStream(parts[i]), PartSize = parts[i].Length }, ct).ConfigureAwait(false);
                        etags.Add(new PartETag(i + 1, up.ETag));
                    }
                    etag = (await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = "parts", Key = "m", UploadId = init.UploadId, PartETags = etags }, ct).ConfigureAwait(false)).ETag;
                }

                long failuresBefore = await h.FailuresAsync(null, ct).ConfigureAwait(false);
                using (AmazonS3Client s3 = h.S3Client(viewer))
                {
                    // Part by part, as a part-based downloader does: part 1 names the parts count.
                    using (MemoryStream whole = new MemoryStream())
                    {
                        int count = 0;
                        for (int n = 1; n == 1 || n <= count; n++)
                        {
                            using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = "parts", Key = "m", PartNumber = n }, ct).ConfigureAwait(false))
                            {
                                Check.Equal(HttpStatusCode.PartialContent, get.HttpStatusCode, "viewer GetObject PartNumber " + n + " through Warden");
                                Check.Equal(etag, get.ETag, "part " + n + ": the whole object's ETag");
                                if (n == 1) count = get.PartsCount ?? 0;
                                await get.ResponseStream.CopyToAsync(whole, ct).ConfigureAwait(false);
                            }
                        }
                        Check.Equal(3, count, "PartsCount through Warden");
                        Check.True(whole.ToArray().AsSpan().SequenceEqual(all), "the parts reassemble the object through Warden");
                    }

                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = "parts", Key = "m", PartNumber = 3 }, ct).ConfigureAwait(false);
                    Check.Equal(3, head.PartsCount ?? 0, "HeadObject PartNumber 3: PartsCount");
                    Check.Equal((long)parts[2].Length, head.ContentLength, "HeadObject PartNumber 3: ContentLength");

                    try
                    {
                        using (GetObjectResponse past = await s3.GetObjectAsync(new GetObjectRequest { BucketName = "parts", Key = "m", PartNumber = 4 }, ct).ConfigureAwait(false))
                        {
                        }
                        throw new InvalidOperationException("PartNumber 4 of 3 succeeded through Warden");
                    }
                    catch (AmazonS3Exception ex)
                    {
                        Check.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, ex.StatusCode, "PartNumber 4 through Warden: status");
                        Check.Equal("InvalidPartNumber", ex.ErrorCode, "PartNumber 4 through Warden: error code");
                    }

                    try
                    {
                        using (GetObjectResponse both = await s3.GetObjectAsync(new GetObjectRequest { BucketName = "parts", Key = "m", PartNumber = 1, ByteRange = new ByteRange(0, 9) }, ct).ConfigureAwait(false))
                        {
                        }
                        throw new InvalidOperationException("PartNumber with a range succeeded through Warden");
                    }
                    catch (AmazonS3Exception ex)
                    {
                        Check.Equal(HttpStatusCode.BadRequest, ex.StatusCode, "PartNumber with a range through Warden: status");
                        Check.Equal("InvalidRequest", ex.ErrorCode, "PartNumber with a range through Warden: error code");
                    }

                    string file = Path.Combine(Path.GetTempPath(), "pepperx-s14-warden-" + Guid.NewGuid().ToString("N") + ".bin");
                    try
                    {
                        using (TransferUtility transfer = new TransferUtility(s3))
                        {
                            await transfer.DownloadWithResponseAsync(new TransferUtilityDownloadRequest { BucketName = "parts", Key = "m", FilePath = file, MultipartDownloadType = MultipartDownloadType.PART }, ct).ConfigureAwait(false);
                        }
                        Check.True(File.ReadAllBytes(file).AsSpan().SequenceEqual(all), "TransferUtility part-based download through Warden: byte for byte");
                    }
                    finally
                    {
                        if (File.Exists(file)) File.Delete(file);
                    }

                    // A presigned part read from a browser page: the part headers are exposed to the script.
                    h.Settings.Management.CorsOrigins = new List<string> { Origin };
                    GetPreSignedUrlRequest presign = new GetPreSignedUrlRequest { BucketName = "parts", Key = "m", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP };
                    presign.PartNumber = 2;
                    string url = await s3.GetPreSignedURLAsync(presign).ConfigureAwait(false);
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        request.Headers.TryAddWithoutValidation("Origin", Origin);
                        using (HttpResponseMessage response = await h.Http.SendAsync(request, ct).ConfigureAwait(false))
                        {
                            Check.Equal(206, (int)response.StatusCode, "presigned GET ?partNumber=2 through Warden");
                            Check.Equal("bytes " + parts[0].Length + "-" + (parts[0].Length + parts[1].Length - 1) + "/" + all.Length, HeaderOf(response, "Content-Range"), "presigned part 2: Content-Range");
                            Check.Equal("3", HeaderOf(response, "x-amz-mp-parts-count"), "presigned part 2: x-amz-mp-parts-count");
                            Check.True((await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).AsSpan().SequenceEqual(parts[1]), "presigned part 2: its bytes");
                            string exposed = HeaderOf(response, "Access-Control-Expose-Headers") ?? String.Empty;
                            foreach (string header in new[] { "Content-Range", "x-amz-mp-parts-count", "ETag" })
                            {
                                Check.True(exposed.Contains(header, StringComparison.OrdinalIgnoreCase), "a page may read " + header + ": " + exposed);
                            }
                        }
                    }
                    h.Settings.Management.CorsOrigins = new List<string> { "*" };
                }

                // The 416 and 400 are the node's answers to authorized reads, not refusals Warden audits.
                Check.Equal(failuresBefore, await h.FailuresAsync(null, ct).ConfigureAwait(false), "no failure audit record for the part reads");
            }
        }

        #endregion

        #region Private-Methods

        private static byte[] Pattern(int length, int seed)
        {
            byte[] bytes = new byte[length];
            for (int i = 0; i < length; i++) bytes[i] = (byte)((i * 13 + seed * 101 + (i >> 12)) & 0xFF);
            return bytes;
        }

        private static string? HeaderOf(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            if (response.Content != null && response.Content.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            return null;
        }

        #endregion
    }
}
