namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using Touchstone.Core;

    /// <summary>
    /// S3 user metadata, content headers, and <c>response-*</c> overrides on a node (S08 in
    /// <c>S3_IMPROVEMENTS_PLAN.md</c>): PutObject, CreateMultipartUpload, and CopyObject store them, GetObject and
    /// HeadObject return them (of the version asked for), the overrides replace them on one response, and the limits
    /// refuse before anything is written. Part of <see cref="S3ProtocolSuite"/>, so it runs in Durable and Memory mode.
    /// </summary>
    public static class S3ObjectHeadersCases
    {
        private const string SuiteId = "S3Protocol";
        private const string EnvelopeType = "application/vnd.pepperx.value+json";

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Test cases.</returns>
        public static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "UserMetadataRoundTrip", "PutObject stores x-amz-meta-* and the content headers; GetObject and HeadObject return them, names lowercase", ct => WithBucketAsync(RoundTripAsync, ct)),
                new TestCaseDescriptor(SuiteId, "UserMetadataMultipart", "CreateMultipartUpload carries user metadata and content headers to the completed object", ct => WithBucketAsync(MultipartAsync, ct)),
                new TestCaseDescriptor(SuiteId, "UserMetadataCopy", "CopyObject COPY keeps the source's user metadata and content headers; REPLACE takes the request's", ct => WithBucketAsync(CopyAsync, ct)),
                new TestCaseDescriptor(SuiteId, "UserMetadataVersions", "Each version keeps its own user metadata: GetObject and HeadObject by versionId, and CopyObject from a version", ct => WithBucketAsync(VersionsAsync, ct)),
                new TestCaseDescriptor(SuiteId, "ResponseOverrides", "response-* parameters override the response headers on GetObject, a ranged GetObject, HeadObject, and a presigned URL", ct => WithBucketAsync(OverridesAsync, ct)),
                new TestCaseDescriptor(SuiteId, "UserMetadataLimits", "Over 2 KB is 400 MetadataTooLarge, a reserved name is 400 InvalidArgument, a structured value refuses every header but the Cache-Control and Expires request directives (ignored) naming it, and nothing is written", ct => WithBucketAsync(LimitsAsync, ct))
            };
        }

        private static async Task RoundTripAsync(string bucket, AmazonS3Client s3, CancellationToken ct)
        {
            byte[] plain = Encoding.UTF8.GetBytes("compressed payload, PepperX");
            byte[] gzipped = Gzip(plain);
            PutObjectRequest put = new PutObjectRequest { BucketName = bucket, Key = "doc.txt.gz", InputStream = new MemoryStream(gzipped), ContentType = "text/plain" };
            put.Metadata.Add("Mtime", "1700000000.5");
            put.Metadata.Add("owner", "ada lovelace");
            put.Metadata.Add("pepperx-ttl-seconds", "900");
            put.Headers.ContentDisposition = "attachment; filename=\"doc.txt\"";
            put.Headers.ContentEncoding = "gzip";
            put.Headers.CacheControl = "max-age=60";
            put.Headers["Content-Language"] = "en-GB";
            put.Headers["Expires"] = "Wed, 21 Oct 2037 07:28:00 GMT";
            await s3.PutObjectAsync(put, ct).ConfigureAwait(false);

            GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(bucket, "doc.txt.gz", ct).ConfigureAwait(false);
            Check.Equal("1700000000.5", head.Metadata["x-amz-meta-mtime"], "HeadObject user metadata (name lowercased)");
            Check.Equal("ada lovelace", head.Metadata["x-amz-meta-owner"], "HeadObject second user metadata");
            Check.Equal("attachment; filename=\"doc.txt\"", head.Headers.ContentDisposition, "HeadObject Content-Disposition");
            Check.Equal("gzip", head.Headers.ContentEncoding, "HeadObject Content-Encoding (aws-chunked removed)");
            Check.Equal("max-age=60", head.Headers.CacheControl, "HeadObject Cache-Control");
            Check.Equal("text/plain", head.Headers.ContentType, "HeadObject Content-Type unchanged");
            Check.Equal((long)gzipped.Length, head.ContentLength, "HeadObject length");
            Check.True(head.Metadata.Keys.Contains("x-amz-meta-pepperx-expires-utc"), "the TTL set the expiry");
            Check.False(head.Metadata.Keys.Contains("x-amz-meta-pepperx-ttl-seconds"), "the TTL header is not stored as user metadata");

            using (GetObjectResponse get = await s3.GetObjectAsync(bucket, "doc.txt.gz", ct).ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                await get.ResponseStream.CopyToAsync(ms, ct).ConfigureAwait(false);
                Check.True(ms.ToArray().AsSpan().SequenceEqual(gzipped), "GetObject returns the stored bytes, not decoded");
                Check.Equal("1700000000.5", get.Metadata["x-amz-meta-mtime"], "GetObject user metadata");
                Check.Equal("attachment; filename=\"doc.txt\"", get.Headers.ContentDisposition, "GetObject Content-Disposition");
                Check.Equal("gzip", get.Headers.ContentEncoding, "GetObject Content-Encoding");
                Check.Equal("max-age=60", get.Headers.CacheControl, "GetObject Cache-Control");
            }

            // Raw HTTP: the header names and every content header as the client sees them; a value the client sent RFC
            // 2047 encoded comes back as sent.
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            using (HttpClient http = new HttpClient())
            {
                string encoded = "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("Zoë")) + "?=";
                using (HttpRequestMessage raw = new HttpRequestMessage(HttpMethod.Put, server.S3ServiceUrl + "/" + bucket + "/raw"))
                {
                    raw.Content = new ByteArrayContent(Encoding.UTF8.GetBytes("raw"));
                    raw.Headers.TryAddWithoutValidation("X-Amz-Meta-Author", encoded);
                    raw.Content.Headers.TryAddWithoutValidation("Content-Language", "fr");
                    raw.Content.Headers.TryAddWithoutValidation("Expires", "not a date");
                    using (HttpResponseMessage written = await http.SendAsync(raw, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)written.StatusCode, "raw put");
                    }
                }

                using (HttpResponseMessage read = await http.GetAsync(server.S3ServiceUrl + "/" + bucket + "/doc.txt.gz", ct).ConfigureAwait(false))
                {
                    Check.Equal("1700000000.5", Header(read, "x-amz-meta-mtime"), "raw x-amz-meta-mtime");
                    Check.Equal("en-GB", Header(read, "Content-Language"), "raw Content-Language");
                    Check.Equal("Wed, 21 Oct 2037 07:28:00 GMT", Header(read, "Expires"), "raw Expires");
                    Check.True(read.Headers.Concat(read.Content.Headers).Any(h => String.Equals(h.Key, "x-amz-meta-mtime", StringComparison.Ordinal)), "the name is sent lowercase");
                }

                using (HttpResponseMessage read = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, server.S3ServiceUrl + "/" + bucket + "/raw"), ct).ConfigureAwait(false))
                {
                    Check.Equal(encoded, Header(read, "x-amz-meta-author"), "an RFC 2047 value is returned as sent");
                    Check.Equal("fr", Header(read, "Content-Language"), "raw Content-Language on HEAD");
                    Check.Equal("not a date", Header(read, "Expires"), "Expires is stored verbatim");
                    Check.Equal(null, Header(read, "Content-Disposition"), "no Content-Disposition when none was set");
                }
            }

            // A later PutObject without them replaces the object, and its headers with it.
            await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "doc.txt.gz", ContentBody = "plain" }, ct).ConfigureAwait(false);
            GetObjectMetadataResponse after = await s3.GetObjectMetadataAsync(bucket, "doc.txt.gz", ct).ConfigureAwait(false);
            Check.False(after.Metadata.Keys.Contains("x-amz-meta-mtime"), "an overwrite drops the old user metadata");
            Check.Equal(null, after.Headers.ContentDisposition, "an overwrite drops the old Content-Disposition");
        }

        private static async Task MultipartAsync(string bucket, AmazonS3Client s3, CancellationToken ct)
        {
            InitiateMultipartUploadRequest init = new InitiateMultipartUploadRequest { BucketName = bucket, Key = "big.bin", ContentType = "application/x-big" };
            init.Metadata.Add("mtime", "1700000001");
            init.Headers.ContentDisposition = "inline";
            init.Headers.CacheControl = "no-store";
            InitiateMultipartUploadResponse started = await s3.InitiateMultipartUploadAsync(init, ct).ConfigureAwait(false);
            byte[] part = Encoding.UTF8.GetBytes("one part is enough");
            UploadPartResponse uploaded = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "big.bin", UploadId = started.UploadId, PartNumber = 1, InputStream = new MemoryStream(part) }, ct).ConfigureAwait(false);
            CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = "big.bin", UploadId = started.UploadId };
            complete.AddPartETags(new List<PartETag> { new PartETag(1, uploaded.ETag) });
            await s3.CompleteMultipartUploadAsync(complete, ct).ConfigureAwait(false);

            GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(bucket, "big.bin", ct).ConfigureAwait(false);
            Check.Equal("1700000001", head.Metadata["x-amz-meta-mtime"], "multipart user metadata");
            Check.Equal("inline", head.Headers.ContentDisposition, "multipart Content-Disposition");
            Check.Equal("no-store", head.Headers.CacheControl, "multipart Cache-Control");
            Check.Equal("application/x-big", head.Headers.ContentType, "multipart Content-Type");

            InitiateMultipartUploadRequest tooBig = new InitiateMultipartUploadRequest { BucketName = bucket, Key = "nope.bin" };
            tooBig.Metadata.Add("big", new string('x', 2100));
            await ExpectErrorAsync(() => s3.InitiateMultipartUploadAsync(tooBig, ct), 400, "MetadataTooLarge", "multipart over 2 KB").ConfigureAwait(false);
            ListMultipartUploadsResponse uploads = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket }, ct).ConfigureAwait(false);
            Check.Equal(0, uploads.MultipartUploads?.Count ?? 0, "the refused upload was not started");
        }

        private static async Task CopyAsync(string bucket, AmazonS3Client s3, CancellationToken ct)
        {
            PutObjectRequest put = new PutObjectRequest { BucketName = bucket, Key = "src", ContentBody = "copy me", ContentType = "text/plain" };
            put.Metadata.Add("mtime", "1700000002");
            put.Headers.ContentDisposition = "attachment";
            put.Headers.CacheControl = "max-age=5";
            await s3.PutObjectAsync(put, ct).ConfigureAwait(false);

            await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "kept" }, ct).ConfigureAwait(false);
            GetObjectMetadataResponse kept = await s3.GetObjectMetadataAsync(bucket, "kept", ct).ConfigureAwait(false);
            Check.Equal("1700000002", kept.Metadata["x-amz-meta-mtime"], "COPY keeps user metadata");
            Check.Equal("attachment", kept.Headers.ContentDisposition, "COPY keeps Content-Disposition");
            Check.Equal("max-age=5", kept.Headers.CacheControl, "COPY keeps Cache-Control");

            CopyObjectRequest replace = new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "replaced", MetadataDirective = S3MetadataDirective.REPLACE, ContentType = "text/x-new" };
            replace.Metadata.Add("color", "blue");
            replace.Headers.ContentLanguage = "de";
            await s3.CopyObjectAsync(replace, ct).ConfigureAwait(false);
            GetObjectMetadataResponse replaced = await s3.GetObjectMetadataAsync(bucket, "replaced", ct).ConfigureAwait(false);
            Check.Equal("blue", replaced.Metadata["x-amz-meta-color"], "REPLACE takes the request's user metadata");
            Check.False(replaced.Metadata.Keys.Contains("x-amz-meta-mtime"), "REPLACE drops the source's user metadata");
            Check.Equal(null, replaced.Headers.ContentDisposition, "REPLACE drops the source's Content-Disposition");
            Check.Equal("de", replaced.Headers.ContentLanguage, "REPLACE takes the request's Content-Language");

            // A self-copy with REPLACE is how a client changes metadata in place.
            CopyObjectRequest self = new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "src", MetadataDirective = S3MetadataDirective.REPLACE, ContentType = "text/plain" };
            self.Metadata.Add("mtime", "1700000099");
            await s3.CopyObjectAsync(self, ct).ConfigureAwait(false);
            GetObjectMetadataResponse changed = await s3.GetObjectMetadataAsync(bucket, "src", ct).ConfigureAwait(false);
            Check.Equal("1700000099", changed.Metadata["x-amz-meta-mtime"], "self-copy REPLACE changes the user metadata");
            Check.Equal(null, changed.Headers.CacheControl, "and its content headers");

            CopyObjectRequest tooBig = new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "big", MetadataDirective = S3MetadataDirective.REPLACE };
            tooBig.Metadata.Add("big", new string('x', 2100));
            await ExpectErrorAsync(() => s3.CopyObjectAsync(tooBig, ct), 400, "MetadataTooLarge", "copy over 2 KB").ConfigureAwait(false);
            Check.False(await ExistsAsync(s3, bucket, "big", ct).ConfigureAwait(false), "the refused copy wrote nothing");
        }

        private static async Task VersionsAsync(string bucket, AmazonS3Client s3, CancellationToken ct)
        {
            await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } }, ct).ConfigureAwait(false);
            PutObjectRequest first = new PutObjectRequest { BucketName = bucket, Key = "doc", ContentBody = "v1" };
            first.Metadata.Add("rev", "one");
            first.Headers.ContentDisposition = "attachment; filename=\"v1.txt\"";
            string v1 = (await s3.PutObjectAsync(first, ct).ConfigureAwait(false)).VersionId;
            PutObjectRequest second = new PutObjectRequest { BucketName = bucket, Key = "doc", ContentBody = "v2" };
            second.Metadata.Add("rev", "two");
            await s3.PutObjectAsync(second, ct).ConfigureAwait(false);

            Check.Equal("two", (await s3.GetObjectMetadataAsync(bucket, "doc", ct).ConfigureAwait(false)).Metadata["x-amz-meta-rev"], "current version's metadata");
            GetObjectMetadataResponse old = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "doc", VersionId = v1 }, ct).ConfigureAwait(false);
            Check.Equal("one", old.Metadata["x-amz-meta-rev"], "HeadObject by versionId: that version's metadata");
            Check.Equal("attachment; filename=\"v1.txt\"", old.Headers.ContentDisposition, "HeadObject by versionId: that version's Content-Disposition");
            using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "doc", VersionId = v1 }, ct).ConfigureAwait(false))
            {
                Check.Equal("one", get.Metadata["x-amz-meta-rev"], "GetObject by versionId");
                Check.Equal("attachment; filename=\"v1.txt\"", get.Headers.ContentDisposition, "GetObject by versionId: Content-Disposition");
            }

            using (GetObjectResponse ranged = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "doc", VersionId = v1, ByteRange = new ByteRange(0, 0) }, ct).ConfigureAwait(false))
            {
                Check.Equal("one", ranged.Metadata["x-amz-meta-rev"], "ranged GetObject by versionId");
            }

            await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "doc", SourceVersionId = v1, DestinationBucket = bucket, DestinationKey = "restored" }, ct).ConfigureAwait(false);
            GetObjectMetadataResponse restored = await s3.GetObjectMetadataAsync(bucket, "restored", ct).ConfigureAwait(false);
            Check.Equal("one", restored.Metadata["x-amz-meta-rev"], "CopyObject from a version carries its metadata");
            Check.Equal("attachment; filename=\"v1.txt\"", restored.Headers.ContentDisposition, "and its Content-Disposition");
        }

        private static async Task OverridesAsync(string bucket, AmazonS3Client s3, CancellationToken ct)
        {
            PutObjectRequest put = new PutObjectRequest { BucketName = bucket, Key = "report.csv", ContentBody = "a,b\n1,2\n", ContentType = "text/csv" };
            put.Headers.ContentDisposition = "inline";
            put.Headers.CacheControl = "max-age=60";
            await s3.PutObjectAsync(put, ct).ConfigureAwait(false);

            GetObjectRequest request = new GetObjectRequest { BucketName = bucket, Key = "report.csv" };
            request.ResponseHeaderOverrides.ContentDisposition = "attachment; filename=\"report 2026.csv\"";
            request.ResponseHeaderOverrides.ContentType = "application/octet-stream";
            request.ResponseHeaderOverrides.CacheControl = "no-cache";
            request.ResponseHeaderOverrides.ContentLanguage = "en";
            request.ResponseHeaderOverrides.Expires = "Thu, 01 Jan 2037 00:00:00 GMT";
            request.ResponseHeaderOverrides.ContentEncoding = "identity";
            using (GetObjectResponse get = await s3.GetObjectAsync(request, ct).ConfigureAwait(false))
            {
                Check.Equal("attachment; filename=\"report 2026.csv\"", get.Headers.ContentDisposition, "response-content-disposition");
                Check.Equal("application/octet-stream", get.Headers.ContentType, "response-content-type");
                Check.Equal("no-cache", get.Headers.CacheControl, "response-cache-control");
                Check.Equal("en", get.Headers.ContentLanguage, "response-content-language");
                Check.Equal("identity", get.Headers.ContentEncoding, "response-content-encoding");
            }

            using (GetObjectResponse plain = await s3.GetObjectAsync(bucket, "report.csv", ct).ConfigureAwait(false))
            {
                Check.Equal("inline", plain.Headers.ContentDisposition, "an override applies to one response only");
                Check.Equal("text/csv", plain.Headers.ContentType, "stored content type");
            }

            // A presigned link that downloads with the requested file name (S08 acceptance).
            GetPreSignedUrlRequest presign = new GetPreSignedUrlRequest { BucketName = bucket, Key = "report.csv", Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP };
            presign.ResponseHeaderOverrides.ContentDisposition = "attachment; filename=\"q4.csv\"";
            string url = await s3.GetPreSignedURLAsync(presign).ConfigureAwait(false);
            using (HttpClient http = new HttpClient())
            {
                using (HttpResponseMessage link = await http.GetAsync(url, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)link.StatusCode, "presigned GET");
                    Check.Equal("attachment; filename=\"q4.csv\"", Header(link, "Content-Disposition"), "presigned download file name");
                    Check.Equal("a,b\n1,2\n", await link.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "presigned body");
                }

                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string objectUrl = server.S3ServiceUrl + "/" + bucket + "/report.csv";
                using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, objectUrl + "?response-content-disposition=attachment&response-content-type=text%2Fplain"))
                using (HttpResponseMessage headed = await http.SendAsync(head, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)headed.StatusCode, "HEAD with overrides");
                    Check.Equal("attachment", Header(headed, "Content-Disposition"), "HEAD response-content-disposition: " + headed.Headers + headed.Content.Headers);
                    Check.Equal("text/plain", headed.Content.Headers.ContentType?.MediaType, "HEAD response-content-type");
                }

                using (HttpRequestMessage ranged = new HttpRequestMessage(HttpMethod.Get, objectUrl + "?response-cache-control=private"))
                {
                    ranged.Headers.TryAddWithoutValidation("Range", "bytes=0-2");
                    using (HttpResponseMessage partial = await http.SendAsync(ranged, ct).ConfigureAwait(false))
                    {
                        Check.Equal(206, (int)partial.StatusCode, "ranged GET with an override");
                        Check.Equal("private", Header(partial, "Cache-Control"), "ranged response-cache-control");
                        Check.Equal("a,b", await partial.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "range body");
                    }
                }

                using (HttpResponseMessage injected = await http.GetAsync(objectUrl + "?response-content-disposition=a%0D%0AX-Evil%3A%201", ct).ConfigureAwait(false))
                {
                    string xml = await injected.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(400, (int)injected.StatusCode, "a control character in an override is refused: " + xml);
                    Check.True(xml.Contains("<Code>InvalidArgument</Code>"), "InvalidArgument: " + xml);
                    Check.Equal(null, Header(injected, "X-Evil"), "no header was split");
                }
            }
        }

        private static async Task LimitsAsync(string bucket, AmazonS3Client s3, CancellationToken ct)
        {
            // Exactly at the limit (names and values in UTF-8 bytes) is accepted; one byte over is refused.
            PutObjectRequest atLimit = new PutObjectRequest { BucketName = bucket, Key = "edge", ContentBody = "x" };
            atLimit.Metadata.Add("k", new string('v', 2047));
            await s3.PutObjectAsync(atLimit, ct).ConfigureAwait(false);
            Check.Equal(2047, (await s3.GetObjectMetadataAsync(bucket, "edge", ct).ConfigureAwait(false)).Metadata["x-amz-meta-k"].Length, "2 KB of metadata is accepted");

            PutObjectRequest over = new PutObjectRequest { BucketName = bucket, Key = "edge", ContentBody = "changed" };
            over.Metadata.Add("k", new string('v', 2048));
            await ExpectErrorAsync(() => s3.PutObjectAsync(over, ct), 400, "MetadataTooLarge", "one byte over 2 KB").ConfigureAwait(false);
            using (GetObjectResponse unchanged = await s3.GetObjectAsync(bucket, "edge", ct).ConfigureAwait(false))
            using (StreamReader reader = new StreamReader(unchanged.ResponseStream))
            {
                Check.Equal("x", await reader.ReadToEndAsync(ct).ConfigureAwait(false), "the refused overwrite changed nothing");
            }

            PutObjectRequest reserved = new PutObjectRequest { BucketName = bucket, Key = "reserved", ContentBody = "x" };
            reserved.Metadata.Add("pepperx-anything", "1");
            await ExpectErrorAsync(() => s3.PutObjectAsync(reserved, ct), 400, "InvalidArgument", "a reserved pepperx- name").ConfigureAwait(false);
            Check.False(await ExistsAsync(s3, bucket, "reserved", ct).ConfigureAwait(false), "the refused put wrote nothing");

            // An output-only name a client copied from a HeadObject is ignored, not refused.
            PutObjectRequest echoed = new PutObjectRequest { BucketName = bucket, Key = "echoed", ContentBody = "x" };
            echoed.Metadata.Add("pepperx-value-type", "String");
            await s3.PutObjectAsync(echoed, ct).ConfigureAwait(false);
            Check.Equal("String", (await s3.GetObjectMetadataAsync(bucket, "echoed", ct).ConfigureAwait(false)).Metadata["x-amz-meta-pepperx-value-type"], "value type is still PepperX's own");

            // D9: a structured value takes none of these headers.
            string envelope = "{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\"}}";
            PutObjectRequest structured = new PutObjectRequest { BucketName = bucket, Key = "h", ContentBody = envelope, ContentType = EnvelopeType };
            structured.Metadata.Add("color", "red");
            AmazonS3Exception refused = await ExpectErrorAsync(() => s3.PutObjectAsync(structured, ct), 400, "InvalidArgument", "structured with user metadata").ConfigureAwait(false);
            Check.True(refused.Message.Contains("x-amz-meta-color", StringComparison.OrdinalIgnoreCase), "the refusal names the header: " + refused.Message);
            PutObjectRequest disposition = new PutObjectRequest { BucketName = bucket, Key = "h", ContentBody = envelope, ContentType = EnvelopeType };
            disposition.Headers.ContentDisposition = "attachment";
            refused = await ExpectErrorAsync(() => s3.PutObjectAsync(disposition, ct), 400, "InvalidArgument", "structured with Content-Disposition").ConfigureAwait(false);
            Check.True(refused.Message.Contains("Content-Disposition", StringComparison.Ordinal), "the refusal names Content-Disposition: " + refused.Message);
            Check.False(await ExistsAsync(s3, bucket, "h", ct).ConfigureAwait(false), "no structured value was written");

            // Cache-Control and Expires are request directives clients send on their own (Postman and Newman send
            // Cache-Control: no-cache): a structured write ignores them, neither refusing nor storing them.
            PutObjectRequest directives = new PutObjectRequest { BucketName = bucket, Key = "directives", ContentBody = envelope, ContentType = EnvelopeType };
            directives.Headers.CacheControl = "no-cache";
            directives.Headers["Expires"] = "Thu, 01 Jan 2099 00:00:00 GMT";
            await s3.PutObjectAsync(directives, ct).ConfigureAwait(false);
            GetObjectMetadataResponse directivesHead = await s3.GetObjectMetadataAsync(bucket, "directives", ct).ConfigureAwait(false);
            Check.True(String.IsNullOrEmpty(directivesHead.Headers.CacheControl), "Cache-Control not stored on a structured value: " + directivesHead.Headers.CacheControl);
            Check.True(String.IsNullOrEmpty(directivesHead.Headers["Expires"]), "Expires not stored on a structured value");
            await s3.DeleteObjectAsync(bucket, "directives", ct).ConfigureAwait(false);
            PutObjectRequest directivesAndLanguage = new PutObjectRequest { BucketName = bucket, Key = "h", ContentBody = envelope, ContentType = EnvelopeType };
            directivesAndLanguage.Headers.CacheControl = "no-cache";
            directivesAndLanguage.Headers.ContentLanguage = "en";
            refused = await ExpectErrorAsync(() => s3.PutObjectAsync(directivesAndLanguage, ct), 400, "InvalidArgument", "structured with Content-Language and Cache-Control").ConfigureAwait(false);
            Check.True(refused.Message.Contains("Content-Language", StringComparison.Ordinal), "the refusal names Content-Language: " + refused.Message);
            Check.False(await ExistsAsync(s3, bucket, "h", ct).ConfigureAwait(false), "still no structured value was written");

            await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "h", ContentBody = envelope, ContentType = EnvelopeType }, ct).ConfigureAwait(false);
            CopyObjectRequest structuredReplace = new CopyObjectRequest { SourceBucket = bucket, SourceKey = "h", DestinationBucket = bucket, DestinationKey = "h2", MetadataDirective = S3MetadataDirective.REPLACE, ContentType = EnvelopeType };
            structuredReplace.Metadata.Add("color", "red");
            await ExpectErrorAsync(() => s3.CopyObjectAsync(structuredReplace, ct), 400, "InvalidArgument", "structured copy with REPLACE user metadata").ConfigureAwait(false);
            Check.False(await ExistsAsync(s3, bucket, "h2", ct).ConfigureAwait(false), "the refused structured copy wrote nothing");
        }

        private static async Task WithBucketAsync(Func<string, AmazonS3Client, CancellationToken, Task> body, CancellationToken ct)
        {
            string bucket = DbTest.NewContainerName();
            using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
            {
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                try
                {
                    await body(bucket, s3, ct).ConfigureAwait(false);
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        private static async Task<AmazonS3Exception> ExpectErrorAsync(Func<Task> action, int status, string code, string label)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, (int)ex.StatusCode, label + ": status (" + ex.ErrorCode + ": " + ex.Message + ")");
                Check.Equal(code, ex.ErrorCode, label + ": code");
                return ex;
            }

            throw new InvalidOperationException(label + ": expected " + code + " but the request succeeded");
        }

        private static async Task<bool> ExistsAsync(AmazonS3Client s3, string bucket, string key, CancellationToken ct)
        {
            try
            {
                await s3.GetObjectMetadataAsync(bucket, key, ct).ConfigureAwait(false);
                return true;
            }
            catch (AmazonS3Exception ex) when ((int)ex.StatusCode == 404)
            {
                return false;
            }
        }

        private static string? Header(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            if (response.Content.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            return null;
        }

        private static byte[] Gzip(byte[] data)
        {
            using (MemoryStream output = new MemoryStream())
            {
                using (GZipStream gzip = new GZipStream(output, CompressionLevel.Optimal, true))
                {
                    gzip.Write(data, 0, data.Length);
                }

                return output.ToArray();
            }
        }
    }
}
