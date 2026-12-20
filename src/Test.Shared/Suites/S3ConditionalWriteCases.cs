namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Settings;
    using PepperX.Server;
    using SyslogLogging;
    using Touchstone.Core;

    /// <summary>
    /// Conditional writes on a node (S13 in <c>S3_IMPROVEMENTS_PLAN.md</c>): <c>PutObject</c> and
    /// <c>CompleteMultipartUpload</c> with <c>If-None-Match: *</c> and <c>If-Match</c>, <c>CopyObject</c>'s destination
    /// conditions, <c>DeleteObject</c> with <c>If-Match</c>, REST <c>PUT</c> with the same headers, <c>412</c>,
    /// <c>404</c>, and <c>409 ConditionalRequestConflict</c>, and exactly one winner among concurrent writers, on one node
    /// and across a three-node Durable cluster. Part of <see cref="S3ProtocolSuite"/>, so it runs in Durable and Memory
    /// mode.
    /// </summary>
    public static class S3ConditionalWriteCases
    {
        #region Internal-Members

        /// <summary>
        /// Cases skipped when the suite is retargeted to Memory mode, with the reason.
        /// </summary>
        internal static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>
        {
            { "ConditionalWriteCluster", "A Memory node is a single node; the one-node race (ConditionalWriteRace) runs in Memory mode" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string OtherEtag = "\"0123456789abcdef0123456789abcdef\"";
        private const int Writers = 32;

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
                new TestCaseDescriptor(SuiteId, "ConditionalWritePutIfNoneMatch", "S13.2: PutObject with If-None-Match: * creates a missing key (also after a delete), is 412 PreconditionFailed naming If-None-Match on an existing one and writes nothing; If-None-Match with an ETag is 501", ct => PutIfNoneMatchAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalWritePutIfMatch", "S13.2: PutObject with If-Match: the ETag (quoted or not), a list holding it, or * writes; a stale ETag is 412 naming If-Match; a missing key is 404 NoSuchKey; the date conditions do not apply to writes", ct => PutIfMatchAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalWriteStructured", "S13.2: a structured value's If-Match compares its envelope ETag, on a string PutObject over it and on a structured PutObject; If-None-Match: * on a structured key is 412 and creates a missing one", ct => StructuredAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalWriteVersioned", "S13.2: in a versioned bucket If-None-Match: * succeeds when the latest version is a delete marker, and If-Match on it is 404; a conditional write creates a version", ct => VersionedAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalWriteMultipart", "S13.2: CompleteMultipartUpload evaluates If-None-Match: * and If-Match at completion: 412 leaves the upload open, a matching If-Match completes it", ct => MultipartAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalWriteCopy", "S13.3: CopyObject's destination If-None-Match: * and If-Match (412, 404, or the copy), next to the x-amz-copy-source-if-* source conditions; a structured source with destination conditions is 501", ct => CopyAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalWriteDelete", "S13.3: DeleteObject with If-Match deletes only a matching object (412 otherwise, 404 for a missing key, a delete marker in a versioned bucket); If-None-Match and If-Match with a versionId are 501", ct => DeleteAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalWriteRest", "S13.4: REST PUT (raw and JSON) with If-None-Match: * and If-Match gives the S3 results (201, 412 PreconditionFailed, 404); nooverwrite still works", ct => RestAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalWriteSdk", "S13.5: AWSSDK.S3 IfNoneMatch and IfMatch on PutObject, CopyObject, CompleteMultipartUpload, and DeleteObject, and an IfMatch compare-and-swap loop", ct => SdkAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalWriteRace", "S13.5: 32 concurrent If-None-Match: * writers to one key: exactly one wins, every other gets 412 or 409 ConditionalRequestConflict; 32 compare-and-swap workers lose no increment", ct => RaceAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalWriteAnalytics", "S13: in analytics a refused conditional write (PutObject and DeleteObject) is a client error with error kind PreconditionFailed", ct => AnalyticsAsync(ct),
                    skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"),
                new TestCaseDescriptor(SuiteId, "ConditionalWriteCluster", "S13.5: a three-node Durable cluster: 32 concurrent If-None-Match: * writers spread over the nodes, exactly one wins; compare-and-swap workers on all three nodes lose no increment", ct => ClusterAsync(ct))
            };
        }

        #endregion

        #region Private-Methods

        private static async Task PutIfNoneMatchAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                string k = url + "/k";
                Check.Equal(200, await PutStatusAsync(http, k, "first", H("If-None-Match", "*"), ct), "If-None-Match: * on a missing key");
                Check.Equal("first", await GetTextAsync(http, k, ct), "created");
                await ExpectErrorAsync(http, HttpMethod.Put, k, "second", H("If-None-Match", "*"), 412, "PreconditionFailed", "If-None-Match", "If-None-Match: * on an existing key", ct);
                Check.Equal("first", await GetTextAsync(http, k, ct), "the refused write changed nothing");
                await ExpectErrorAsync(http, HttpMethod.Put, k, "second", H("If-None-Match", OtherEtag), 501, "NotImplemented", null, "If-None-Match with an ETag", ct);

                // After a delete the key is free again.
                using (HttpResponseMessage del = await SendAsync(http, HttpMethod.Delete, k, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)del.StatusCode, "DeleteObject");
                }
                Check.Equal(200, await PutStatusAsync(http, k, "again", H("If-None-Match", "*"), ct), "If-None-Match: * after a delete");
                Check.Equal("again", await GetTextAsync(http, k, ct), "recreated");
            }, ct).ConfigureAwait(false);
        }

        private static async Task PutIfMatchAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                string k = url + "/k";
                string etag = await PutEtagAsync(http, k, "v1", null, ct);
                string e2 = await PutEtagAsync(http, k, "v2", H("If-Match", etag), ct);
                Check.Equal("v2", await GetTextAsync(http, k, ct), "If-Match with the ETag wrote");
                string e3 = await PutEtagAsync(http, k, "v3", H("If-Match", e2.Trim('"')), ct);
                string e4 = await PutEtagAsync(http, k, "v4", H("If-Match", OtherEtag + ", " + e3), ct);
                await PutEtagAsync(http, k, "v5", H("If-Match", "*"), ct);
                Check.Equal("v5", await GetTextAsync(http, k, ct), "the unquoted ETag, a list, and * all wrote");

                await ExpectErrorAsync(http, HttpMethod.Put, k, "stale", H("If-Match", e4), 412, "PreconditionFailed", "If-Match", "a stale If-Match", ct);
                Check.Equal("v5", await GetTextAsync(http, k, ct), "the refused write changed nothing");
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/missing", "x", H("If-Match", etag), 404, "NoSuchKey", null, "If-Match on a missing key", ct);
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/missing", "x", H("If-Match", "*"), 404, "NoSuchKey", null, "If-Match: * on a missing key", ct);
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/missing", null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(404, (int)head.StatusCode, "the refused writes created nothing");
                }

                // If-Unmodified-Since and If-Modified-Since are not write conditions (Amazon S3 PutObject has neither).
                Check.Equal(200, await PutStatusAsync(http, k, "dated", H("If-Unmodified-Since", "Sat, 01 Jan 2000 00:00:00 GMT"), ct), "If-Unmodified-Since is ignored on a write");
            }, ct).ConfigureAwait(false);
        }

        private static async Task StructuredAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                string bucket = BucketOf(url);
                await DataTypeApi.CommandAsync(bucket, "h", "HSET", new object?[] { "f", "v" }, ct).ConfigureAwait(false);
                string h = url + "/h";
                string etag = await HeadEtagAsync(http, h, ct);

                await ExpectErrorAsync(http, HttpMethod.Put, h, "s", H("If-None-Match", "*"), 412, "PreconditionFailed", "If-None-Match", "If-None-Match: * on a structured key", ct);
                await ExpectErrorAsync(http, HttpMethod.Put, h, "s", H("If-Match", OtherEtag), 412, "PreconditionFailed", "If-Match", "a stale If-Match on a structured key", ct);

                // A member change changes the envelope ETag, so the old one is stale.
                await DataTypeApi.CommandAsync(bucket, "h", "HSET", new object?[] { "f", "changed" }, ct).ConfigureAwait(false);
                await ExpectErrorAsync(http, HttpMethod.Put, h, "s", H("If-Match", etag), 412, "PreconditionFailed", "If-Match", "If-Match with the envelope ETag from before HSET", ct);
                string current = await HeadEtagAsync(http, h, ct);

                // A structured PutObject (the envelope content type) with If-Match of the current envelope ETag replaces it.
                Dictionary<string, string> envelope = H("If-Match", current, "Content-Type", "application/vnd.pepperx.value+json");
                Check.Equal(200, await PutStatusAsync(http, h, "{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\"}}", envelope, ct), "a structured PutObject with the envelope If-Match");
                await ExpectErrorAsync(http, HttpMethod.Put, h, "{\"Type\":\"Hash\",\"Value\":{\"a\":\"2\"}}", envelope, 412, "PreconditionFailed", "If-Match", "a structured PutObject with a stale envelope If-Match", ct);

                // A string PutObject with the envelope ETag replaces the hash.
                string replaced = await HeadEtagAsync(http, h, ct);
                Check.Equal(200, await PutStatusAsync(http, h, "now a string", H("If-Match", replaced), ct), "a string PutObject over the hash with its envelope If-Match");
                Check.Equal("now a string", await GetTextAsync(http, h, ct), "the hash was replaced");

                // A structured PutObject with If-None-Match: * creates a missing key once.
                Dictionary<string, string> create = H("If-None-Match", "*", "Content-Type", "application/vnd.pepperx.value+json");
                Check.Equal(200, await PutStatusAsync(http, url + "/h2", "{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\"}}", create, ct), "a structured PutObject with If-None-Match: * on a missing key");
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/h2", "{\"Type\":\"Hash\",\"Value\":{\"b\":\"2\"}}", create, 412, "PreconditionFailed", "If-None-Match", "a structured PutObject with If-None-Match: * on an existing key", ct);
            }, ct).ConfigureAwait(false);
        }

        private static async Task VersionedAsync(CancellationToken ct)
        {
            using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
            {
                await WithBucketAsync(async (http, url) =>
                {
                    string bucket = BucketOf(url);
                    await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } }, ct).ConfigureAwait(false);
                    string k = url + "/k";
                    string etag = await PutEtagAsync(http, k, "v1", H("If-None-Match", "*"), ct);
                    await PutEtagAsync(http, k, "v2", H("If-Match", etag), ct);
                    ListVersionsResponse versions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, Prefix = "k" }, ct).ConfigureAwait(false);
                    Check.Equal(2, versions.Versions.Count, "the conditional overwrite created a second version");

                    using (HttpResponseMessage del = await SendAsync(http, HttpMethod.Delete, k, null, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(204, (int)del.StatusCode, "DeleteObject adds a delete marker");
                    }
                    await ExpectErrorAsync(http, HttpMethod.Put, k, "x", H("If-Match", "*"), 404, "NoSuchKey", null, "If-Match when the latest version is a delete marker", ct);
                    Check.Equal(200, await PutStatusAsync(http, k, "v3", H("If-None-Match", "*"), ct), "If-None-Match: * when the latest version is a delete marker");
                    Check.Equal("v3", await GetTextAsync(http, k, ct), "the write after the marker");

                    versions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                    foreach (S3ObjectVersion v in versions.Versions)
                    {
                        await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = v.Key, VersionId = v.VersionId }, ct).ConfigureAwait(false);
                    }
                }, ct).ConfigureAwait(false);
            }
        }

        private static async Task MultipartAsync(CancellationToken ct)
        {
            using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
            {
                await WithBucketAsync(async (http, url) =>
                {
                    string bucket = BucketOf(url);
                    string existing = await PutEtagAsync(http, url + "/mp", "already here", null, ct);

                    // If-None-Match: * with the key present: 412, and the upload stays open.
                    (string uploadId, string partEtag) = await StartUploadAsync(s3, bucket, "mp", "assembled", ct);
                    string complete = CompleteXml(partEtag);
                    string completeUrl = url + "/mp?uploadId=" + Uri.EscapeDataString(uploadId);
                    await ExpectErrorAsync(http, HttpMethod.Post, completeUrl, complete, H("If-None-Match", "*"), 412, "PreconditionFailed", "If-None-Match", "CompleteMultipartUpload with If-None-Match: * on an existing key", ct);
                    await ExpectErrorAsync(http, HttpMethod.Post, completeUrl, complete, H("If-Match", OtherEtag), 412, "PreconditionFailed", "If-Match", "CompleteMultipartUpload with a stale If-Match", ct);
                    ListPartsResponse parts = await s3.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "mp", UploadId = uploadId }, ct).ConfigureAwait(false);
                    Check.Equal(1, parts.Parts.Count, "a 412 leaves the upload open with its part");
                    Check.Equal("already here", await GetTextAsync(http, url + "/mp", ct), "the 412s changed nothing");

                    // A matching If-Match completes it.
                    using (HttpResponseMessage done = await SendAsync(http, HttpMethod.Post, completeUrl, complete, H("If-Match", existing), ct).ConfigureAwait(false))
                    {
                        string text = await done.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(200, (int)done.StatusCode, "CompleteMultipartUpload with a matching If-Match: " + text);
                        Check.True(text.Contains("<CompleteMultipartUploadResult", StringComparison.Ordinal), "the completion result, got " + text);
                    }
                    Check.Equal("assembled", await GetTextAsync(http, url + "/mp", ct), "the upload was completed");

                    // If-None-Match: * on a missing key completes; If-Match on a missing key is 404.
                    (string fresh, string freshPart) = await StartUploadAsync(s3, bucket, "mp2", "fresh", ct);
                    string freshUrl = url + "/mp2?uploadId=" + Uri.EscapeDataString(fresh);
                    await ExpectErrorAsync(http, HttpMethod.Post, freshUrl, CompleteXml(freshPart), H("If-Match", existing), 404, "NoSuchKey", null, "CompleteMultipartUpload with If-Match on a missing key", ct);
                    using (HttpResponseMessage done = await SendAsync(http, HttpMethod.Post, freshUrl, CompleteXml(freshPart), H("If-None-Match", "*"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)done.StatusCode, "CompleteMultipartUpload with If-None-Match: * on a missing key");
                    }
                    Check.Equal("fresh", await GetTextAsync(http, url + "/mp2", ct), "the fresh upload was completed");
                }, ct).ConfigureAwait(false);
            }
        }

        private static async Task CopyAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                string bucket = BucketOf(url);
                string srcEtag = await PutEtagAsync(http, url + "/src", "source", null, ct);
                string dstEtag = await PutEtagAsync(http, url + "/dst", "destination", null, ct);
                Dictionary<string, string> copy = H("x-amz-copy-source", "/" + bucket + "/src");

                await ExpectErrorAsync(http, HttpMethod.Put, url + "/dst", null, With(copy, "If-None-Match", "*"), 412, "PreconditionFailed", "If-None-Match", "CopyObject with If-None-Match: * onto an existing key", ct);
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/dst", null, With(copy, "If-Match", OtherEtag), 412, "PreconditionFailed", "If-Match", "CopyObject with a stale destination If-Match", ct);
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/none", null, With(copy, "If-Match", dstEtag), 404, "NoSuchKey", null, "CopyObject with a destination If-Match onto a missing key", ct);
                Check.Equal("destination", await GetTextAsync(http, url + "/dst", ct), "the refused copies changed nothing");

                // The destination's own ETag (not the source's) decides If-Match; the source conditions still apply.
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/dst", null, With(copy, "If-Match", srcEtag), 412, "PreconditionFailed", "If-Match", "CopyObject with the source's ETag as the destination If-Match", ct);
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/dst", null, With(With(copy, "If-Match", dstEtag), "x-amz-copy-source-if-match", OtherEtag), 412, "PreconditionFailed", null, "CopyObject whose source condition fails", ct);
                using (HttpResponseMessage copied = await SendAsync(http, HttpMethod.Put, url + "/dst", null, With(With(copy, "If-Match", dstEtag), "x-amz-copy-source-if-match", srcEtag), ct).ConfigureAwait(false))
                {
                    string text = await copied.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)copied.StatusCode, "CopyObject with a matching destination If-Match: " + text);
                    Check.True(text.Contains("<CopyObjectResult", StringComparison.Ordinal), "the copy result, got " + text);
                }
                Check.Equal("source", await GetTextAsync(http, url + "/dst", ct), "copied");
                using (HttpResponseMessage copied = await SendAsync(http, HttpMethod.Put, url + "/fresh", null, With(copy, "If-None-Match", "*"), ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)copied.StatusCode, "CopyObject with If-None-Match: * onto a missing key");
                }
                Check.Equal("source", await GetTextAsync(http, url + "/fresh", ct), "copied to a new key");

                // A structured source is copied by the engine, which cannot hold a destination condition.
                await DataTypeApi.CommandAsync(bucket, "h", "HSET", new object?[] { "f", "v" }, ct).ConfigureAwait(false);
                await ExpectErrorAsync(http, HttpMethod.Put, url + "/h-copy", null, H("x-amz-copy-source", "/" + bucket + "/h", "If-None-Match", "*"), 501, "NotImplemented", null, "CopyObject of a structured value with If-None-Match", ct);
            }, ct).ConfigureAwait(false);
        }

        private static async Task DeleteAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                string k = url + "/k";
                string etag = await PutEtagAsync(http, k, "delete me", null, ct);
                await ExpectErrorAsync(http, HttpMethod.Delete, k, null, H("If-Match", OtherEtag), 412, "PreconditionFailed", "If-Match", "DeleteObject with a stale If-Match", ct);
                Check.Equal("delete me", await GetTextAsync(http, k, ct), "the refused delete removed nothing");
                await ExpectErrorAsync(http, HttpMethod.Delete, k, null, H("If-None-Match", "*"), 501, "NotImplemented", null, "DeleteObject with If-None-Match", ct);
                await ExpectErrorAsync(http, HttpMethod.Delete, k + "?versionId=null", null, H("If-Match", etag), 501, "NotImplemented", null, "DeleteObject with a versionId and If-Match", ct);
                using (HttpResponseMessage del = await SendAsync(http, HttpMethod.Delete, k, null, H("If-Match", etag), ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)del.StatusCode, "DeleteObject with a matching If-Match");
                }
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, k, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(404, (int)head.StatusCode, "deleted");
                }
                await ExpectErrorAsync(http, HttpMethod.Delete, k, null, H("If-Match", etag), 404, "NoSuchKey", null, "DeleteObject with If-Match on a missing key", ct);
                using (HttpResponseMessage del = await SendAsync(http, HttpMethod.Delete, k, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)del.StatusCode, "an unconditional delete of a missing key is still 204 (S03)");
                }

                // If-Match: * deletes any current object.
                await PutEtagAsync(http, k, "again", null, ct);
                using (HttpResponseMessage del = await SendAsync(http, HttpMethod.Delete, k, null, H("If-Match", "*"), ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)del.StatusCode, "DeleteObject with If-Match: *");
                }
            }, ct).ConfigureAwait(false);

            // Versioned: a matching If-Match adds a delete marker; a stale one adds nothing.
            using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
            {
                await WithBucketAsync(async (http, url) =>
                {
                    string bucket = BucketOf(url);
                    await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } }, ct).ConfigureAwait(false);
                    string etag = await PutEtagAsync(http, url + "/v", "versioned", null, ct);
                    await ExpectErrorAsync(http, HttpMethod.Delete, url + "/v", null, H("If-Match", OtherEtag), 412, "PreconditionFailed", "If-Match", "a stale If-Match in a versioned bucket", ct);
                    ListVersionsResponse before = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                    Check.Equal(1, before.Versions.Count, "no delete marker after the refused delete");
                    using (HttpResponseMessage del = await SendAsync(http, HttpMethod.Delete, url + "/v", null, H("If-Match", etag), ct).ConfigureAwait(false))
                    {
                        Check.Equal(204, (int)del.StatusCode, "a matching If-Match in a versioned bucket");
                        Check.Equal("true", HeaderOf(del, "x-amz-delete-marker"), "a delete marker was added");
                    }
                    ListVersionsResponse after = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                    foreach (S3ObjectVersion v in after.Versions)
                    {
                        await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = v.Key, VersionId = v.VersionId }, ct).ConfigureAwait(false);
                    }
                }, ct).ConfigureAwait(false);
            }
        }

        private static async Task RestAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    string k = server.BaseUrl + "/v1.0/containers/" + bucket + "/object?key=k";
                    using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, k, "rest one", H("If-None-Match", "*"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(201, (int)put.StatusCode, "REST PUT with If-None-Match: * on a missing key");
                    }
                    await ExpectRestErrorAsync(http, HttpMethod.Put, k, "rest two", H("If-None-Match", "*"), 412, "PreconditionFailed", "REST PUT with If-None-Match: * on an existing key", ct);

                    // If-Match compares the ETag S3 reports (the MD5 of a single-part string).
                    string etag;
                    using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, server.S3ServiceUrl + "/" + bucket + "/k", null, null, ct).ConfigureAwait(false))
                    {
                        etag = head.Headers.ETag?.Tag ?? String.Empty;
                    }
                    using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, k, "rest three", H("If-Match", etag), ct).ConfigureAwait(false))
                    {
                        Check.Equal(201, (int)put.StatusCode, "REST PUT with a matching If-Match");
                    }
                    await ExpectRestErrorAsync(http, HttpMethod.Put, k, "rest four", H("If-Match", etag), 412, "PreconditionFailed", "REST PUT with a stale If-Match", ct);
                    await ExpectRestErrorAsync(http, HttpMethod.Put, server.BaseUrl + "/v1.0/containers/" + bucket + "/object?key=missing", "x", H("If-Match", etag), 404, "NotFound", "REST PUT with If-Match on a missing key", ct);
                    await ExpectRestErrorAsync(http, HttpMethod.Put, k, "x", H("If-None-Match", OtherEtag), 501, null, "REST PUT with If-None-Match naming an ETag", ct);
                    Check.Equal("rest three", await GetTextAsync(http, server.S3ServiceUrl + "/" + bucket + "/k", ct), "the refused REST writes changed nothing");

                    // The JSON write takes the headers too; nooverwrite stays.
                    string json = "{\"DataBase64\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("json")) + "\"}";
                    await ExpectRestErrorAsync(http, HttpMethod.Post, k, json, With(H("If-None-Match", "*"), "Content-Type", "application/json"), 412, "PreconditionFailed", "REST POST (JSON) with If-None-Match: * on an existing key", ct);
                    using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, k + "&nooverwrite=true", "x", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(409, (int)put.StatusCode, "nooverwrite on an existing key is still 409");
                    }
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task SdkAsync(CancellationToken ct)
        {
            using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
            {
                await WithBucketAsync(async (http, url) =>
                {
                    string bucket = BucketOf(url);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "0", IfNoneMatch = "*" }, ct).ConfigureAwait(false);
                    await ExpectSdkErrorAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", IfNoneMatch = "*" }, ct), HttpStatusCode.PreconditionFailed, "PreconditionFailed", "PutObject IfNoneMatch * on an existing key").ConfigureAwait(false);
                    await ExpectSdkErrorAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "absent", ContentBody = "x", IfMatch = OtherEtag }, ct), HttpStatusCode.NotFound, "NoSuchKey", "PutObject IfMatch on a missing key").ConfigureAwait(false);

                    // A compare-and-swap loop: read, then write the next value only if the ETag still holds.
                    string etag = String.Empty;
                    for (int i = 0; i < 5; i++)
                    {
                        using (GetObjectResponse get = await s3.GetObjectAsync(bucket, "k", ct).ConfigureAwait(false))
                        using (StreamReader reader = new StreamReader(get.ResponseStream))
                        {
                            int value = Int32.Parse(await reader.ReadToEndAsync(ct).ConfigureAwait(false));
                            etag = get.ETag;
                            await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = (value + 1).ToString(), IfMatch = etag }, ct).ConfigureAwait(false);
                        }
                    }
                    Check.Equal("5", await GetTextAsync(http, url + "/k", ct), "five swaps");
                    await ExpectSdkErrorAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", IfMatch = etag }, ct), HttpStatusCode.PreconditionFailed, "PreconditionFailed", "PutObject with a stale IfMatch").ConfigureAwait(false);

                    // CopyObject, CompleteMultipartUpload, and DeleteObject.
                    await ExpectSdkErrorAsync(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "k", DestinationBucket = bucket, DestinationKey = "k", IfNoneMatch = "*", MetadataDirective = S3MetadataDirective.REPLACE }, ct), HttpStatusCode.PreconditionFailed, "PreconditionFailed", "CopyObject IfNoneMatch * onto an existing key").ConfigureAwait(false);
                    CopyObjectResponse copied = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "k", DestinationBucket = bucket, DestinationKey = "copy", IfNoneMatch = "*" }, ct).ConfigureAwait(false);
                    Check.Equal(HttpStatusCode.OK, copied.HttpStatusCode, "CopyObject IfNoneMatch * onto a missing key");

                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "copy" }, ct).ConfigureAwait(false);
                    UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "copy", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(Encoding.UTF8.GetBytes("mp")) }, ct).ConfigureAwait(false);
                    CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = "copy", UploadId = init.UploadId, IfNoneMatch = "*" };
                    complete.AddPartETags(new PartETag(1, part.ETag));
                    await ExpectSdkErrorAsync(() => s3.CompleteMultipartUploadAsync(complete, ct), HttpStatusCode.PreconditionFailed, "PreconditionFailed", "CompleteMultipartUpload IfNoneMatch * onto an existing key").ConfigureAwait(false);
                    complete.IfNoneMatch = null;
                    complete.IfMatch = copied.ETag;
                    CompleteMultipartUploadResponse done = await s3.CompleteMultipartUploadAsync(complete, ct).ConfigureAwait(false);
                    Check.Equal(HttpStatusCode.OK, done.HttpStatusCode, "CompleteMultipartUpload with a matching IfMatch");

                    await ExpectSdkErrorAsync(() => s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "copy", IfMatch = copied.ETag }, ct), HttpStatusCode.PreconditionFailed, "PreconditionFailed", "DeleteObject with a stale IfMatch").ConfigureAwait(false);
                    DeleteObjectResponse deleted = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "copy", IfMatch = done.ETag }, ct).ConfigureAwait(false);
                    Check.Equal(HttpStatusCode.NoContent, deleted.HttpStatusCode, "DeleteObject with a matching IfMatch");
                }, ct).ConfigureAwait(false);
            }
        }

        private static async Task RaceAsync(CancellationToken ct)
        {
            await WithBucketAsync(async (http, url) =>
            {
                await RaceCreateAsync(new List<string> { url }, ct).ConfigureAwait(false);
                await CompareAndSwapAsync(new List<string> { url }, 8, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task AnalyticsAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                string url = server.S3ServiceUrl + "/" + AnalyticsTestApi.NewName("s3cw");
                using (HttpResponseMessage made = await SendAsync(http, HttpMethod.Put, url, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)made.StatusCode, "CreateBucket");
                }
                await PutEtagAsync(http, url + "/k", "analytics", H("If-None-Match", "*"), ct);
                for (int i = 0; i < 2; i++) Check.Equal(412, await PutStatusAsync(http, url + "/k", "again", H("If-None-Match", "*"), ct), "412 on PutObject");
                using (HttpResponseMessage del = await SendAsync(http, HttpMethod.Delete, url + "/k", null, H("If-Match", OtherEtag), ct).ConfigureAwait(false))
                {
                    Check.Equal(412, (int)del.StatusCode, "412 on DeleteObject");
                }

                JsonElement codes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=statusCode", ct).ConfigureAwait(false);
                Check.Equal(3L, AnalyticsTestApi.RowCount(codes, "412"), "three 412s");
                JsonElement kinds = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=errorKind", ct).ConfigureAwait(false);
                Check.Equal(3L, AnalyticsTestApi.RowCount(kinds, "PreconditionFailed"), "PreconditionFailed is the error kind");
                JsonElement classes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=statusClass", ct).ConfigureAwait(false);
                Check.Equal(3L, AnalyticsTestApi.RowCount(classes, "ClientError"), "the 412s are the only client errors");
            }
        }

        private static async Task ClusterAsync(CancellationToken ct)
        {
            await using (S3Cluster cluster = await S3Cluster.StartAsync(3, ct).ConfigureAwait(false))
            {
                string bucket = DbTest.NewContainerName();
                using (HttpClient http = new HttpClient())
                {
                    using (HttpResponseMessage made = await SendAsync(http, HttpMethod.Put, cluster.S3Urls[0] + "/" + bucket, null, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)made.StatusCode, "CreateBucket on node 0");
                    }
                }
                List<string> urls = new List<string>();
                foreach (string node in cluster.S3Urls) urls.Add(node + "/" + bucket);
                for (int round = 0; round < 3; round++) await RaceCreateAsync(urls, ct, "race" + round).ConfigureAwait(false);
                await CompareAndSwapAsync(urls, 6, ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 32 writers race to create one key with If-None-Match: *, spread over the nodes given: exactly one succeeds,
        /// every other is refused with 412 or 409, and the key holds the winner's body.
        /// </summary>
        private static async Task RaceCreateAsync(List<string> bucketUrls, CancellationToken ct, string key = "race")
        {
            using (HttpClient http = new HttpClient())
            using (SemaphoreSlim start = new SemaphoreSlim(0, Writers))
            {
                List<Task<(int Status, string Body)>> writers = new List<Task<(int, string)>>();
                for (int i = 0; i < Writers; i++)
                {
                    string body = "writer-" + i;
                    string url = bucketUrls[i % bucketUrls.Count] + "/" + key;
                    writers.Add(Task.Run(async () =>
                    {
                        await start.WaitAsync(ct).ConfigureAwait(false);
                        using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url, body, H("If-None-Match", "*"), ct).ConfigureAwait(false))
                        {
                            return ((int)put.StatusCode, await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                        }
                    }, ct));
                }
                start.Release(Writers);
                (int Status, string Body)[] results = await Task.WhenAll(writers).ConfigureAwait(false);

                int winner = -1;
                for (int i = 0; i < results.Length; i++)
                {
                    if (results[i].Status == 200)
                    {
                        Check.True(winner < 0, "a second writer won: " + winner + " and " + i);
                        winner = i;
                        continue;
                    }
                    Check.True(results[i].Status == 412 || results[i].Status == 409, "writer " + i + ": 412 or 409, got " + results[i].Status + " " + results[i].Body);
                    string code = results[i].Status == 412 ? "PreconditionFailed" : "ConditionalRequestConflict";
                    Check.True(results[i].Body.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), "writer " + i + ": " + code + ", got " + results[i].Body);
                }
                Check.True(winner >= 0, "exactly one writer won (none did)");
                foreach (string bucketUrl in bucketUrls)
                {
                    Check.Equal("writer-" + winner, await GetTextAsync(http, bucketUrl + "/" + key, ct), "the key holds the winner's body, read through " + bucketUrl);
                }
            }
        }

        /// <summary>
        /// Workers spread over the nodes increment one counter with an If-Match compare-and-swap loop; a 412 or 409 means
        /// retry. No increment is lost.
        /// </summary>
        private static async Task CompareAndSwapAsync(List<string> bucketUrls, int incrementsPerWorker, CancellationToken ct)
        {
            using (HttpClient http = new HttpClient())
            {
                Check.Equal(200, await PutStatusAsync(http, bucketUrls[0] + "/counter", "0", H("If-None-Match", "*"), ct), "create the counter");
                int workers = Writers;
                int conflicts = 0;
                List<Task> tasks = new List<Task>();
                for (int w = 0; w < workers; w++)
                {
                    string url = bucketUrls[w % bucketUrls.Count] + "/counter";
                    tasks.Add(Task.Run(async () =>
                    {
                        int done = 0;
                        int attempts = 0;
                        while (done < incrementsPerWorker)
                        {
                            if (++attempts > 10000) throw new InvalidOperationException("compare-and-swap made no progress");
                            string etag;
                            int value;
                            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, null, null, ct).ConfigureAwait(false))
                            {
                                Check.Equal(200, (int)get.StatusCode, "read the counter");
                                etag = get.Headers.ETag?.Tag ?? String.Empty;
                                value = Int32.Parse(await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                            }
                            using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url, (value + 1).ToString(), H("If-Match", etag), ct).ConfigureAwait(false))
                            {
                                int status = (int)put.StatusCode;
                                if (status == 200)
                                {
                                    done++;
                                    continue;
                                }
                                string text = await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                                Check.True(status == 412 || status == 409, "a lost swap is 412 or 409, got " + status + " " + text);
                                Interlocked.Increment(ref conflicts);
                            }
                        }
                    }, ct));
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
                Check.Equal((workers * incrementsPerWorker).ToString(), await GetTextAsync(http, bucketUrls[0] + "/counter", ct), "no increment was lost (" + conflicts + " swaps retried)");
            }
        }

        private static async Task<(string UploadId, string PartEtag)> StartUploadAsync(AmazonS3Client s3, string bucket, string key, string body, CancellationToken ct)
        {
            InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = key }, ct).ConfigureAwait(false);
            UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = key, UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(Encoding.UTF8.GetBytes(body)) }, ct).ConfigureAwait(false);
            return (init.UploadId, part.ETag);
        }

        private static string CompleteXml(string partEtag)
        {
            return "<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>" + System.Security.SecurityElement.Escape(partEtag) + "</ETag></Part></CompleteMultipartUpload>";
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

        private static string BucketOf(string bucketUrl)
        {
            return bucketUrl.Substring(bucketUrl.LastIndexOf('/') + 1);
        }

        private static async Task<int> PutStatusAsync(HttpClient http, string url, string body, Dictionary<string, string>? headers, CancellationToken ct)
        {
            using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url, body, headers, ct).ConfigureAwait(false))
            {
                return (int)put.StatusCode;
            }
        }

        private static async Task<string> PutEtagAsync(HttpClient http, string url, string body, Dictionary<string, string>? headers, CancellationToken ct)
        {
            using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url, body, headers, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)put.StatusCode, "PutObject " + url + ": " + await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                return put.Headers.ETag?.Tag ?? throw new InvalidOperationException("PutObject " + url + " returned no ETag");
            }
        }

        private static async Task<string> HeadEtagAsync(HttpClient http, string url, CancellationToken ct)
        {
            using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, null, null, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)head.StatusCode, "HeadObject " + url);
                return head.Headers.ETag?.Tag ?? throw new InvalidOperationException("HeadObject " + url + " returned no ETag");
            }
        }

        private static async Task<string> GetTextAsync(HttpClient http, string url, CancellationToken ct)
        {
            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, null, null, ct).ConfigureAwait(false))
            {
                string text = await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(200, (int)get.StatusCode, "GetObject " + url + ": " + text);
                return text;
            }
        }

        private static async Task ExpectErrorAsync(HttpClient http, HttpMethod method, string url, string? body, Dictionary<string, string> headers, int status, string code, string? condition, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, body, headers, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, label + ": status, body " + text);
                Check.True(text.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": " + code + ", got " + text);
                if (condition != null) Check.True(text.Contains("<Condition>" + condition + "</Condition>", StringComparison.Ordinal), label + ": Condition " + condition + ", got " + text);
            }
        }

        private static async Task ExpectRestErrorAsync(HttpClient http, HttpMethod method, string url, string body, Dictionary<string, string> headers, int status, string? error, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, body, headers, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, label + ": status, body " + text);
                if (error != null) Check.True(text.Contains("\"" + error + "\"", StringComparison.Ordinal), label + ": " + error + ", got " + text);
            }
        }

        private static async Task ExpectSdkErrorAsync(Func<Task> call, HttpStatusCode status, string code, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, ex.StatusCode, label + ": status");
                Check.Equal(code, ex.ErrorCode, label + ": error code");
                return;
            }
            throw new InvalidOperationException(label + ": expected " + (int)status + " " + code + ", the call succeeded");
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, string? body, IDictionary<string, string>? headers, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (body != null) request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers)
                    {
                        if (request.Headers.TryAddWithoutValidation(header.Key, header.Value)) continue;
                        if (request.Content == null) request.Content = new ByteArrayContent(Array.Empty<byte>());
                        request.Content.Headers.Remove(header.Key);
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

        private static Dictionary<string, string> H(params string[] pairs)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) headers[pairs[i]] = pairs[i + 1];
            return headers;
        }

        private static Dictionary<string, string> With(Dictionary<string, string> headers, string name, string value)
        {
            Dictionary<string, string> copy = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
            copy[name] = value;
            return copy;
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// Durable nodes with S3 listeners on one fresh PostgreSQL database and one storage root.
        /// </summary>
        private sealed class S3Cluster : IAsyncDisposable
        {
            internal List<string> S3Urls { get; } = new List<string>();

            private readonly List<PepperXServer> _Nodes = new List<PepperXServer>();
            private string _DatabaseName = String.Empty;
            private string _Root = String.Empty;
            private LoggingModule? _Logging;

            internal static async Task<S3Cluster> StartAsync(int count, CancellationToken ct)
            {
                S3Cluster cluster = new S3Cluster();
                cluster._DatabaseName = await PostgresTestFixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
                cluster._Root = StorageTestHelper.NewRoot();
                cluster._Logging = new LoggingModule(Path.Combine(Path.GetTempPath(), "pepperx-s3c-" + Guid.NewGuid().ToString("N") + ".log"), FileLoggingMode.SingleLogFile, false);
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        PepperXSettings settings = new PepperXSettings();
                        settings.Database = TestEnvironment.SettingsFor(cluster._DatabaseName);
                        await TestStorage.ShareAsync(settings, cluster._Root, ct).ConfigureAwait(false);
                        settings.Cluster.NodeId = "s3-node-" + i;
                        settings.Cluster.HeartbeatIntervalSeconds = 60;
                        settings.Cluster.JanitorIntervalSeconds = 3600;
                        settings.Rest.Hostname = "127.0.0.1";
                        settings.Rest.Port = FreePort();
                        settings.S3.Enabled = true;
                        settings.S3.Hostname = "127.0.0.1";
                        settings.S3.Port = FreePort();
                        settings.Resp.Enabled = false;
                        settings.Websocket.Enabled = false;
                        settings.Mcp.Enabled = false;
                        PepperXServer node = new PepperXServer(settings, cluster._Logging);
                        cluster._Nodes.Add(node);
                        await node.StartAsync(ct).ConfigureAwait(false);
                        cluster.S3Urls.Add("http://127.0.0.1:" + settings.S3.Port);
                    }
                    return cluster;
                }
                catch
                {
                    await cluster.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            public async ValueTask DisposeAsync()
            {
                for (int i = _Nodes.Count - 1; i >= 0; i--)
                {
                    try { await _Nodes[i].StopAsync().ConfigureAwait(false); } catch (Exception) { }
                }
                if (!String.IsNullOrEmpty(_DatabaseName)) await PostgresTestFixture.DropDatabaseAsync(_DatabaseName).ConfigureAwait(false);
                if (!String.IsNullOrEmpty(_Root)) StorageTestHelper.Cleanup(_Root);
                _Logging?.Dispose();
            }

            private static int FreePort()
            {
                TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();
                return port;
            }
        }

        #endregion
    }
}
