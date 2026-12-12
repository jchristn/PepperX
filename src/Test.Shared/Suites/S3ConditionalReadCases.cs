namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using Touchstone.Core;

    /// <summary>
    /// Conditional reads on a node (S12 in <c>S3_IMPROVEMENTS_PLAN.md</c>): <c>GetObject</c> (whole, ranged, and of a
    /// named version) and <c>HeadObject</c> evaluate <c>If-Match</c>, <c>If-None-Match</c>, <c>If-Modified-Since</c>, and
    /// <c>If-Unmodified-Since</c> in RFC 9110 order with Amazon S3's precedence; <c>304</c> carries <c>ETag</c> and
    /// <c>Last-Modified</c> and no body; <c>412 PreconditionFailed</c> names the condition (no body on <c>HEAD</c>);
    /// <c>Last-Modified</c> is the time of the last write; a structured value compares its envelope's ETag; and in
    /// analytics a <c>304</c> is a success while a <c>412</c> is a client error with its own error kind. Part of
    /// <see cref="S3ProtocolSuite"/>, so it runs in Durable and Memory mode.
    /// </summary>
    public static class S3ConditionalReadCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string OtherEtag = "\"0123456789abcdef0123456789abcdef\"";
        private const string Past = "Sat, 01 Jan 2000 00:00:00 GMT";
        private const string Future = "Wed, 01 Jan 2098 00:00:00 GMT";

        /// <summary>
        /// The current time as an HTTP date: later than an object written before it, and not in the future, so an
        /// <c>If-Modified-Since</c> of it applies (one in the future is ignored, as Amazon S3 does; S01.4 probe CND-1).
        /// </summary>
        private static string Now => DateTime.UtcNow.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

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
                new TestCaseDescriptor(SuiteId, "ConditionalReadEachHeader", "S12: GetObject and HeadObject with each conditional header alone, holding and failing: 200, 304 with ETag and Last-Modified and no body, or 412 PreconditionFailed naming the condition (no body on HEAD)", ct => EachHeaderAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalReadPrecedence", "S12: the precedence pairs: a true If-Match overrides a false If-Unmodified-Since; a false If-None-Match (the tag matches) with a true If-Modified-Since is 304; If-Match and If-Unmodified-Since fail before If-None-Match", ct => PrecedenceAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalReadRanged", "S12: a ranged GetObject evaluates the conditions first: 304 and 412 as for a whole read, 412 even for an unsatisfiable range, 206 when they hold", ct => RangedAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalReadLastModified", "S12.3: Last-Modified on GetObject equals HeadObject's and ListObjects', is unchanged by a tag update, and moves forward on an overwrite, so an old If-Modified-Since and an old If-None-Match then read the new object", ct => LastModifiedAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalReadStructured", "S12.4: a structured value compares the ETag of its rendered envelope (what HeadObject reports); a change to the value changes it", ct => StructuredAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalReadVersioned", "S12: a read of a named version compares that version's ETag and write time; a missing key is 404 NoSuchKey whatever the conditions", ct => VersionedAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalReadSdk", "S12: AWSSDK.S3 EtagToNotMatch, EtagToMatch, ModifiedSinceDate, and UnmodifiedSinceDate on GetObject and GetObjectMetadata see 304 and 412", ct => SdkAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ConditionalReadAnalytics", "S12.6: in analytics a 304 is a success with no error kind and a 412 is a client error with error kind PreconditionFailed", ct => AnalyticsAsync(ct),
                    skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable")
            };
        }

        #endregion

        #region Private-Methods

        private static async Task EachHeaderAsync(CancellationToken ct)
        {
            await WithObjectAsync("hello", async (http, url, etag, lastModified) =>
            {
                string unquoted = etag.Trim('"');

                // If-Match: the ETag (quoted or not), a list that holds it, or *: 200; any other: 412.
                await ExpectOkAsync(http, url, Headers("If-Match", etag), "If-Match with the ETag", ct);
                await ExpectOkAsync(http, url, Headers("If-Match", unquoted), "If-Match with the unquoted ETag", ct);
                await ExpectOkAsync(http, url, Headers("If-Match", OtherEtag + ", " + etag), "If-Match with a list holding the ETag", ct);
                await ExpectOkAsync(http, url, Headers("If-Match", "*"), "If-Match: *", ct);
                await ExpectFailedAsync(http, url, Headers("If-Match", OtherEtag), "If-Match", "If-Match with another ETag", ct);

                // If-None-Match: the ETag (also weak, also in a list) or *: 304; any other: 200.
                await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", etag), etag, lastModified, "If-None-Match with the ETag", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", "W/" + etag), etag, lastModified, "If-None-Match with the weak ETag", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", OtherEtag + ", " + etag), etag, lastModified, "If-None-Match with a list holding the ETag", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", "*"), etag, lastModified, "If-None-Match: *", ct);
                await ExpectOkAsync(http, url, Headers("If-None-Match", OtherEtag), "If-None-Match with another ETag", ct);

                // If-Modified-Since: before the write, 200; at or after it, 304. Compared at whole seconds.
                await ExpectOkAsync(http, url, Headers("If-Modified-Since", Past), "If-Modified-Since in the past", ct);
                await ExpectOkAsync(http, url, Headers("If-Modified-Since", Http(lastModified.AddSeconds(-1))), "If-Modified-Since one second before Last-Modified", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-Modified-Since", Http(lastModified)), etag, lastModified, "If-Modified-Since at Last-Modified", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-Modified-Since", Now), etag, lastModified, "If-Modified-Since of now", ct);
                await ExpectOkAsync(http, url, Headers("If-Modified-Since", Future), "If-Modified-Since in the future is ignored, as Amazon S3 does (S01.4 CND-1)", ct);

                // If-Unmodified-Since: at or after the write, 200; before it, 412.
                await ExpectOkAsync(http, url, Headers("If-Unmodified-Since", Http(lastModified)), "If-Unmodified-Since at Last-Modified", ct);
                await ExpectOkAsync(http, url, Headers("If-Unmodified-Since", Future), "If-Unmodified-Since in the future", ct);
                await ExpectFailedAsync(http, url, Headers("If-Unmodified-Since", Past), "If-Unmodified-Since", "If-Unmodified-Since in the past", ct);

                // A date that is not an HTTP date is ignored (RFC 9110).
                await ExpectOkAsync(http, url, Headers("If-Modified-Since", "yesterday"), "an invalid If-Modified-Since", ct);
                await ExpectOkAsync(http, url, Headers("If-Unmodified-Since", "not a date"), "an invalid If-Unmodified-Since", ct);
            }, ct).ConfigureAwait(false);
        }

        private static async Task PrecedenceAsync(CancellationToken ct)
        {
            await WithObjectAsync("precedence", async (http, url, etag, lastModified) =>
            {
                // If-Match and If-Unmodified-Since: If-Match decides when present.
                await ExpectOkAsync(http, url, Headers("If-Match", etag, "If-Unmodified-Since", Past), "a true If-Match with a false If-Unmodified-Since", ct);
                await ExpectFailedAsync(http, url, Headers("If-Match", OtherEtag, "If-Unmodified-Since", Future), "If-Match", "a false If-Match with a true If-Unmodified-Since", ct);

                // If-None-Match and If-Modified-Since: If-None-Match decides when present.
                await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", etag, "If-Modified-Since", Past), etag, lastModified, "a false If-None-Match with a true If-Modified-Since", ct);
                await ExpectOkAsync(http, url, Headers("If-None-Match", OtherEtag, "If-Modified-Since", Now), "a true If-None-Match with a false If-Modified-Since", ct);

                // The 412 conditions are evaluated before the 304 ones.
                await ExpectNotModifiedAsync(http, url, Headers("If-Match", etag, "If-None-Match", etag), etag, lastModified, "a true If-Match with a false If-None-Match", ct);
                await ExpectFailedAsync(http, url, Headers("If-Match", OtherEtag, "If-None-Match", etag), "If-Match", "a false If-Match with a false If-None-Match", ct);
                await ExpectFailedAsync(http, url, Headers("If-Unmodified-Since", Past, "If-Modified-Since", Now), "If-Unmodified-Since", "a false If-Unmodified-Since with a false If-Modified-Since", ct);
                await ExpectOkAsync(http, url, Headers("If-Match", etag, "If-None-Match", OtherEtag, "If-Modified-Since", Now, "If-Unmodified-Since", Past), "all four, If-Match and If-None-Match true", ct);
            }, ct).ConfigureAwait(false);
        }

        private static async Task RangedAsync(CancellationToken ct)
        {
            await WithObjectAsync("0123456789", async (http, url, etag, lastModified) =>
            {
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, Headers("Range", "bytes=2-4", "If-Match", etag), ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)get.StatusCode, "a ranged read with a true If-Match is 206");
                    Check.Equal("234", await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "the range");
                    Check.Equal(Http(lastModified), get.Content.Headers.LastModified?.UtcDateTime.ToString("r", CultureInfo.InvariantCulture), "Last-Modified on the 206");
                }
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, Headers("Range", "bytes=-3", "If-None-Match", OtherEtag), ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)get.StatusCode, "a suffix range with a true If-None-Match is 206");
                }
                await ExpectNotModifiedAsync(http, url, Headers("Range", "bytes=2-4", "If-None-Match", etag), etag, lastModified, "a ranged read with a matching If-None-Match", ct, headToo: false);
                await ExpectNotModifiedAsync(http, url, Headers("Range", "bytes=2-4", "If-Modified-Since", Now), etag, lastModified, "a ranged read with If-Modified-Since of now", ct, headToo: false);
                await ExpectFailedAsync(http, url, Headers("Range", "bytes=2-4", "If-Match", OtherEtag), "If-Match", "a ranged read with a false If-Match", ct, headToo: false);
                await ExpectFailedAsync(http, url, Headers("Range", "bytes=100-200", "If-Match", OtherEtag), "If-Match", "an unsatisfiable range with a false If-Match", ct, headToo: false);
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, Headers("Range", "bytes=100-200", "If-Match", etag), ct).ConfigureAwait(false))
                {
                    Check.Equal(416, (int)get.StatusCode, "an unsatisfiable range with a true If-Match is still 416");
                }
            }, ct).ConfigureAwait(false);
        }

        private static async Task LastModifiedAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
                using (HttpClient http = new HttpClient())
                {
                    string url = server.S3ServiceUrl + "/" + bucket + "/lm";
                    DateTime before = TruncateToSecond(DateTime.UtcNow);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "lm", ContentBody = "first" }, ct).ConfigureAwait(false);
                    DateTime first = await HeadLastModifiedAsync(http, url, ct).ConfigureAwait(false);
                    Check.True(first >= before && first <= DateTime.UtcNow.AddSeconds(1), "Last-Modified is the time of the write: " + first.ToString("o", CultureInfo.InvariantCulture));
                    Check.Equal(first, await GetLastModifiedAsync(http, url, ct).ConfigureAwait(false), "GetObject reports the Last-Modified HeadObject reports");
                    ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct).ConfigureAwait(false);
                    Check.Equal(first, TruncateToSecond(list.S3Objects[0].LastModified!.Value.ToUniversalTime()), "ListObjects reports the same LastModified");
                    string firstEtag = (await s3.GetObjectMetadataAsync(bucket, "lm", ct).ConfigureAwait(false)).ETag;

                    // A tag update is not a write of the object: Last-Modified stays, as in Amazon S3.
                    await Task.Delay(1100, ct).ConfigureAwait(false);
                    await s3.PutObjectTaggingAsync(new PutObjectTaggingRequest { BucketName = bucket, Key = "lm", Tagging = new Tagging { TagSet = new List<Tag> { new Tag { Key = "t", Value = "v" } } } }, ct).ConfigureAwait(false);
                    Check.Equal(first, await HeadLastModifiedAsync(http, url, ct).ConfigureAwait(false), "a tag update leaves Last-Modified");
                    await ExpectNotModifiedAsync(http, url, Headers("If-Modified-Since", Http(first)), firstEtag, first, "If-Modified-Since the first write after a tag update", ct);

                    // An overwrite moves it forward, and the old validators no longer hold.
                    await Task.Delay(1100, ct).ConfigureAwait(false);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "lm", ContentBody = "second" }, ct).ConfigureAwait(false);
                    DateTime second = await HeadLastModifiedAsync(http, url, ct).ConfigureAwait(false);
                    Check.True(second > first, "an overwrite moves Last-Modified forward: " + first.ToString("o", CultureInfo.InvariantCulture) + " then " + second.ToString("o", CultureInfo.InvariantCulture));
                    Check.Equal(second, await GetLastModifiedAsync(http, url, ct).ConfigureAwait(false), "GetObject reports the new Last-Modified");
                    await ExpectOkAsync(http, url, Headers("If-Modified-Since", Http(first)), "If-Modified-Since the first write after an overwrite", ct);
                    await ExpectOkAsync(http, url, Headers("If-None-Match", firstEtag), "If-None-Match with the first ETag after an overwrite", ct);
                    await ExpectFailedAsync(http, url, Headers("If-Unmodified-Since", Http(first)), "If-Unmodified-Since", "If-Unmodified-Since the first write after an overwrite", ct);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task StructuredAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                await DataTypeApi.CommandAsync(bucket, "h", "HSET", new object?[] { "f", "v", "g", "w" }, ct).ConfigureAwait(false);
                using (HttpClient http = new HttpClient())
                {
                    string url = server.S3ServiceUrl + "/" + bucket + "/h";
                    string etag;
                    DateTime lastModified;
                    using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)head.StatusCode, "HeadObject of the hash");
                        etag = head.Headers.ETag?.Tag ?? String.Empty;
                        lastModified = head.Content.Headers.LastModified!.Value.UtcDateTime;
                    }
                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, null, ct).ConfigureAwait(false))
                    {
                        byte[] body = await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                        Check.Equal("\"" + Convert.ToHexString(System.Security.Cryptography.MD5.HashData(body)).ToLowerInvariant() + "\"", etag, "HeadObject's ETag is the MD5 of the envelope GetObject returns");
                        Check.Equal(Http(lastModified), get.Content.Headers.LastModified?.UtcDateTime.ToString("r", CultureInfo.InvariantCulture), "GetObject reports HeadObject's Last-Modified");
                    }

                    await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", etag), etag, lastModified, "a structured value with If-None-Match of its envelope ETag", ct);
                    await ExpectOkAsync(http, url, Headers("If-Match", etag), "a structured value with If-Match of its envelope ETag", ct);
                    await ExpectFailedAsync(http, url, Headers("If-Match", OtherEtag), "If-Match", "a structured value with another If-Match", ct);
                    await ExpectNotModifiedAsync(http, url, Headers("Range", "bytes=0-3", "If-None-Match", etag), etag, lastModified, "a ranged read of a structured value with If-None-Match", ct, headToo: false);

                    // A change to the value changes the envelope, so the old ETag no longer matches.
                    await DataTypeApi.CommandAsync(bucket, "h", "HSET", new object?[] { "f", "changed" }, ct).ConfigureAwait(false);
                    await ExpectOkAsync(http, url, Headers("If-None-Match", etag), "If-None-Match with the old envelope ETag after HSET", ct);
                    await ExpectFailedAsync(http, url, Headers("If-Match", etag), "If-Match", "If-Match with the old envelope ETag after HSET", ct);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task VersionedAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
                using (HttpClient http = new HttpClient())
                {
                    await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } }, ct).ConfigureAwait(false);
                    PutObjectResponse v1 = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "v", ContentBody = "version one" }, ct).ConfigureAwait(false);
                    await Task.Delay(1100, ct).ConfigureAwait(false);
                    PutObjectResponse v2 = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "v", ContentBody = "version two" }, ct).ConfigureAwait(false);
                    Check.True(!String.IsNullOrEmpty(v1.VersionId) && v1.VersionId != v2.VersionId, "two versions");

                    string url = server.S3ServiceUrl + "/" + bucket + "/v";
                    string v1Url = url + "?versionId=" + Uri.EscapeDataString(v1.VersionId);
                    DateTime v1Modified = await HeadLastModifiedAsync(http, v1Url, ct).ConfigureAwait(false);
                    DateTime v2Modified = await HeadLastModifiedAsync(http, url, ct).ConfigureAwait(false);
                    Check.True(v2Modified > v1Modified, "each version has its own Last-Modified");

                    await ExpectOkAsync(http, v1Url, Headers("If-Match", v1.ETag), "version one with If-Match of its ETag", ct);
                    await ExpectFailedAsync(http, v1Url, Headers("If-Match", v2.ETag), "If-Match", "version one with If-Match of the current ETag", ct);
                    await ExpectNotModifiedAsync(http, v1Url, Headers("If-None-Match", v1.ETag), v1.ETag, v1Modified, "version one with If-None-Match of its ETag", ct);
                    await ExpectOkAsync(http, v1Url, Headers("If-None-Match", v2.ETag), "version one with If-None-Match of the current ETag", ct);
                    await ExpectNotModifiedAsync(http, v1Url, Headers("If-Modified-Since", Http(v1Modified)), v1.ETag, v1Modified, "version one with If-Modified-Since its own write", ct);
                    await ExpectFailedAsync(http, url, Headers("If-Unmodified-Since", Http(v1Modified)), "If-Unmodified-Since", "the current version with If-Unmodified-Since version one's write", ct);
                    await ExpectNotModifiedAsync(http, v1Url, Headers("Range", "bytes=0-2", "If-None-Match", v1.ETag), v1.ETag, v1Modified, "a ranged read of version one with If-None-Match", ct, headToo: false);

                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, v1Url, Headers("If-None-Match", v1.ETag), ct).ConfigureAwait(false))
                    {
                        Check.Equal(v1.VersionId, HeaderOf(get, "x-amz-version-id"), "the 304 of a version read names the version");
                    }

                    // A missing key is 404 whatever the conditions.
                    foreach (Dictionary<string, string> conditions in new[] { Headers("If-Match", v1.ETag), Headers("If-None-Match", "*"), Headers("If-Unmodified-Since", Past) })
                    {
                        using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, server.S3ServiceUrl + "/" + bucket + "/missing", conditions, ct).ConfigureAwait(false))
                        {
                            Check.Equal(404, (int)get.StatusCode, "a missing key with conditions is 404");
                            string text = await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.True(text.Contains("<Code>NoSuchKey</Code>", StringComparison.Ordinal), "NoSuchKey: " + text);
                        }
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
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
                {
                    PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "sdk", ContentBody = "sdk body" }, ct).ConfigureAwait(false);
                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(bucket, "sdk", ct).ConfigureAwait(false);
                    DateTime lastModified = head.LastModified!.Value.ToUniversalTime();

                    await ExpectSdkStatusAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "sdk", EtagToNotMatch = put.ETag }, ct), HttpStatusCode.NotModified, "GetObject EtagToNotMatch");
                    await ExpectSdkStatusAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "sdk", EtagToMatch = OtherEtag }, ct), HttpStatusCode.PreconditionFailed, "GetObject EtagToMatch");
                    await ExpectSdkStatusAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "sdk", ModifiedSinceDate = lastModified.AddMinutes(1) }, ct), HttpStatusCode.NotModified, "GetObject ModifiedSinceDate");
                    await ExpectSdkStatusAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "sdk", UnmodifiedSinceDate = lastModified.AddDays(-1) }, ct), HttpStatusCode.PreconditionFailed, "GetObject UnmodifiedSinceDate");
                    await ExpectSdkStatusAsync(() => s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "sdk", EtagToNotMatch = put.ETag }, ct), HttpStatusCode.NotModified, "GetObjectMetadata EtagToNotMatch");
                    await ExpectSdkStatusAsync(() => s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "sdk", EtagToMatch = OtherEtag }, ct), HttpStatusCode.PreconditionFailed, "GetObjectMetadata EtagToMatch");

                    using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "sdk", EtagToMatch = put.ETag, ModifiedSinceDate = lastModified.AddDays(-1) }, ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpStatusCode.OK, get.HttpStatusCode, "GetObject whose conditions hold");
                        Check.Equal(lastModified, get.LastModified!.Value.ToUniversalTime(), "GetObject's LastModified is HeadObject's");
                    }
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task AnalyticsAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                string bucket = AnalyticsTestApi.NewName("s3cond");
                string url = server.S3ServiceUrl + "/" + bucket;
                using (HttpResponseMessage made = await SendAsync(http, HttpMethod.Put, url, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)made.StatusCode, "CreateBucket");
                }
                string etag;
                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/k", null, ct, Encoding.UTF8.GetBytes("analytics")).ConfigureAwait(false))
                {
                    etag = put.Headers.ETag?.Tag ?? String.Empty;
                }
                for (int i = 0; i < 3; i++)
                {
                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/k", Headers("If-None-Match", etag), ct).ConfigureAwait(false))
                    {
                        Check.Equal(304, (int)get.StatusCode, "304");
                    }
                }
                for (int i = 0; i < 2; i++)
                {
                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/k", Headers("If-Match", OtherEtag), ct).ConfigureAwait(false))
                    {
                        Check.Equal(412, (int)get.StatusCode, "412");
                    }
                }

                JsonElement codes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=statusCode", ct).ConfigureAwait(false);
                Check.Equal(3L, AnalyticsTestApi.RowCount(codes, "304"), "three 304s");
                Check.Equal(2L, AnalyticsTestApi.RowCount(codes, "412"), "two 412s");
                JsonElement classes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=statusClass", ct).ConfigureAwait(false);
                Check.Equal(2L, AnalyticsTestApi.RowCount(classes, "ClientError"), "the 412s are the only client errors");
                JsonElement kinds = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=errorKind", ct).ConfigureAwait(false);
                Check.Equal(2L, AnalyticsTestApi.RowCount(kinds, "PreconditionFailed"), "PreconditionFailed is an error kind");
                Check.True(AnalyticsTestApi.Row(kinds, "NotModified") == null, "NotModified is not an error kind");
            }
        }

        private static async Task WithObjectAsync(string text, Func<HttpClient, string, string, DateTime, Task> body, CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    string url = server.S3ServiceUrl + "/" + bucket + "/k";
                    string etag;
                    using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url, null, ct, Encoding.UTF8.GetBytes(text)).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)put.StatusCode, "PutObject");
                        etag = put.Headers.ETag?.Tag ?? String.Empty;
                    }
                    DateTime lastModified = await HeadLastModifiedAsync(http, url, ct).ConfigureAwait(false);
                    await body(http, url, etag, lastModified).ConfigureAwait(false);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task ExpectOkAsync(HttpClient http, string url, Dictionary<string, string> conditions, string label, CancellationToken ct)
        {
            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, conditions, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)get.StatusCode, "GetObject with " + label + ": status");
                Check.True((await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length > 0, "GetObject with " + label + ": body");
            }
            using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, conditions, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)head.StatusCode, "HeadObject with " + label + ": status");
            }
        }

        private static async Task ExpectNotModifiedAsync(HttpClient http, string url, Dictionary<string, string> conditions, string etag, DateTime lastModified, string label, CancellationToken ct, bool headToo = true)
        {
            List<HttpMethod> methods = new List<HttpMethod> { HttpMethod.Get };
            if (headToo) methods.Add(HttpMethod.Head);
            foreach (HttpMethod method in methods)
            {
                string name = (method == HttpMethod.Get ? "GetObject" : "HeadObject") + " with " + label;
                using (HttpResponseMessage response = await SendAsync(http, method, url, conditions, ct).ConfigureAwait(false))
                {
                    Check.Equal(304, (int)response.StatusCode, name + ": status");
                    Check.Equal(0, (await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, name + ": no body");
                    Check.Equal(etag, response.Headers.ETag?.Tag, name + ": ETag");
                    Check.Equal(Http(lastModified), response.Content.Headers.LastModified?.UtcDateTime.ToString("r", CultureInfo.InvariantCulture), name + ": Last-Modified");
                    Check.True(HeaderOf(response, "Content-Type") == null, name + ": no Content-Type");
                }
            }
        }

        private static async Task ExpectFailedAsync(HttpClient http, string url, Dictionary<string, string> conditions, string condition, string label, CancellationToken ct, bool headToo = true)
        {
            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, conditions, ct).ConfigureAwait(false))
            {
                Check.Equal(412, (int)get.StatusCode, "GetObject with " + label + ": status");
                string text = await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.True(text.Contains("<Code>PreconditionFailed</Code>", StringComparison.Ordinal), "GetObject with " + label + ": PreconditionFailed, got " + text);
                Check.True(text.Contains("<Condition>" + condition + "</Condition>", StringComparison.Ordinal), "GetObject with " + label + ": Condition " + condition + ", got " + text);
            }
            if (!headToo) return;
            using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, conditions, ct).ConfigureAwait(false))
            {
                Check.Equal(412, (int)head.StatusCode, "HeadObject with " + label + ": status");
                Check.Equal(0, (await head.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, "HeadObject with " + label + ": no body");
            }
        }

        private static async Task ExpectSdkStatusAsync(Func<Task> call, HttpStatusCode status, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, ex.StatusCode, label + ": status");
                return;
            }
            throw new InvalidOperationException(label + ": expected " + (int)status + ", the call succeeded");
        }

        private static async Task<DateTime> HeadLastModifiedAsync(HttpClient http, string url, CancellationToken ct)
        {
            using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, null, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)head.StatusCode, "HeadObject " + url);
                return head.Content.Headers.LastModified?.UtcDateTime ?? throw new InvalidOperationException("HeadObject " + url + " has no Last-Modified");
            }
        }

        private static async Task<DateTime> GetLastModifiedAsync(HttpClient http, string url, CancellationToken ct)
        {
            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, null, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)get.StatusCode, "GetObject " + url);
                return get.Content.Headers.LastModified?.UtcDateTime ?? throw new InvalidOperationException("GetObject " + url + " has no Last-Modified");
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

        private static DateTime TruncateToSecond(DateTime value)
        {
            return new DateTime(value.Ticks - (value.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
        }

        #endregion
    }
}
