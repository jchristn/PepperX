namespace PepperX.Sdk.ConsoleApp
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Uses PepperX through its S3 API with the AWS SDK for .NET (AWSSDK.S3): user metadata, content headers, and a SHA256
    /// checksum on <c>PutObject</c>; conditional writes as a lock and as compare and swap; a conditional read that answers
    /// <c>304</c>; a presigned GET URL; and, when a PepperX REST client is given, the same object read over REST (one
    /// namespace). Works against a bare node (any credentials) and through PepperX.Warden (a credential's access key and
    /// secret), path-style or virtual-hosted. Run it with <c>dotnet run -- s3</c>; the SDK's test harness runs the same
    /// code against a node and through Warden. Throws when PepperX does not behave as described.
    /// </summary>
    public static class S3Example
    {
        #region Public-Methods

        /// <summary>
        /// Run the example in a new, uniquely named bucket, which it deletes at the end.
        /// </summary>
        /// <param name="endpoint">S3 endpoint, for example <c>http://127.0.0.1:8001</c>; for virtual-hosted addressing a
        /// base domain the server knows, for example <c>http://s3.localhost:8001</c>.</param>
        /// <param name="accessKey">Access key: any value on an anonymous node; a Warden credential's access key through
        /// Warden.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="region">Signing region, for example <c>us-west-1</c>.</param>
        /// <param name="virtualHosted">True for virtual-hosted addressing (<c>bucket.host</c>); false for path-style.</param>
        /// <param name="output">Where to write what the example does.</param>
        /// <param name="rest">A PepperX REST client for the same namespace (the node itself, or Warden's REST data plane with
        /// the same credential), or null to skip the REST step.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="InvalidOperationException">PepperX did not behave as the example expects.</exception>
        public static async Task RunAsync(string endpoint, string accessKey, string secretKey, string region, bool virtualHosted, TextWriter output, PepperXRestClient? rest = null, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(endpoint)) throw new ArgumentNullException(nameof(endpoint));
            if (output == null) throw new ArgumentNullException(nameof(output));

            // 1. A client for PepperX S3: the endpoint, the region, and path-style unless asked for virtual-hosted.
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = endpoint,
                ForcePathStyle = !virtualHosted,
                UseHttp = endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase),
                AuthenticationRegion = region
            };

            string bucket = "s3example-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            output.WriteLine("S3 endpoint " + endpoint + " (" + (virtualHosted ? "virtual-hosted" : "path-style") + ", " + region + "), bucket " + bucket);

            using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config))
            {
                // 2. A bucket. Through Warden this provisions a container for the credential's tenant.
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, token).ConfigureAwait(false);
                try
                {
                    await WalkAsync(s3, bucket, output, rest, token).ConfigureAwait(false);
                }
                finally
                {
                    // 8. Clean up.
                    ListObjectsV2Response listed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, token).ConfigureAwait(false);
                    foreach (S3Object entry in listed.S3Objects ?? new List<S3Object>())
                    {
                        await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = entry.Key }, token).ConfigureAwait(false);
                    }

                    await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, token).ConfigureAwait(false);
                    output.WriteLine("Deleted the objects and the bucket");
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task WalkAsync(AmazonS3Client s3, string bucket, TextWriter output, PepperXRestClient? rest, CancellationToken token)
        {
            // 3. User metadata, content headers, and a SHA256 checksum the server verifies and stores.
            PutObjectRequest put = new PutObjectRequest
            {
                BucketName = bucket,
                Key = "report.txt",
                ContentBody = "Quarterly numbers",
                ContentType = "text/plain",
                ChecksumAlgorithm = ChecksumAlgorithm.SHA256
            };
            put.Metadata.Add("owner", "ada");
            put.Headers.ContentDisposition = "attachment; filename=\"report.txt\"";
            put.Headers.CacheControl = "max-age=3600";
            PutObjectResponse written = await s3.PutObjectAsync(put, token).ConfigureAwait(false);
            output.WriteLine("PutObject report.txt: ETag " + written.ETag + ", SHA256 " + written.ChecksumSHA256);

            GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "report.txt", ChecksumMode = ChecksumMode.ENABLED }, token).ConfigureAwait(false);
            output.WriteLine("HeadObject: owner=" + head.Metadata["owner"] + ", Content-Disposition " + head.Headers.ContentDisposition + ", Cache-Control " + head.Headers.CacheControl + ", SHA256 " + head.ChecksumSHA256);
            Expect(head.Metadata["owner"] == "ada", "HeadObject returns the user metadata");
            Expect(head.Headers.ContentDisposition == "attachment; filename=\"report.txt\"", "HeadObject returns Content-Disposition");
            Expect(head.Headers.CacheControl == "max-age=3600", "HeadObject returns Cache-Control");
            Expect(head.ChecksumSHA256 == written.ChecksumSHA256, "HeadObject returns the stored SHA256 checksum");

            using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "report.txt", ChecksumMode = ChecksumMode.ENABLED }, token).ConfigureAwait(false))
            using (StreamReader reader = new StreamReader(get.ResponseStream))
            {
                // With ChecksumMode enabled the SDK validates the body against the stored checksum while reading it.
                string body = await reader.ReadToEndAsync(token).ConfigureAwait(false);
                output.WriteLine("GetObject with checksum validation: \"" + body + "\"");
                Expect(body == "Quarterly numbers", "GetObject returns the body");
            }

            // 4. Conditional writes. If-None-Match: * creates only, so it works as a lock.
            await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "lock", ContentBody = "worker-1", IfNoneMatch = "*" }, token).ConfigureAwait(false);
            output.WriteLine("Lock acquired: PutObject lock with IfNoneMatch *");
            HttpStatusCode second = await StatusOfAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "lock", ContentBody = "worker-2", IfNoneMatch = "*" }, token)).ConfigureAwait(false);
            output.WriteLine("A second lock attempt: " + (int)second + " " + second);
            Expect(second == HttpStatusCode.PreconditionFailed, "a second IfNoneMatch * write is 412 PreconditionFailed");

            // Compare and swap: write only when the ETag is still the one read.
            PutObjectResponse counter = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "counter", ContentBody = "1" }, token).ConfigureAwait(false);
            GetObjectMetadataResponse counterHead = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "counter", ChecksumMode = ChecksumMode.ENABLED }, token).ConfigureAwait(false);
            output.WriteLine("PutObject counter with the SDK's default checksum: CRC32 " + counterHead.ChecksumCRC32 + " stored");
            Expect(!String.IsNullOrEmpty(counterHead.ChecksumCRC32), "an upload at the SDK's default checksum setting stores its CRC32");
            PutObjectResponse swapped = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "counter", ContentBody = "2", IfMatch = counter.ETag }, token).ConfigureAwait(false);
            output.WriteLine("Compare and swap: counter 1 -> 2 with IfMatch " + counter.ETag);
            HttpStatusCode stale = await StatusOfAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "counter", ContentBody = "3", IfMatch = counter.ETag }, token)).ConfigureAwait(false);
            output.WriteLine("The same stale ETag again: " + (int)stale + " " + stale);
            Expect(stale == HttpStatusCode.PreconditionFailed, "a stale IfMatch write is 412 PreconditionFailed");

            // 5. Conditional read. The AWS SDK raises 304 as an exception; treat it as "not modified".
            HttpStatusCode revalidated = await StatusOfAsync(async () =>
            {
                using (GetObjectResponse unused = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "counter", EtagToNotMatch = swapped.ETag }, token).ConfigureAwait(false))
                {
                }
            }).ConfigureAwait(false);
            output.WriteLine("GetObject with EtagToNotMatch (If-None-Match) of the current ETag: " + (int)revalidated + (revalidated == HttpStatusCode.NotModified ? ", not modified: keep the cached copy" : String.Empty));
            Expect(revalidated == HttpStatusCode.NotModified, "a GetObject with the current ETag in If-None-Match is 304");

            // 6. A presigned GET URL (SigV4), fetched with a plain HTTP client.
            string url = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest
            {
                BucketName = bucket,
                Key = "report.txt",
                Verb = HttpVerb.GET,
                Expires = DateTime.UtcNow.AddMinutes(5),
                Protocol = s3.Config.ServiceURL!.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? Protocol.HTTP : Protocol.HTTPS
            }).ConfigureAwait(false);
            using (HttpClient http = new HttpClient())
            {
                string fetched = await http.GetStringAsync(url, token).ConfigureAwait(false);
                output.WriteLine("Presigned GET: \"" + fetched + "\"");
                Expect(fetched == "Quarterly numbers", "the presigned URL returns the body");
            }

            // 7. One namespace: the S3-written object read with the PepperX REST client.
            if (rest == null)
            {
                output.WriteLine("PepperX REST step skipped (no REST client configured)");
                return;
            }

            ObjectReadResult? read = await rest.ReadObjectAsync(bucket, "report.txt", token).ConfigureAwait(false);
            ObjectMetadata? metadata = await rest.ReadObjectMetadataAsync(bucket, "report.txt", token).ConfigureAwait(false);
            Expect(read != null && metadata != null, "the PepperX REST client reads the S3-written object");
            output.WriteLine("PepperX REST read: UserMetadata owner=" + (read!.UserMetadata.TryGetValue("owner", out string? owner) ? owner : "(none)")
                + ", ContentDisposition " + read.ContentDisposition + ", checksum " + metadata!.ChecksumAlgorithm + " " + metadata.ChecksumValue);
            Expect(owner == "ada", "REST returns the S3 user metadata");
            Expect(read.ContentDisposition == "attachment; filename=\"report.txt\"", "REST returns the S3 Content-Disposition");
            Expect(metadata.ChecksumAlgorithm == "Sha256" && metadata.ChecksumValue == written.ChecksumSHA256, "the metadata route returns the S3 SHA256 checksum");
        }

        private static async Task<HttpStatusCode> StatusOfAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                return HttpStatusCode.OK;
            }
            catch (AmazonS3Exception ex)
            {
                return ex.StatusCode;
            }
        }

        private static void Expect(bool condition, string what)
        {
            if (!condition) throw new InvalidOperationException("S3 example: expected " + what + ".");
        }

        #endregion
    }
}
