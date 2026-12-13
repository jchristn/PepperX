namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using Amazon.S3.Transfer;
    using Touchstone.Core;

    /// <summary>
    /// Part-aware reads on a node (S14 in <c>S3_IMPROVEMENTS_PLAN.md</c>): <c>GetObject?partNumber=N</c> and
    /// <c>HeadObject?partNumber=N</c> answer <c>206</c> with the part's <c>Content-Range</c> and length and
    /// <c>x-amz-mp-parts-count</c>; a single-part object has only part 1; a part past the last is
    /// <c>416 InvalidPartNumber</c>; <c>partNumber</c> with <c>Range</c> is <c>400 InvalidRequest</c>; a named version,
    /// the conditional headers (S12), and the <c>response-*</c> overrides combine with it; and AWSSDK.S3's part-based
    /// <c>TransferUtility</c> download reassembles a multipart object byte for byte. Part of
    /// <see cref="S3ProtocolSuite"/>, so it runs in Durable and Memory mode.
    /// </summary>
    public static class S3PartReadCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string OtherEtag = "\"0123456789abcdef0123456789abcdef\"";
        private const string PartsCountHeader = "x-amz-mp-parts-count";
        private const int MiB = 1024 * 1024;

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
                new TestCaseDescriptor(SuiteId, "PartReadMultipart", "S14.2: a 3-part object read part by part with GetObject and HeadObject: 206, Content-Range, Content-Length, x-amz-mp-parts-count 3, the whole object's ETag, the part's bytes; reassembled byte for byte; part 4 is 416 InvalidPartNumber; a bad part number is 400; a read without partNumber has no parts count", ct => MultipartAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PartReadSinglePart", "S14.3, S14.5: a single-part object (PutObject, an empty object, a CopyObject of a multipart object, a structured value) answers partNumber=1 with the whole object and no parts count, and any other part with 416 InvalidPartNumber", ct => SinglePartAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PartReadWithRange", "S14.3: partNumber with a Range header is 400 InvalidRequest on GetObject and HeadObject (no body on HEAD), before the object is looked up", ct => WithRangeAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PartReadVersioned", "S14: partNumber with versionId reads that version's part and names it; the current version's layout is its own; a delete marker is 404 (current) or 405 (named)", ct => VersionedAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PartReadConditional", "S12 with S14: the conditions compare the whole object's ETag and Last-Modified before the part is resolved: 206 when they hold, 304 and 412 (before 416) when not, on GetObject and HeadObject", ct => ConditionalAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PartReadHeaders", "S14 with S08 and S10: a part read carries the object's user metadata and content headers, honors response-* overrides, reports the stored checksum for partNumber=1 of a single-part object, and none for a part of a multipart object", ct => HeadersAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PartReadSdk", "S14.6: AWSSDK.S3 GetObject and GetObjectMetadata with PartNumber report PartsCount and ContentRange; TransferUtility's part-based download (MultipartDownloadType.PART) and a part-by-part loop reassemble a 3-part object byte for byte; PartNumber past the last part is 416", ct => SdkAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PartReadAnalytics", "S14, S25.1: part reads are recorded as ObjectReadPart and ObjectExistsPart; 206 is a success and 416 a client error with error kind InvalidPartNumber", ct => AnalyticsAsync(ct),
                    skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable")
            };
        }

        #endregion

        #region Private-Methods

        private static async Task MultipartAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (s3, http, bucket, baseUrl) =>
            {
                List<byte[]> parts = Parts();
                string etag = await UploadMultipartAsync(s3, bucket, "m", parts, ct).ConfigureAwait(false);
                Check.True(etag.EndsWith("-3\"", StringComparison.Ordinal), "a 3-part ETag: " + etag);
                string url = baseUrl + "/m";
                long total = parts.Sum(p => (long)p.Length);

                using (MemoryStream whole = new MemoryStream())
                {
                    long start = 0;
                    for (int n = 1; n <= parts.Count; n++)
                    {
                        byte[] expected = parts[n - 1];
                        string range = "bytes " + start + "-" + (start + expected.Length - 1) + "/" + total;
                        using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "?partNumber=" + n, null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(206, (int)get.StatusCode, "GetObject part " + n + ": status");
                            Check.Equal(range, HeaderOf(get, "Content-Range"), "GetObject part " + n + ": Content-Range");
                            Check.Equal("3", HeaderOf(get, PartsCountHeader), "GetObject part " + n + ": x-amz-mp-parts-count");
                            Check.Equal(etag, get.Headers.ETag?.Tag, "GetObject part " + n + ": the whole object's ETag");
                            Check.Equal((long)expected.Length, get.Content.Headers.ContentLength, "GetObject part " + n + ": Content-Length");
                            Check.Equal("bytes", HeaderOf(get, "Accept-Ranges"), "GetObject part " + n + ": Accept-Ranges");
                            Check.True(get.Content.Headers.LastModified.HasValue, "GetObject part " + n + ": Last-Modified");
                            byte[] body = await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                            Check.True(body.AsSpan().SequenceEqual(expected), "GetObject part " + n + ": the part's bytes");
                            whole.Write(body, 0, body.Length);
                        }
                        using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "?partNumber=" + n, null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(206, (int)head.StatusCode, "HeadObject part " + n + ": status");
                            Check.Equal(range, HeaderOf(head, "Content-Range"), "HeadObject part " + n + ": Content-Range");
                            Check.Equal("3", HeaderOf(head, PartsCountHeader), "HeadObject part " + n + ": x-amz-mp-parts-count");
                            Check.Equal(etag, head.Headers.ETag?.Tag, "HeadObject part " + n + ": ETag");
                            Check.Equal((long)expected.Length, head.Content.Headers.ContentLength, "HeadObject part " + n + ": Content-Length");
                            Check.Equal(0, (await head.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, "HeadObject part " + n + ": no body");
                        }
                        start += expected.Length;
                    }
                    Check.True(whole.ToArray().AsSpan().SequenceEqual(Concat(parts)), "the parts reassemble the object byte for byte");
                }

                // The other spellings S3Server accepts select the same part.
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "?partnumber=3", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)get.StatusCode, "partnumber=3: status");
                    Check.True((await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).AsSpan().SequenceEqual(parts[2]), "partnumber=3: the third part");
                }

                await ExpectInvalidPartNumberAsync(http, url, 4, 3, null, ct).ConfigureAwait(false);
                await ExpectInvalidPartNumberAsync(http, url, 10000, 3, null, ct).ConfigureAwait(false);

                // Not a part number: S3Server's own 400 InvalidArgument.
                foreach (string bad in new[] { "0", "10001", "abc", "-1" })
                {
                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "?partNumber=" + bad, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(400, (int)get.StatusCode, "partNumber=" + bad + ": status");
                        string text = await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.True(text.Contains("<Code>InvalidArgument</Code>", StringComparison.Ordinal), "partNumber=" + bad + ": InvalidArgument, got " + text);
                    }
                }

                // Without partNumber: the whole object, 200, and no parts count (Amazon S3 sends it only for a part read).
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)get.StatusCode, "GetObject: status");
                    Check.Equal(null, HeaderOf(get, PartsCountHeader), "GetObject: no parts count");
                    Check.Equal(total, get.Content.Headers.ContentLength, "GetObject: the whole length");
                }
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)head.StatusCode, "HeadObject: status");
                    Check.Equal(null, HeaderOf(head, PartsCountHeader), "HeadObject: no parts count");
                }

                // A missing key and a missing bucket keep their errors.
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, baseUrl + "/missing?partNumber=1", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(404, (int)get.StatusCode, "a missing key with partNumber: status");
                    Check.True((await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Contains("<Code>NoSuchKey</Code>", StringComparison.Ordinal), "a missing key with partNumber: NoSuchKey");
                }
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, baseUrl + "/missing?partNumber=1", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(404, (int)head.StatusCode, "HeadObject of a missing key with partNumber: status");
                }
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, baseUrl + "-nobucket/m?partNumber=1", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(404, (int)get.StatusCode, "a missing bucket with partNumber: status");
                    Check.True((await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Contains("<Code>NoSuchBucket</Code>", StringComparison.Ordinal), "a missing bucket with partNumber: NoSuchBucket");
                }
            }, ct).ConfigureAwait(false);
        }

        private static async Task SinglePartAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (s3, http, bucket, baseUrl) =>
            {
                byte[] body = Encoding.UTF8.GetBytes("hello single part");
                PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "s", InputStream = new MemoryStream(body), ContentType = "text/plain" }, ct).ConfigureAwait(false);
                foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Head })
                {
                    string label = method.Method + " partNumber=1 of a single-part object";
                    using (HttpResponseMessage response = await SendAsync(http, method, baseUrl + "/s?partNumber=1", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(206, (int)response.StatusCode, label + ": status");
                        Check.Equal("bytes 0-" + (body.Length - 1) + "/" + body.Length, HeaderOf(response, "Content-Range"), label + ": Content-Range");
                        Check.Equal(null, HeaderOf(response, PartsCountHeader), label + ": no parts count");
                        Check.Equal(put.ETag, response.Headers.ETag?.Tag, label + ": ETag");
                        Check.Equal((long)body.Length, response.Content.Headers.ContentLength, label + ": Content-Length");
                        Check.Equal("text/plain", response.Content.Headers.ContentType?.MediaType, label + ": Content-Type");
                        byte[] read = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                        if (method == HttpMethod.Get) Check.True(read.AsSpan().SequenceEqual(body), label + ": the whole object");
                        else Check.Equal(0, read.Length, label + ": no body");
                    }
                }
                await ExpectInvalidPartNumberAsync(http, baseUrl + "/s", 2, 1, null, ct).ConfigureAwait(false);

                // An empty object: part 1 is empty; no range of bytes can describe it, so the answer is a 200.
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "empty", InputStream = new MemoryStream(Array.Empty<byte>()) }, ct).ConfigureAwait(false);
                foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Head })
                {
                    using (HttpResponseMessage response = await SendAsync(http, method, baseUrl + "/empty?partNumber=1", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)response.StatusCode, method.Method + " partNumber=1 of an empty object: status");
                        Check.Equal(null, HeaderOf(response, "Content-Range"), method.Method + " partNumber=1 of an empty object: no Content-Range");
                        Check.Equal(0, (await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, method.Method + " partNumber=1 of an empty object: empty");
                    }
                }
                await ExpectInvalidPartNumberAsync(http, baseUrl + "/empty", 2, 1, null, ct).ConfigureAwait(false);

                // S14.5: CopyObject of a multipart object makes a single-part object.
                List<byte[]> parts = Parts();
                await UploadMultipartAsync(s3, bucket, "m", parts, ct).ConfigureAwait(false);
                CopyObjectResponse copy = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "m", DestinationBucket = bucket, DestinationKey = "copy" }, ct).ConfigureAwait(false);
                Check.False(copy.ETag.Contains('-', StringComparison.Ordinal), "the copy's ETag has no part suffix: " + copy.ETag);
                byte[] all = Concat(parts);
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, baseUrl + "/copy?partNumber=1", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)get.StatusCode, "partNumber=1 of the copy: status");
                    Check.Equal("bytes 0-" + (all.Length - 1) + "/" + all.Length, HeaderOf(get, "Content-Range"), "partNumber=1 of the copy: the whole object");
                    Check.Equal(null, HeaderOf(get, PartsCountHeader), "partNumber=1 of the copy: no parts count");
                    Check.True((await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).AsSpan().SequenceEqual(all), "partNumber=1 of the copy: the bytes");
                }
                await ExpectInvalidPartNumberAsync(http, baseUrl + "/copy", 2, 1, null, ct).ConfigureAwait(false);

                // A structured value is one part: its rendered envelope.
                await DataTypeApi.CommandAsync(bucket, "h", "HSET", new object?[] { "f", "v" }, ct).ConfigureAwait(false);
                byte[] envelope;
                string envelopeEtag;
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, baseUrl + "/h", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)get.StatusCode, "GetObject of the hash");
                    envelope = await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    envelopeEtag = get.Headers.ETag?.Tag ?? String.Empty;
                }
                foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Head })
                {
                    using (HttpResponseMessage response = await SendAsync(http, method, baseUrl + "/h?partNumber=1", null, ct).ConfigureAwait(false))
                    {
                        string label = method.Method + " partNumber=1 of a hash";
                        Check.Equal(206, (int)response.StatusCode, label + ": status");
                        Check.Equal("bytes 0-" + (envelope.Length - 1) + "/" + envelope.Length, HeaderOf(response, "Content-Range"), label + ": Content-Range");
                        Check.Equal(envelopeEtag, response.Headers.ETag?.Tag, label + ": the envelope's ETag");
                        Check.Equal("Hash", HeaderOf(response, "x-amz-meta-pepperx-value-type"), label + ": value type");
                        if (method == HttpMethod.Get) Check.True((await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).AsSpan().SequenceEqual(envelope), label + ": the envelope");
                    }
                }
                await ExpectInvalidPartNumberAsync(http, baseUrl + "/h", 2, 1, null, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task WithRangeAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (s3, http, bucket, baseUrl) =>
            {
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "r", ContentBody = "0123456789" }, ct).ConfigureAwait(false);
                foreach (string key in new[] { "r", "missing" })
                {
                    foreach (string range in new[] { "bytes=0-3", "bytes=-2", "bytes=100-200" })
                    {
                        string label = "partNumber=1 with Range " + range + " on " + key;
                        using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, baseUrl + "/" + key + "?partNumber=1", Headers("Range", range), ct).ConfigureAwait(false))
                        {
                            Check.Equal(400, (int)get.StatusCode, "GetObject " + label + ": status");
                            string text = await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.True(text.Contains("<Code>InvalidRequest</Code>", StringComparison.Ordinal), "GetObject " + label + ": InvalidRequest, got " + text);
                            Check.True(text.Contains("Cannot specify both Range header and partNumber query parameter", StringComparison.Ordinal), "GetObject " + label + ": message, got " + text);
                        }
                        using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, baseUrl + "/" + key + "?partNumber=1", Headers("Range", range), ct).ConfigureAwait(false))
                        {
                            Check.Equal(400, (int)head.StatusCode, "HeadObject " + label + ": status");
                            Check.Equal(0, (await head.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, "HeadObject " + label + ": no body");
                        }
                    }
                }

                // Without partNumber, a Range is still a range.
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, baseUrl + "/r", Headers("Range", "bytes=0-3"), ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)get.StatusCode, "a plain range: status");
                    Check.Equal("0123", await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "a plain range: bytes");
                }
            }, ct).ConfigureAwait(false);
        }

        private static async Task VersionedAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (s3, http, bucket, baseUrl) =>
            {
                await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } }, ct).ConfigureAwait(false);
                List<byte[]> parts = Parts();
                string v1Etag = await UploadMultipartAsync(s3, bucket, "v", parts, ct).ConfigureAwait(false);
                string v1 = (await s3.GetObjectMetadataAsync(bucket, "v", ct).ConfigureAwait(false)).VersionId;
                PutObjectResponse v2 = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "v", ContentBody = "version two" }, ct).ConfigureAwait(false);
                Check.True(!String.IsNullOrEmpty(v1) && v1 != v2.VersionId, "two versions");
                string url = baseUrl + "/v";
                string v1Url = url + "?versionId=" + Uri.EscapeDataString(v1);

                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, v1Url + "&partNumber=2", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)get.StatusCode, "part 2 of version one: status");
                    Check.Equal(v1, HeaderOf(get, "x-amz-version-id"), "part 2 of version one: names the version");
                    Check.Equal("3", HeaderOf(get, PartsCountHeader), "part 2 of version one: parts count");
                    Check.Equal(v1Etag, get.Headers.ETag?.Tag, "part 2 of version one: version one's ETag");
                    Check.True((await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).AsSpan().SequenceEqual(parts[1]), "part 2 of version one: its bytes");
                }
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "?partNumber=3&versionId=" + Uri.EscapeDataString(v1), null, ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)head.StatusCode, "HeadObject part 3 of version one: status");
                    Check.Equal((long)parts[2].Length, head.Content.Headers.ContentLength, "HeadObject part 3 of version one: length");
                    Check.Equal(v1, HeaderOf(head, "x-amz-version-id"), "HeadObject part 3 of version one: names the version");
                }

                // The current version is a single-part object.
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "?partNumber=1", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)get.StatusCode, "part 1 of the current version: status");
                    Check.Equal(v2.VersionId, HeaderOf(get, "x-amz-version-id"), "part 1 of the current version: names it");
                    Check.Equal("version two", await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "part 1 of the current version: its bytes");
                }
                await ExpectInvalidPartNumberAsync(http, url, 2, 1, null, ct).ConfigureAwait(false);
                await ExpectInvalidPartNumberAsync(http, v1Url, 4, 3, null, ct).ConfigureAwait(false);

                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "?partNumber=1&versionId=0000000000zzzzzzzzzzzzzzzzzzzzzz", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(404, (int)get.StatusCode, "an unknown version with partNumber: status");
                    Check.True((await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Contains("<Code>NoSuchVersion</Code>", StringComparison.Ordinal), "an unknown version with partNumber: NoSuchVersion");
                }

                // A delete marker: the current read is 404 with the marker; a read that names it is 405.
                DeleteObjectResponse deleted = await s3.DeleteObjectAsync(bucket, "v", ct).ConfigureAwait(false);
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "?partNumber=1", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(404, (int)get.StatusCode, "partNumber under a delete marker: status");
                    Check.Equal("true", HeaderOf(get, "x-amz-delete-marker"), "partNumber under a delete marker: x-amz-delete-marker");
                }
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "?partNumber=1&versionId=" + Uri.EscapeDataString(deleted.VersionId), null, ct).ConfigureAwait(false))
                {
                    Check.Equal(405, (int)get.StatusCode, "partNumber naming a delete marker: status");
                }
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, v1Url + "&partNumber=1", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)get.StatusCode, "version one's part 1 after the delete: status");
                    Check.True((await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).AsSpan().SequenceEqual(parts[0]), "version one's part 1 after the delete: its bytes");
                }

                await DeleteVersionsAsync(s3, bucket, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task ConditionalAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (s3, http, bucket, baseUrl) =>
            {
                List<byte[]> parts = Parts();
                string etag = await UploadMultipartAsync(s3, bucket, "c", parts, ct).ConfigureAwait(false);
                string url = baseUrl + "/c";
                DateTime lastModified;
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, null, ct).ConfigureAwait(false))
                {
                    lastModified = head.Content.Headers.LastModified!.Value.UtcDateTime;
                }
                string past = Http(lastModified.AddDays(-1));
                // Not modified since its own Last-Modified; a time later than now would be ignored (S01.4 CND-1).
                string unchangedSince = Http(lastModified);

                foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Head })
                {
                    string m = method.Method;
                    await ExpectStatusAsync(http, method, url + "?partNumber=2", Headers("If-Match", etag), 206, m + " part 2 with a true If-Match", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, method, url + "?partNumber=2", Headers("If-None-Match", OtherEtag, "If-Modified-Since", past), 206, m + " part 2 with a true If-None-Match and If-Modified-Since", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, method, url + "?partNumber=2", Headers("If-Match", OtherEtag), 412, m + " part 2 with a false If-Match", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, method, url + "?partNumber=2", Headers("If-Unmodified-Since", past), 412, m + " part 2 with a false If-Unmodified-Since", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, method, url + "?partNumber=2", Headers("If-Match", etag, "If-Unmodified-Since", past), 206, m + " part 2: a true If-Match overrides a false If-Unmodified-Since", ct).ConfigureAwait(false);

                    // The conditions come before the part number: 412 and 304 even for a part past the last.
                    await ExpectStatusAsync(http, method, url + "?partNumber=9", Headers("If-Match", OtherEtag), 412, m + " part 9 with a false If-Match", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, method, url + "?partNumber=9", Headers("If-None-Match", etag), 304, m + " part 9 with a matching If-None-Match", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, method, url + "?partNumber=9", Headers("If-Match", etag), 416, m + " part 9 with a true If-Match", ct).ConfigureAwait(false);

                    // A 304 carries the whole object's validators and no body.
                    foreach (Dictionary<string, string> conditions in new[] { Headers("If-None-Match", etag), Headers("If-Modified-Since", unchangedSince) })
                    {
                        using (HttpResponseMessage response = await SendAsync(http, method, url + "?partNumber=1", conditions, ct).ConfigureAwait(false))
                        {
                            string label = m + " part 1 with " + String.Join(", ", conditions.Keys);
                            Check.Equal(304, (int)response.StatusCode, label + ": status");
                            Check.Equal(etag, response.Headers.ETag?.Tag, label + ": ETag");
                            Check.Equal(Http(lastModified), response.Content.Headers.LastModified?.UtcDateTime.ToString("r", CultureInfo.InvariantCulture), label + ": Last-Modified");
                            Check.Equal(0, (await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, label + ": no body");
                        }
                    }
                }

                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "?partNumber=2", Headers("If-Match", OtherEtag), ct).ConfigureAwait(false))
                {
                    string text = await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.True(text.Contains("<Code>PreconditionFailed</Code>", StringComparison.Ordinal) && text.Contains("<Condition>If-Match</Condition>", StringComparison.Ordinal), "the 412 names If-Match: " + text);
                }
            }, ct).ConfigureAwait(false);
        }

        private static async Task HeadersAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (s3, http, bucket, baseUrl) =>
            {
                // A single-part object with user metadata, content headers, and a SHA-256 checksum.
                byte[] content = Encoding.UTF8.GetBytes("headers on a part read");
                string sha256 = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(content));
                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, baseUrl + "/s", Headers("Content-Type", "text/plain", "x-amz-meta-color", "blue", "Content-Disposition", "attachment; filename=\"s.txt\"", "x-amz-checksum-sha256", sha256), ct, content).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)put.StatusCode, "PutObject with a SHA-256 checksum");
                }

                foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Head })
                {
                    string label = method.Method + " partNumber=1";
                    using (HttpResponseMessage response = await SendAsync(http, method, baseUrl + "/s?partNumber=1&response-content-type=application%2Fx-part&response-cache-control=no-store", Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(206, (int)response.StatusCode, label + ": status");
                        Check.Equal("blue", HeaderOf(response, "x-amz-meta-color"), label + ": user metadata");
                        Check.Equal("attachment; filename=\"s.txt\"", HeaderOf(response, "Content-Disposition"), label + ": Content-Disposition");
                        Check.Equal("application/x-part", response.Content.Headers.ContentType?.MediaType, label + ": response-content-type");
                        Check.Equal("no-store", HeaderOf(response, "Cache-Control"), label + ": response-cache-control");
                        Check.Equal(sha256, HeaderOf(response, "x-amz-checksum-sha256"), label + ": the object's checksum (part 1 is the whole object)");
                    }
                    using (HttpResponseMessage response = await SendAsync(http, method, baseUrl + "/s?partNumber=1", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(null, HeaderOf(response, "x-amz-checksum-sha256"), label + " without checksum mode: no checksum");
                    }
                }

                // A part of an upload created without a checksum algorithm has no part checksum stored (S11.4), so a
                // part read reports none (the object itself has the CRC64NVME default).
                await UploadMultipartAsync(s3, bucket, "m", Parts(), ct).ConfigureAwait(false);
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, baseUrl + "/m?partNumber=1", Headers("x-amz-checksum-mode", "ENABLED"), ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)get.StatusCode, "part 1 of a multipart object with checksum mode: status");
                    foreach (string name in new[] { "x-amz-checksum-crc32", "x-amz-checksum-crc32c", "x-amz-checksum-crc64nvme", "x-amz-checksum-sha1", "x-amz-checksum-sha256" })
                    {
                        Check.Equal(null, HeaderOf(get, name), "part 1 of a multipart object: no " + name);
                    }
                }
            }, ct).ConfigureAwait(false);
        }

        private static async Task SdkAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (s3, http, bucket, baseUrl) =>
            {
                List<byte[]> parts = Parts();
                byte[] all = Concat(parts);
                string etag = await UploadMultipartAsync(s3, bucket, "sdk", parts, ct).ConfigureAwait(false);

                // What a part-based downloader does (the AWS SDK for Java v2 transfer manager among them): part 1, then the
                // rest by the parts count it reports.
                using (MemoryStream whole = new MemoryStream())
                {
                    int count;
                    using (GetObjectResponse first = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "sdk", PartNumber = 1 }, ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpStatusCode.PartialContent, first.HttpStatusCode, "GetObject PartNumber 1: status");
                        count = first.PartsCount ?? 0;
                        Check.Equal(3, count, "GetObject PartNumber 1: PartsCount");
                        Check.Equal("bytes 0-" + (parts[0].Length - 1) + "/" + all.Length, first.ContentRange, "GetObject PartNumber 1: ContentRange");
                        Check.Equal(etag, first.ETag, "GetObject PartNumber 1: ETag");
                        await first.ResponseStream.CopyToAsync(whole, ct).ConfigureAwait(false);
                    }
                    for (int n = 2; n <= count; n++)
                    {
                        using (GetObjectResponse part = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "sdk", PartNumber = n, EtagToMatch = etag }, ct).ConfigureAwait(false))
                        {
                            Check.Equal((long)parts[n - 1].Length, part.ContentLength, "GetObject PartNumber " + n + ": ContentLength");
                            await part.ResponseStream.CopyToAsync(whole, ct).ConfigureAwait(false);
                        }
                    }
                    Check.True(whole.ToArray().AsSpan().SequenceEqual(all), "AWSSDK.S3 part by part: byte for byte");
                }

                GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "sdk", PartNumber = 2 }, ct).ConfigureAwait(false);
                Check.Equal(3, head.PartsCount ?? 0, "GetObjectMetadata PartNumber 2: PartsCount");
                Check.Equal((long)parts[1].Length, head.ContentLength, "GetObjectMetadata PartNumber 2: ContentLength");

                try
                {
                    using (GetObjectResponse past = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "sdk", PartNumber = 4 }, ct).ConfigureAwait(false))
                    {
                    }
                    throw new InvalidOperationException("GetObject PartNumber 4 of 3 succeeded");
                }
                catch (AmazonS3Exception ex)
                {
                    Check.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, ex.StatusCode, "GetObject PartNumber 4: status");
                    Check.Equal("InvalidPartNumber", ex.ErrorCode, "GetObject PartNumber 4: error code");
                }

                // TransferUtility's part-based download (the default MultipartDownloadType).
                string file = Path.Combine(Path.GetTempPath(), "pepperx-s14-" + Guid.NewGuid().ToString("N") + ".bin");
                try
                {
                    using (TransferUtility transfer = new TransferUtility(s3))
                    {
                        TransferUtilityDownloadRequest request = new TransferUtilityDownloadRequest { BucketName = bucket, Key = "sdk", FilePath = file, MultipartDownloadType = MultipartDownloadType.PART };
                        await transfer.DownloadWithResponseAsync(request, ct).ConfigureAwait(false);
                    }
                    Check.True(File.ReadAllBytes(file).AsSpan().SequenceEqual(all), "TransferUtility part-based download: byte for byte");
                }
                finally
                {
                    if (File.Exists(file)) File.Delete(file);
                }
            }, ct).ConfigureAwait(false);
        }

        private static async Task AnalyticsAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                string bucket = AnalyticsTestApi.NewName("s3part");
                string url = server.S3ServiceUrl + "/" + bucket;
                using (HttpResponseMessage made = await SendAsync(http, HttpMethod.Put, url, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)made.StatusCode, "CreateBucket");
                }
                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/k", null, ct, Encoding.UTF8.GetBytes("analytics")).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)put.StatusCode, "PutObject");
                }
                for (int i = 0; i < 2; i++)
                {
                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/k?partNumber=1", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(206, (int)get.StatusCode, "206");
                    }
                }
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/k?partNumber=1", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)head.StatusCode, "HEAD 206");
                }
                for (int i = 0; i < 3; i++)
                {
                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/k?partNumber=5", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(416, (int)get.StatusCode, "416");
                    }
                }

                JsonElement codes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=statusCode", ct).ConfigureAwait(false);
                Check.Equal(3L, AnalyticsTestApi.RowCount(codes, "206"), "three 206s");
                Check.Equal(3L, AnalyticsTestApi.RowCount(codes, "416"), "three 416s");
                JsonElement kinds = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=errorKind", ct).ConfigureAwait(false);
                Check.Equal(3L, AnalyticsTestApi.RowCount(kinds, "InvalidPartNumber"), "InvalidPartNumber is an error kind");
                JsonElement operations = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=operation", ct).ConfigureAwait(false);
                // S25.1: part reads are recorded under their own names.
                Check.Equal(5L, AnalyticsTestApi.RowCount(operations, "ObjectReadPart"), "the GETs are ObjectReadPart");
                Check.Equal(1L, AnalyticsTestApi.RowCount(operations, "ObjectExistsPart"), "the HEAD is ObjectExistsPart");
                Check.Equal(0L, AnalyticsTestApi.RowCount(operations, "ObjectRead"), "no part read is counted as ObjectRead");
            }
        }

        private static async Task WithBucketAsync(Func<AmazonS3Client, HttpClient, string, string, Task> body, CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
                using (HttpClient http = new HttpClient())
                {
                    await body(s3, http, bucket, server.S3ServiceUrl + "/" + bucket).ConfigureAwait(false);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Three parts of distinct sizes and contents: two of just over 5 MiB (the minimum part size) and a short last one.
        /// </summary>
        private static List<byte[]> Parts()
        {
            return new List<byte[]> { Pattern(5 * MiB + 1, 11), Pattern(5 * MiB + 7, 23), Pattern(1000, 37) };
        }

        private static byte[] Pattern(int length, int seed)
        {
            byte[] bytes = new byte[length];
            for (int i = 0; i < length; i++) bytes[i] = (byte)((i * 31 + seed * 7 + (i >> 10)) & 0xFF);
            return bytes;
        }

        private static byte[] Concat(List<byte[]> parts)
        {
            using (MemoryStream all = new MemoryStream())
            {
                foreach (byte[] part in parts) all.Write(part, 0, part.Length);
                return all.ToArray();
            }
        }

        private static async Task<string> UploadMultipartAsync(AmazonS3Client s3, string bucket, string key, List<byte[]> parts, CancellationToken ct)
        {
            InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = key, ContentType = "application/octet-stream" }, ct).ConfigureAwait(false);
            List<PartETag> etags = new List<PartETag>();
            for (int i = 0; i < parts.Count; i++)
            {
                UploadPartResponse up = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = key, UploadId = init.UploadId, PartNumber = i + 1, InputStream = new MemoryStream(parts[i]), PartSize = parts[i].Length }, ct).ConfigureAwait(false);
                etags.Add(new PartETag(i + 1, up.ETag));
            }
            CompleteMultipartUploadResponse done = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = bucket, Key = key, UploadId = init.UploadId, PartETags = etags }, ct).ConfigureAwait(false);
            return done.ETag;
        }

        private static async Task DeleteVersionsAsync(AmazonS3Client s3, string bucket, CancellationToken ct)
        {
            ListVersionsResponse versions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket }, ct).ConfigureAwait(false);
            foreach (S3ObjectVersion version in versions.Versions ?? new List<S3ObjectVersion>())
            {
                await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = version.Key, VersionId = version.VersionId }, ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectInvalidPartNumberAsync(HttpClient http, string url, int requested, int actual, Dictionary<string, string>? headers, CancellationToken ct)
        {
            string separator = url.Contains('?', StringComparison.Ordinal) ? "&" : "?";
            string target = url + separator + "partNumber=" + requested.ToString(CultureInfo.InvariantCulture);
            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, target, headers, ct).ConfigureAwait(false))
            {
                string label = "GetObject partNumber=" + requested + " of " + actual;
                Check.Equal(416, (int)get.StatusCode, label + ": status");
                string text = await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.True(text.Contains("<Code>InvalidPartNumber</Code>", StringComparison.Ordinal), label + ": InvalidPartNumber, got " + text);
                Check.True(text.Contains("<Message>The requested partnumber is not satisfiable</Message>", StringComparison.Ordinal), label + ": message, got " + text);
                Check.True(text.Contains("<PartNumberRequested>" + requested + "</PartNumberRequested>", StringComparison.Ordinal), label + ": PartNumberRequested, got " + text);
                Check.True(text.Contains("<ActualPartCount>" + actual + "</ActualPartCount>", StringComparison.Ordinal), label + ": ActualPartCount, got " + text);
            }
            using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, target, headers, ct).ConfigureAwait(false))
            {
                string label = "HeadObject partNumber=" + requested + " of " + actual;
                Check.Equal(416, (int)head.StatusCode, label + ": status");
                Check.Equal(0, (await head.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, label + ": no body");
            }
        }

        private static async Task ExpectStatusAsync(HttpClient http, HttpMethod method, string url, Dictionary<string, string>? headers, int status, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, headers, ct).ConfigureAwait(false))
            {
                Check.Equal(status, (int)response.StatusCode, label + ": status");
                await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            }
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, IDictionary<string, string>? headers, CancellationToken ct, byte[]? body = null)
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

        private static string Http(DateTime utc)
        {
            return DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("r", CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
