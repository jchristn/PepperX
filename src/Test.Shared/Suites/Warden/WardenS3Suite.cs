namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading.Tasks;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// W9: the S3 data plane's parts. SigV4 against AWS's published example values, signature parsing, operation
    /// classification, the outbound rewrite, and SigV4 authentication against the identity store (presigned URLs, clock
    /// skew edges, wrong secret, wrong tenant, credential states).
    /// </summary>
    public static class WardenS3Suite
    {
        private const string ExampleAccessKey = "AKIAIOSFODNN7EXAMPLE";
        private const string ExampleSecret = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";
        private const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "WardenS3",
                displayName: "Warden S3 data plane",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenS3", "KnownAnswers", "SigV4 reproduces AWS's published S3 and test-suite signatures", _ => KnownAnswersAsync()),
                    new TestCaseDescriptor("WardenS3", "Parse", "Malformed, SigV2, mixed, and unsigned-header requests are refused with S3 codes", _ => ParseAsync()),
                    new TestCaseDescriptor("WardenS3", "Classify", "Path-style requests map to S3 operations; unsupported subresources are unmapped", _ => ClassifyAsync()),
                    new TestCaseDescriptor("WardenS3", "Rewrite", "Backend names become frontend names in elements, paths, and Location only", _ => RewriteAsync()),
                    new TestCaseDescriptor("WardenS3", "ListBucketsCodec", "S04: ListBuckets continuation tokens round-trip only in their own scope and are opaque, max-buckets parses as Amazon S3 does, bucket-region is checked against the configured regions with Amazon S3's two messages, BucketRegion only with an argument, and the ListAllMyBucketsResult and InvalidArgument bodies keep Amazon S3's element order", _ => WardenS3ListBucketsCases.CodecAsync()),
                    new TestCaseDescriptor("WardenS3", "Authenticate", "SigV4 header and presigned authentication, skew edges, wrong secret, wrong tenant", _ => AuthenticateAsync())
                });
        }

        /// <summary>
        /// Sign a request in the header form, as an SDK would: every header present is signed.
        /// </summary>
        /// <param name="request">Request with its headers (Host included); gets <c>x-amz-date</c>,
        /// <c>x-amz-content-sha256</c> (when absent), and <c>Authorization</c>.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secret">Secret key.</param>
        /// <param name="when">Signing time, UTC.</param>
        /// <param name="region">Region.</param>
        /// <param name="service">Service.</param>
        public static void SignHeader(SigV4Request request, string accessKey, string secret, DateTime when, string region = "us-west-1", string service = "s3")
        {
            Dictionary<string, string> headers = request.Headers;
            headers.Remove("Authorization");
            headers["x-amz-date"] = when.ToString(SigV4.DateFormat, CultureInfo.InvariantCulture);
            if (!headers.ContainsKey("x-amz-content-sha256")) headers["x-amz-content-sha256"] = SigV4.UnsignedPayload;
            request.Headers = headers;
            SigV4Signature sig = Scope(accessKey, when, region, service);
            List<string> names = new List<string>();
            foreach (string name in request.Headers.Keys) names.Add(name.ToLowerInvariant());
            names.Sort(StringComparer.Ordinal);
            sig.SignedHeaders = names;
            sig.PayloadHash = request.Headers["x-amz-content-sha256"];
            string signature = SigV4.Compute(request, sig, secret);
            headers = request.Headers;
            headers["Authorization"] = SigV4.Algorithm + " Credential=" + accessKey + "/" + sig.ScopeDate + "/" + region + "/" + service + "/aws4_request, SignedHeaders=" + String.Join(";", names) + ", Signature=" + signature;
            request.Headers = headers;
        }

        /// <summary>
        /// Presign a request: adds the <c>X-Amz-*</c> parameters (host signed) to its query.
        /// </summary>
        /// <param name="request">Request with its Host header and any other query.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secret">Secret key.</param>
        /// <param name="when">Signing time, UTC.</param>
        /// <param name="expiresSeconds">Lifetime.</param>
        /// <param name="region">Region.</param>
        /// <param name="service">Service the credential scope names.</param>
        /// <param name="scopeDate">Credential scope date, or null for the signing date.</param>
        public static void Presign(SigV4Request request, string accessKey, string secret, DateTime when, int expiresSeconds, string region = "us-west-1", string service = "s3", string? scopeDate = null)
        {
            SigV4Signature sig = Scope(accessKey, when, region, service);
            if (scopeDate != null) sig.ScopeDate = scopeDate;
            sig.IsPresigned = true;
            sig.SignedHeaders = new List<string> { "host" };
            sig.ExpiresSeconds = expiresSeconds;
            string query = "X-Amz-Algorithm=AWS4-HMAC-SHA256"
                + "&X-Amz-Credential=" + Uri.EscapeDataString(accessKey + "/" + sig.Scope)
                + "&X-Amz-Date=" + sig.AmzDate
                + "&X-Amz-Expires=" + expiresSeconds.ToString(CultureInfo.InvariantCulture)
                + "&X-Amz-SignedHeaders=host";
            request.RawQuery = String.IsNullOrEmpty(request.RawQuery) ? query : request.RawQuery + "&" + query;
            string signature = SigV4.Compute(request, sig, secret);
            request.RawQuery = request.RawQuery + "&X-Amz-Signature=" + signature;
        }

        private static SigV4Signature Scope(string accessKey, DateTime when, string region, string service)
        {
            SigV4Signature sig = new SigV4Signature();
            sig.AccessKey = accessKey;
            sig.SignedUtc = when;
            sig.AmzDate = when.ToString(SigV4.DateFormat, CultureInfo.InvariantCulture);
            sig.ScopeDate = when.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            sig.Region = region;
            sig.Service = service;
            sig.Terminator = SigV4.Terminator;
            return sig;
        }

        private static Task KnownAnswersAsync()
        {
            // Amazon S3 API Reference, "Signature Calculations for the Authorization Header: Transferring Payload in a
            // Single Chunk" and "... in Multiple Chunks", and "Authenticating Requests: Using Query Parameters".
            Vector("GET Object", "GET", "/test.txt", "", "host;range;x-amz-content-sha256;x-amz-date", "f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41",
                "Host", "examplebucket.s3.amazonaws.com", "Range", "bytes=0-9", "x-amz-content-sha256", EmptySha256, "x-amz-date", "20130524T000000Z");
            Vector("PUT Object", "PUT", "/test$file.text", "", "date;host;x-amz-content-sha256;x-amz-date;x-amz-storage-class", "98ad721746da40c64f1a55b78f14c238d841ea1380cd77a1b5971af0ece108bd",
                "Host", "examplebucket.s3.amazonaws.com", "Date", "Fri, 24 May 2013 00:00:00 GMT", "x-amz-date", "20130524T000000Z", "x-amz-storage-class", "REDUCED_REDUNDANCY",
                "x-amz-content-sha256", "44ce7dd67c959e0d3524ffac1771dfbba87d2b6b4b4e99e42034a8b803f8b072");
            Vector("GET Bucket lifecycle", "GET", "/", "lifecycle", "host;x-amz-content-sha256;x-amz-date", "fea454ca298b7da1c68078a5d1bdbfbbe0d65c699e0f91ac7a200a0136783543",
                "Host", "examplebucket.s3.amazonaws.com", "x-amz-date", "20130524T000000Z", "x-amz-content-sha256", EmptySha256);
            Vector("GET Bucket (list objects)", "GET", "/", "max-keys=2&prefix=J", "host;x-amz-content-sha256;x-amz-date", "34b48302e7b5fa45bde8084f4b7868a86f0a534bc59db6670ed5711ef69dc6f7",
                "Host", "examplebucket.s3.amazonaws.com", "x-amz-date", "20130524T000000Z", "x-amz-content-sha256", EmptySha256);
            Vector("streaming seed", "PUT", "/examplebucket/chunkObject.txt", "", "content-encoding;content-length;host;x-amz-content-sha256;x-amz-date;x-amz-decoded-content-length;x-amz-storage-class", "4f232c4386841ef735655705268965c44a0e4690baa4adea153f7db9fa80a0a9",
                "Host", "s3.amazonaws.com", "x-amz-date", "20130524T000000Z", "x-amz-storage-class", "REDUCED_REDUNDANCY", "x-amz-content-sha256", SigV4.StreamingPayload,
                "Content-Encoding", "aws-chunked", "x-amz-decoded-content-length", "66560", "Content-Length", "66824");

            SigV4Request presigned = new SigV4Request();
            presigned.Method = "GET";
            presigned.RawPath = "/test.txt";
            presigned.RawQuery = "X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20130524%2Fus-east-1%2Fs3%2Faws4_request&X-Amz-Date=20130524T000000Z&X-Amz-Expires=86400&X-Amz-SignedHeaders=host&X-Amz-Signature=aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404";
            presigned.Headers = Headers("Host", "examplebucket.s3.amazonaws.com");
            SigV4ParseResult parsed = SigV4.Parse(presigned);
            Check.True(parsed.IsValid, "presigned example parses: " + parsed.Message);
            Check.True(parsed.Signature!.IsPresigned, "presigned form");
            Check.Equal(86400, parsed.Signature.ExpiresSeconds ?? 0, "expires");
            Check.Equal("aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404", SigV4.Compute(presigned, parsed.Signature, ExampleSecret), "presigned URL signature");

            // AWS SigV4 test suite (service "service", 2015-08-30): get-vanilla and get-vanilla-query-order-key-case.
            const string suiteSecret = "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY";
            SigV4Signature vanilla = new SigV4Signature();
            vanilla.AccessKey = ExampleAccessKey;
            vanilla.AmzDate = "20150830T123600Z";
            vanilla.ScopeDate = "20150830";
            vanilla.Region = "us-east-1";
            vanilla.Service = "service";
            vanilla.Terminator = SigV4.Terminator;
            vanilla.SignedHeaders = new List<string> { "host", "x-amz-date" };
            vanilla.PayloadHash = EmptySha256;
            SigV4Request plain = new SigV4Request();
            plain.Method = "GET";
            plain.RawPath = "/";
            plain.Headers = Headers("Host", "example.amazonaws.com", "X-Amz-Date", "20150830T123600Z");
            Check.Equal("5fa00fa31553b73ebf1942676e86291e8372ff2a2260956d9b8aae1d763fbf31", SigV4.Compute(plain, vanilla, suiteSecret), "get-vanilla");
            plain.RawQuery = "Param2=value2&Param1=value1";
            Check.Equal("b97d918cfa904a5beff61c982a1b6f458b799221646efd99d3219ec94cdf2500", SigV4.Compute(plain, vanilla, suiteSecret), "get-vanilla-query-order-key-case");

            Check.Equal("/a%20b/c%2Bd/%E1%88%B4", SigV4.CanonicalUri("/a%20b/c+d/%E1%88%B4"), "path decoded once and encoded once, slashes kept");
            Check.Equal("a=%2F&b=&c=x%20y", SigV4.CanonicalQuery("c=x%20y&b&a=/", false), "query sorted and encoded");
            Check.True(SigV4.Matches("ABCDEF", "abcdef"), "signatures compare case-insensitively");
            Check.False(SigV4.Matches("abcdef", "abcdee"), "different signatures do not match");
            return Task.CompletedTask;
        }

        private static void Vector(string label, string method, string path, string query, string signedHeaders, string expected, params string[] headers)
        {
            SigV4Request request = new SigV4Request();
            request.Method = method;
            request.RawPath = path;
            request.RawQuery = query;
            Dictionary<string, string> h = Headers(headers);
            h["Authorization"] = SigV4.Algorithm + " Credential=" + ExampleAccessKey + "/20130524/us-east-1/s3/aws4_request,SignedHeaders=" + signedHeaders + ",Signature=" + expected;
            request.Headers = h;
            SigV4ParseResult parsed = SigV4.Parse(request);
            Check.True(parsed.IsValid, label + " parses: " + parsed.Message);
            Check.Equal(expected, SigV4.Compute(request, parsed.Signature!, ExampleSecret), label + " signature");
            Check.False(SigV4.Matches(SigV4.Compute(request, parsed.Signature!, ExampleSecret + "x"), expected), label + " fails with another secret");
        }

        private static Task ParseAsync()
        {
            SigV4Request anonymous = Request("GET", "/bucket/key", "", "Host", "127.0.0.1");
            SigV4ParseResult none = SigV4.Parse(anonymous);
            Check.False(none.Presented, "no authentication presented");

            ExpectParseError(Request("GET", "/", "", "Host", "h", "Authorization", "AWS AKID:c2lnbmF0dXJl"), 400, S3ErrorCodes.InvalidRequest, "Signature Version 2");
            ExpectParseError(Request("GET", "/", "", "Host", "h", "Authorization", "Bearer abc"), 400, S3ErrorCodes.AuthorizationHeaderMalformed, "bearer on the S3 port");

            SigV4Request good = Request("GET", "/bucket/key", "", "Host", "127.0.0.1:8001");
            SignHeader(good, "access_key", "secret", new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc));
            Check.True(SigV4.Parse(good).IsValid, "a signed request parses");

            SigV4Request both = Request("GET", "/bucket/key", "X-Amz-Algorithm=AWS4-HMAC-SHA256", "Host", "h");
            both.Headers = Merge(good.Headers, "Host", "h");
            ExpectParseError(both, 400, S3ErrorCodes.InvalidArgument, "header and query authentication together (S01.4 PRE-4)");
            Check.Equal(SigV4Presign.MixedAuthenticationMessage, SigV4.Parse(both).Message, "Amazon S3's message for two authentication mechanisms");

            SigV4Request bothV2 = Request("GET", "/bucket/key", "AWSAccessKeyId=AKID&Expires=1893456000&Signature=abc", "Host", "h");
            bothV2.Headers = Merge(good.Headers, "Host", "h");
            ExpectParseError(bothV2, 400, S3ErrorCodes.InvalidArgument, "a SigV2 presigned query with a SigV4 header (S01.4 PRE-5)");

            SigV4Request noPayload = Request("GET", "/bucket/key", "", "Host", "127.0.0.1");
            SignHeader(noPayload, "access_key", "secret", DateTime.UtcNow);
            Dictionary<string, string> stripped = noPayload.Headers;
            stripped.Remove("x-amz-content-sha256");
            noPayload.Headers = stripped;
            ExpectParseError(noPayload, 400, S3ErrorCodes.InvalidRequest, "missing x-amz-content-sha256");

            SigV4Request badPayload = Request("GET", "/bucket/key", "", "Host", "127.0.0.1", "x-amz-content-sha256", "not-a-hash");
            SignHeader(badPayload, "access_key", "secret", DateTime.UtcNow);
            ExpectParseError(badPayload, 400, S3ErrorCodes.InvalidArgument, "unknown payload hash");

            SigV4Request unsigned = Request("GET", "/bucket/key", "", "Host", "127.0.0.1");
            SignHeader(unsigned, "access_key", "secret", DateTime.UtcNow);
            unsigned.Headers = Merge(unsigned.Headers, "x-amz-meta-added", "later");
            ExpectParseError(unsigned, 403, S3ErrorCodes.AccessDenied, "an x-amz header added after signing");

            SigV4Request noHost = Request("GET", "/bucket/key", "", "Host", "h", "x-amz-date", "20261209T120000Z", "x-amz-content-sha256", SigV4.UnsignedPayload,
                "Authorization", "AWS4-HMAC-SHA256 Credential=a/20261209/us-west-1/s3/aws4_request, SignedHeaders=x-amz-content-sha256;x-amz-date, Signature=" + new string('a', 64));
            ExpectParseError(noHost, 400, S3ErrorCodes.AuthorizationHeaderMalformed, "host not signed");

            SigV4Request shortCredential = Request("GET", "/", "", "Host", "h", "x-amz-date", "20261209T120000Z", "x-amz-content-sha256", SigV4.UnsignedPayload,
                "Authorization", "AWS4-HMAC-SHA256 Credential=a/20261209/us-west-1, SignedHeaders=host, Signature=" + new string('a', 64));
            ExpectParseError(shortCredential, 400, S3ErrorCodes.AuthorizationHeaderMalformed, "credential without a full scope");

            SigV4Request noDate = Request("GET", "/", "", "Host", "h", "x-amz-content-sha256", SigV4.UnsignedPayload,
                "Authorization", "AWS4-HMAC-SHA256 Credential=a/20261209/us-west-1/s3/aws4_request, SignedHeaders=host, Signature=" + new string('a', 64));
            ExpectParseError(noDate, 403, S3ErrorCodes.AccessDenied, "no date");

            ExpectParseError(Request("GET", "/b/k", "X-Amz-Algorithm=AWS4-HMAC-SHA1&X-Amz-Signature=abc", "Host", "h"), 400, S3ErrorCodes.AuthorizationQueryParametersError, "presign with another algorithm");
            ExpectParseError(Request("GET", "/b/k", "X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Credential=a%2F20261209%2Fus-west-1%2Fs3%2Faws4_request", "Host", "h"), 400, S3ErrorCodes.AuthorizationQueryParametersError, "presign missing parameters");

            SigV4Request presign = Request("GET", "/b/k", "", "Host", "h");
            Presign(presign, "access_key", "secret", DateTime.UtcNow, 60);
            presign.RawQuery = presign.RawQuery.Replace("X-Amz-Expires=60", "X-Amz-Expires=-5", StringComparison.Ordinal);
            ExpectParseError(presign, 400, S3ErrorCodes.AuthorizationQueryParametersError, "negative expiry");

            // S01.4 PRE-3: X-Amz-Expires=0 parses; it is an expired URL, not a malformed one.
            SigV4Request zero = Request("GET", "/b/k", "", "Host", "h");
            Presign(zero, "access_key", "secret", DateTime.UtcNow, 0);
            SigV4ParseResult zeroParsed = SigV4.Parse(zero);
            Check.True(zeroParsed.IsValid, "X-Amz-Expires=0 parses: " + zeroParsed.Message);
            Check.True(SigV4Presign.IsExpired(zeroParsed.Signature!, zeroParsed.Signature!.SignedUtc), "X-Amz-Expires=0 is expired at once");

            // S01.4 PRE-1, PRE-2: Amazon S3's messages for a presigned scope naming another service or date.
            SigV4Signature scoped = new SigV4Signature { IsPresigned = true, Service = "ec2", Terminator = SigV4.Terminator, ScopeDate = "20261212", SignedUtc = new DateTime(2026, 12, 12, 1, 0, 0, DateTimeKind.Utc) };
            Check.Equal("Error parsing the X-Amz-Credential parameter; incorrect service \"ec2\". This endpoint belongs to \"s3\".", SigV4Presign.ScopeMessage(scoped, "s3"), "PRE-1 message");
            scoped.Service = "s3";
            scoped.ScopeDate = "20261211";
            Check.Equal("Invalid credential date \"20261211\". This date is not the same as X-Amz-Date: \"20261212\".", SigV4Presign.ScopeMessage(scoped, "s3"), "PRE-2 message");
            scoped.ScopeDate = "20261212";
            Check.True(SigV4Presign.ScopeMessage(scoped, "s3") == null, "a matching scope passes");
            return Task.CompletedTask;
        }

        private static void ExpectParseError(SigV4Request request, int status, string code, string label)
        {
            SigV4ParseResult result = SigV4.Parse(request);
            Check.True(result.Presented, label + ": presented");
            Check.False(result.IsValid, label + ": refused");
            Check.Equal(status, result.StatusCode, label + ": status");
            Check.Equal(code, result.ErrorCode, label + ": code (" + result.Message + ")");
        }

        private static Task ClassifyAsync()
        {
            Op("GET", "/", "", null, "ListBuckets");
            Op("PUT", "/", "", null, null);
            Op("PUT", "/photos", "", null, "CreateBucket");
            Op("PUT", "/photos/", "", null, "CreateBucket");
            Op("HEAD", "/photos", "", null, "HeadBucket");
            Op("DELETE", "/photos", "", null, "DeleteBucket");
            Op("GET", "/photos", "", null, "ListObjects");
            Op("GET", "/photos", "list-type=2&prefix=a", null, "ListObjectsV2");
            Op("GET", "/photos", "list-type=3", null, null);
            Op("GET", "/photos", "location", null, "GetBucketLocation");
            Op("GET", "/photos", "tagging", null, "GetBucketTagging");
            Op("PUT", "/photos", "tagging", null, "PutBucketTagging");
            Op("DELETE", "/photos", "tagging", null, "DeleteBucketTagging");
            Op("GET", "/photos", "uploads", null, "ListMultipartUploads");
            Op("POST", "/photos", "delete", null, "DeleteObjects");
            Op("POST", "/photos", "", null, "PostObject");
            Op("POST", "/photos", "restore", null, null);
            Op("GET", "/photos", "acl", null, "GetBucketAcl");
            Op("PUT", "/photos", "acl", null, "PutBucketAcl");
            Op("GET", "/photos", "ownershipControls", null, "GetBucketOwnershipControls");
            Op("PUT", "/photos", "ownershipControls", null, "PutBucketOwnershipControls");
            Op("DELETE", "/photos", "ownershipControls", null, null);
            Op("GET", "/photos", "policy", null, null);
            Op("PUT", "/photos", "versioning", null, "PutBucketVersioning");
            Op("GET", "/photos", "versioning", null, "GetBucketVersioning");
            Op("GET", "/photos", "versions", null, "ListObjectVersions");
            Op("GET", "/photos", "lifecycle", null, "GetBucketLifecycleConfiguration");
            Op("PUT", "/photos", "lifecycle", null, "PutBucketLifecycleConfiguration");
            Op("GET", "/photos", "policy", null, null);
            Op("GET", "/photos/a/b.txt", "", null, "GetObject");
            Op("GET", "/photos/a/b.txt", "x-id=GetObject&response-content-type=text%2Fplain", null, "GetObject");
            Op("HEAD", "/photos/a/b.txt", "", null, "HeadObject");
            Op("PUT", "/photos/a/b.txt", "", null, "PutObject");
            Op("PUT", "/photos/a/b.txt", "", "/other/x.txt", "CopyObject");
            Op("PUT", "/photos/a/b.txt", "", "arn:aws:s3:us-west-1:1:accesspoint/x/object/y", null);
            Op("PUT", "/photos/a/b.txt", "", "nokey", null);
            Op("DELETE", "/photos/a/b.txt", "", null, "DeleteObject");
            Op("GET", "/photos/a/b.txt", "tagging", null, "GetObjectTagging");
            Op("PUT", "/photos/a/b.txt", "tagging", null, "PutObjectTagging");
            Op("DELETE", "/photos/a/b.txt", "tagging", null, "DeleteObjectTagging");
            Op("POST", "/photos/a/b.txt", "uploads", null, "CreateMultipartUpload");
            Op("PUT", "/photos/a/b.txt", "partNumber=1&uploadId=u", null, "UploadPart");
            Op("PUT", "/photos/a/b.txt", "partNumber=1&uploadId=u", "photos/src", "UploadPartCopy");
            Op("POST", "/photos/a/b.txt", "uploadId=u", null, "CompleteMultipartUpload");
            Op("DELETE", "/photos/a/b.txt", "uploadId=u", null, "AbortMultipartUpload");
            Op("GET", "/photos/a/b.txt", "uploadId=u", null, "ListParts");
            Op("GET", "/photos/a/b.txt", "acl", null, "GetObjectAcl");
            Op("PUT", "/photos/a/b.txt", "acl", null, "PutObjectAcl");
            Op("GET", "/photos/a/b.txt", "acl&versionId=3HL4kqtJlcpXroDTDmJ", null, "GetObjectAcl");
            Op("DELETE", "/photos/a/b.txt", "acl", null, null);
            Op("POST", "/photos/a/b.txt", "restore", null, null);
            Op("PUT", "/photos/a/b.txt", "retention", null, null);
            Op("PATCH", "/photos/a", "", null, null);

            // The allowlist a node uses too (PepperX.Core.S3.S3Operations): a subresource PepperX does not implement never
            // falls back to the plain operation; a versionId selects a version on the operations that take one and is
            // unsupported on any other.
            Op("DELETE", "/photos", "cors", null, null);
            Op("PUT", "/photos", "cors", null, null);
            Op("DELETE", "/photos", "lifecycle", null, "DeleteBucketLifecycle");
            Op("GET", "/photos", "encryption", null, null);
            Op("PUT", "/photos", "object-lock", null, null);
            Op("GET", "/photos", "replication", null, null);
            Op("DELETE", "/photos", "CORS", null, null);
            Op("HEAD", "/photos", "acl", null, null);
            Op("DELETE", "/photos/a/b.txt", "retention", null, null);
            Op("GET", "/photos/a/b.txt", "versionId=3HL4kqtJlcpXroDTDmJ", null, "GetObject");
            Op("HEAD", "/photos/a/b.txt", "versionId=3HL4kqtJlcpXroDTDmJ", null, "HeadObject");
            Op("DELETE", "/photos/a/b.txt", "versionId=3HL4kqtJlcpXroDTDmJ", null, "DeleteObject");
            Op("GET", "/photos/a/b.txt", "tagging&versionId=3HL4kqtJlcpXroDTDmJ", null, "GetObjectTagging");
            Op("PUT", "/photos/a/b.txt", "versionId=3HL4kqtJlcpXroDTDmJ", null, null);
            Op("POST", "/photos/a/b.txt", "uploads&versionId=3HL4kqtJlcpXroDTDmJ", null, null);
            Op("GET", "/photos/a/b.txt", "versionId=null", null, "GetObject");
            Op("DELETE", "/photos/a/b.txt", "versionId=null", null, "DeleteObject");
            Op("PUT", "/photos/a/b.txt", "uploadId=u", null, null);
            Check.True(S3RequestClassifier.Classify("DELETE", "/photos", SigV4.QueryValues("cors"), null).Unsupported, "bucket cors delete is unsupported");
            Check.False(S3RequestClassifier.Classify("GET", "/photos/a/b.txt", SigV4.QueryValues("versionId=v2"), null).Unsupported, "a version ID on GetObject is supported");
            Check.True(S3RequestClassifier.Classify("PUT", "/photos/a/b.txt", SigV4.QueryValues("versionId=v2"), null).Unsupported, "a version ID on PutObject is unsupported");

            // UT-13: an operation PepperX does not implement is marked unsupported (501 NotImplemented through Warden);
            // a CopyObject whose source does not parse is an operation PepperX has, refused by Warden (403).
            Check.True(S3RequestClassifier.Classify("GET", "/photos", SigV4.QueryValues("policy"), null).Unsupported, "bucket policy is unsupported");
            Check.False(S3RequestClassifier.Classify("GET", "/photos", SigV4.QueryValues("acl"), null).Unsupported, "bucket acl is supported (S16)");
            Check.True(S3RequestClassifier.Classify("GET", "/photos", SigV4.QueryValues("acl"), null).RewritesBody, "an ACL body is rewritten (the owner, Q6)");
            Check.False(S3RequestClassifier.Classify("PUT", "/photos", SigV4.QueryValues("versioning"), null).Unsupported, "versioning is supported");
            Check.True(S3RequestClassifier.Classify("PUT", "/photos/a/b.txt", SigV4.QueryValues("retention"), null).Unsupported, "object retention is unsupported");
            Check.True(S3RequestClassifier.Classify("PATCH", "/photos/a", SigV4.QueryValues(""), null).Unsupported, "an unknown method is unsupported");
            Check.True(S3RequestClassifier.Classify("PUT", "/", SigV4.QueryValues(""), null).Unsupported, "PUT on the service is unsupported");
            Check.False(S3RequestClassifier.Classify("PUT", "/photos/a/b.txt", SigV4.QueryValues(""), "nokey").Unsupported, "a copy with a malformed source is refused, not unsupported");
            Check.False(S3RequestClassifier.Classify("PUT", "/photos/a/b.txt", SigV4.QueryValues(""), "arn:aws:s3:us-west-1:1:accesspoint/x/object/y").Unsupported, "an access point copy source is refused, not unsupported");

            S3ClassifiedRequest copy = S3RequestClassifier.Classify("PUT", "/dest/k%20ey", SigV4.QueryValues(""), "/src%2Dbucket/some%20key?versionId=null");
            Check.Equal("dest", copy.Bucket, "bucket decoded");
            Check.Equal("/k%20ey", copy.RawRemainder, "remainder kept as sent");
            Check.Equal("src-bucket", copy.CopySource!.Bucket, "copy source bucket decoded");
            Check.Equal("/wx-abc/some%20key?versionId=null", copy.CopySource.Rewrite("wx-abc"), "copy source rewrite changes only the bucket");
            Check.Equal("wx-abc/k", S3CopySource.Parse("src/k")!.Rewrite("wx-abc"), "no leading slash kept");
            Check.Equal("wx-abc%2Fa%2Fb", S3CopySource.Parse("src%2Fa%2Fb")!.Rewrite("wx-abc"), "a fully encoded copy source");
            Check.Equal("%2Fwx-abc%2Fk", S3CopySource.Parse("%2Fsrc%2Fk")!.Rewrite("wx-abc"), "an encoded leading slash");
            Check.True(S3RequestClassifier.Classify("GET", "/b", SigV4.QueryValues("list-type=2"), null).RewritesBody, "lists rewrite bodies");
            Check.False(S3RequestClassifier.Classify("GET", "/b/k", SigV4.QueryValues(""), null).RewritesBody, "object reads stream");

            Check.True(S3RequestClassifier.IsValidBucketName("abc"), "three characters");
            Check.True(S3RequestClassifier.IsValidBucketName("a-b-1"), "hyphens inside");
            Check.False(S3RequestClassifier.IsValidBucketName("ab"), "too short");
            Check.False(S3RequestClassifier.IsValidBucketName(new string('a', 64)), "too long");
            Check.False(S3RequestClassifier.IsValidBucketName("-abc"), "leading hyphen");
            Check.False(S3RequestClassifier.IsValidBucketName("Abc"), "uppercase");
            Check.False(S3RequestClassifier.IsValidBucketName("a.bc"), "dots");
            return Task.CompletedTask;
        }

        private static void Op(string method, string path, string query, string? copySource, string? expected)
        {
            S3ClassifiedRequest result = S3RequestClassifier.Classify(method, path, SigV4.QueryValues(query), copySource);
            string label = method + " " + path + (query.Length > 0 ? "?" + query : "") + (copySource != null ? " copy " + copySource : "");
            Check.Equal(expected, result.Operation, label);
            Check.Equal(expected != null, result.Scope.IsMapped, label + " mapped");
            if (expected != null) Check.False(result.Unsupported, label + " is not marked unsupported");
        }

        private static Task RewriteAsync()
        {
            Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.Ordinal);
            names["wx-backend00000000000001"] = "photos";
            names["legacy"] = "adopted";
            string list = "<ListBucketResult><Name>wx-backend00000000000001</Name><Prefix></Prefix><Contents><Key>wx-backend00000000000001/x</Key></Contents><Contents><Key>legacy</Key></Contents></ListBucketResult>";
            string rewritten = S3ResponseRewriter.RewriteXml(list, names);
            Check.True(rewritten.Contains("<Name>photos</Name>", StringComparison.Ordinal), "bucket name rewritten");
            Check.True(rewritten.Contains("<Key>wx-backend00000000000001/x</Key>", StringComparison.Ordinal), "keys untouched");
            Check.True(rewritten.Contains("<Key>legacy</Key>", StringComparison.Ordinal), "a key equal to an adopted backend name is untouched");

            string error = "<Error><Code>NoSuchKey</Code><BucketName>legacy</BucketName><Resource>/legacy/legacy</Resource><RequestId>1</RequestId></Error>";
            Check.Equal("<Error><Code>NoSuchKey</Code><BucketName>adopted</BucketName><Resource>/adopted/legacy</Resource><RequestId>1</RequestId></Error>", S3ResponseRewriter.RewriteXml(error, names), "error elements rewritten, key kept");

            string complete = "<CompleteMultipartUploadResult><Location>http://127.0.0.1:8001/wx-backend00000000000001/big</Location><Bucket>wx-backend00000000000001</Bucket><Key>big</Key></CompleteMultipartUploadResult>";
            string done = S3ResponseRewriter.RewriteXml(complete, names);
            Check.True(done.Contains("<Location>http://127.0.0.1:8001/photos/big</Location>", StringComparison.Ordinal) && done.Contains("<Bucket>photos</Bucket>", StringComparison.Ordinal), "multipart result rewritten: " + done);

            Check.Equal("/photos", S3ResponseRewriter.RewritePath("/wx-backend00000000000001", names), "Location header");
            Check.Equal("/legacyish/k", S3ResponseRewriter.RewritePath("/legacyish/k", names), "only whole segments");
            Check.Equal("/adopted?x=1", S3ResponseRewriter.RewritePath("/legacy?x=1", names), "segment before a query");
            // S17.3: on a virtual-hosted request, paths in the host's bucket lose the bucket segment; other buckets are renamed.
            string virtualDone = S3ResponseRewriter.RewriteXml(complete, names, "wx-backend00000000000001");
            Check.True(virtualDone.Contains("<Location>http://127.0.0.1:8001/big</Location>", StringComparison.Ordinal) && virtualDone.Contains("<Bucket>photos</Bucket>", StringComparison.Ordinal), "virtual-hosted multipart result: " + virtualDone);
            Check.Equal("/a/b", S3ResponseRewriter.RewritePath("/wx-backend00000000000001/a/b", names, "wx-backend00000000000001"), "virtual-hosted Resource is the key alone");
            Check.Equal("/", S3ResponseRewriter.RewritePath("/wx-backend00000000000001", names, "wx-backend00000000000001"), "virtual-hosted bucket path is /");
            Check.Equal("/?x=1", S3ResponseRewriter.RewritePath("/wx-backend00000000000001?x=1", names, "wx-backend00000000000001"), "virtual-hosted bucket path before a query");
            Check.Equal("/adopted/k", S3ResponseRewriter.RewritePath("/legacy/k", names, "wx-backend00000000000001"), "another bucket keeps its (frontend) segment");

            // S01.4: an absolute Location names the origin the client addressed, not the node; Resource is untouched.
            string publicDone = S3ResponseRewriter.RewriteXml(complete, names, null, "https://warden.example.com:8443");
            Check.True(publicDone.Contains("<Location>https://warden.example.com:8443/photos/big</Location>", StringComparison.Ordinal), "path-style Location on the public origin: " + publicDone);
            string publicVirtual = S3ResponseRewriter.RewriteXml(complete, names, "wx-backend00000000000001", "https://photos.s3.example.com");
            Check.True(publicVirtual.Contains("<Location>https://photos.s3.example.com/big</Location>", StringComparison.Ordinal), "virtual-hosted Location on the bucket's host: " + publicVirtual);
            Check.Equal("<Error><Code>NoSuchKey</Code><BucketName>adopted</BucketName><Resource>/adopted/legacy</Resource><RequestId>1</RequestId></Error>", S3ResponseRewriter.RewriteXml(error, names, null, "https://warden.example.com"), "Resource keeps its path");
            Check.Equal("/photos/big", S3ResponseRewriter.ReplaceOrigin("/photos/big", "https://w"), "a relative path is unchanged");
            Check.Equal("https://w/", S3ResponseRewriter.ReplaceOrigin("http://node:8001", "https://w/"), "a URL without a path gets /");
            Check.Equal("http://node/x", S3ResponseRewriter.ReplaceOrigin("http://node/x", null), "no origin, no change");

            string unchanged = "<Other>wx-backend00000000000001</Other>";
            Check.True(ReferenceEquals(unchanged, S3ResponseRewriter.RewriteXml(unchanged, names)) || S3ResponseRewriter.RewriteXml(unchanged, names) == unchanged, "other elements untouched");

            // Q6, S16: the node's owner becomes the tenant inside Owner, Initiator, and Grantee only.
            string acl = S3AccessControl.PolicyXml("pepperx", "pepperx");
            string tenantAcl = S3OwnerRewriter.Rewrite(acl, "ten_1", "Acme & Co");
            Check.Equal(S3AccessControl.PolicyXml("ten_1", "Acme & Co"), tenantAcl, "ACL owner and grantee rewritten, the name escaped");
            string parts = "<ListPartsResult><Bucket>b</Bucket><Key>pepperx</Key><Initiator><ID>pepperx</ID><DisplayName>pepperx</DisplayName></Initiator><Owner><ID>pepperx</ID><DisplayName>pepperx</DisplayName></Owner></ListPartsResult>";
            Check.Equal("<ListPartsResult><Bucket>b</Bucket><Key>pepperx</Key><Initiator><ID>ten_1</ID><DisplayName>Acme</DisplayName></Initiator><Owner><ID>ten_1</ID><DisplayName>Acme</DisplayName></Owner></ListPartsResult>", S3OwnerRewriter.Rewrite(parts, "ten_1", "Acme"), "initiator and owner rewritten, a key named pepperx kept");
            string lifecycle = "<LifecycleConfiguration><Rule><ID>pepperx</ID></Rule></LifecycleConfiguration>";
            Check.Equal(lifecycle, S3OwnerRewriter.Rewrite(lifecycle, "ten_1", "Acme"), "an ID outside an owner is kept");
            string other = "<Owner><ID>someone</ID><DisplayName>x</DisplayName></Owner>";
            Check.Equal(other, S3OwnerRewriter.Rewrite(other, "ten_1", "Acme"), "an owner other than the node's is kept");
            Check.Equal(String.Empty, S3OwnerRewriter.Rewrite(null, "ten_1", "Acme"), "null is empty");
            return Task.CompletedTask;
        }

        private static async Task AuthenticateAsync()
        {
            await using (WardenAuthFixture f = await WardenAuthFixture.OpenAsync().ConfigureAwait(false))
            {
                S3Options options = new S3Options();
                Tenant a = await f.Identity.TenantAsync("tenant-a").ConfigureAwait(false);
                Tenant b = await f.Identity.TenantAsync("tenant-b").ConfigureAwait(false);
                User owner = await f.Identity.UserAsync(a.Id, "owner@a.example").ConfigureAwait(false);
                User other = await f.Identity.UserAsync(b.Id, "owner@b.example").ConfigureAwait(false);
                CredentialSecret cred = await f.CredentialAsync(a.Id, owner.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);
                CredentialSecret signedOnly = await f.CredentialAsync(a.Id, owner.Id, AuthModeEnum.SignedRequest).ConfigureAwait(false);
                CredentialSecret direct = await f.CredentialAsync(a.Id, owner.Id, AuthModeEnum.DirectHeader).ConfigureAwait(false);
                CredentialSecret credB = await f.CredentialAsync(b.Id, other.Id, AuthModeEnum.Hybrid).ConfigureAwait(false);
                string key = cred.Credential.AccessKey;
                string secret = cred.SecretKey;
                DateTime t0 = f.Now;
                int ip = 1;

                RequestContext ok = await Run(f, options, Header(key, secret, t0), "10.1.0." + ip++).ConfigureAwait(false);
                Check.True(ok.IsAuthenticated, "header signature authenticates");
                Check.Equal(a.Id, ok.TenantId, "tenant from the credential");
                Check.Equal(PrincipalTypeEnum.Credential, ok.Authentication.PrincipalType, "credential principal");
                Check.Equal(AuthSchemeEnum.AccessKeySignature, ok.Authentication.Scheme, "scheme");
                Check.True((await Run(f, options, Header(signedOnly.Credential.AccessKey, signedOnly.SecretKey, t0), "10.1.0." + ip++).ConfigureAwait(false)).IsAuthenticated, "SignedRequest credentials sign");
                Check.True((await Run(f, options, Header(credB.Credential.AccessKey, credB.SecretKey, t0), "10.1.0." + ip++).ConfigureAwait(false)).TenantId == b.Id, "tenant B's credential lands in tenant B");

                await Refused(f, options, Header(key, secret + "x", t0), 403, S3ErrorCodes.AccessDenied, AuthenticationResultEnum.Invalid, "wrong secret", "10.1.0." + ip++).ConfigureAwait(false);
                await Refused(f, options, Header(key, credB.SecretKey, t0), 403, S3ErrorCodes.AccessDenied, AuthenticationResultEnum.Invalid, "another tenant's secret", "10.1.0." + ip++).ConfigureAwait(false);
                await Refused(f, options, Header("access_unknownunknownunknownunknown00", secret, t0), 403, S3ErrorCodes.AccessDenied, AuthenticationResultEnum.NotFound, "unknown access key", "10.1.0." + ip++).ConfigureAwait(false);
                await Refused(f, options, Header(direct.Credential.AccessKey, direct.SecretKey, t0), 403, S3ErrorCodes.AccessDenied, AuthenticationResultEnum.Invalid, "DirectHeader credentials cannot sign", "10.1.0." + ip++).ConfigureAwait(false);
                await Refused(f, options, Header(key, secret, t0, "eu-west-1"), 400, S3ErrorCodes.AuthorizationHeaderMalformed, AuthenticationResultEnum.Invalid, "wrong region", "10.1.0." + ip++).ConfigureAwait(false);
                await Refused(f, options, Header(key, secret, t0, "us-west-1", "s3x"), 400, S3ErrorCodes.AuthorizationHeaderMalformed, AuthenticationResultEnum.Invalid, "wrong service", "10.1.0." + ip++).ConfigureAwait(false);

                SigV4Request wrongScopeDate = Header(key, secret, t0);
                Dictionary<string, string> h = wrongScopeDate.Headers;
                string yesterday = t0.AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                h["Authorization"] = h["Authorization"].Replace("/" + t0.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "/", "/" + yesterday + "/", StringComparison.Ordinal);
                wrongScopeDate.Headers = h;
                await Refused(f, options, wrongScopeDate, 400, S3ErrorCodes.AuthorizationHeaderMalformed, AuthenticationResultEnum.Invalid, "scope date differs from x-amz-date", "10.1.0." + ip++).ConfigureAwait(false);

                SigV4Request tenantHeader = Request("GET", "/bucket/key", "", "Host", "127.0.0.1:8001", "x-tenant-guid", b.Id);
                SignHeader(tenantHeader, key, secret, t0);
                await Refused(f, options, tenantHeader, 400, S3ErrorCodes.InvalidRequest, AuthenticationResultEnum.Conflict, "x-tenant-guid naming another tenant", "10.1.0." + ip++).ConfigureAwait(false);
                SigV4Request sameTenant = Request("GET", "/bucket/key", "", "Host", "127.0.0.1:8001", "x-tenant-guid", a.Id);
                SignHeader(sameTenant, key, secret, t0);
                Check.True((await Run(f, options, sameTenant, "10.1.0." + ip++).ConfigureAwait(false)).IsAuthenticated, "x-tenant-guid naming the credential's tenant");

                // Clock skew edges: 900 s either way is accepted, 901 s is not.
                f.Now = t0.AddSeconds(900);
                Check.True((await Run(f, options, Header(key, secret, t0), "10.1.0." + ip++).ConfigureAwait(false)).IsAuthenticated, "900 s behind accepted");
                f.Now = t0.AddSeconds(-900);
                Check.True((await Run(f, options, Header(key, secret, t0), "10.1.0." + ip++).ConfigureAwait(false)).IsAuthenticated, "900 s ahead accepted");
                f.Now = t0.AddSeconds(901);
                await Refused(f, options, Header(key, secret, t0), 403, S3ErrorCodes.RequestTimeTooSkewed, AuthenticationResultEnum.Invalid, "901 s behind (replayed outside the window)", "10.1.0." + ip++).ConfigureAwait(false);
                f.Now = t0.AddSeconds(-901);
                await Refused(f, options, Header(key, secret, t0), 403, S3ErrorCodes.RequestTimeTooSkewed, AuthenticationResultEnum.Invalid, "901 s ahead", "10.1.0." + ip++).ConfigureAwait(false);

                // Presigned URLs: valid through their lifetime, refused one second after, and not before their time.
                f.Now = t0.AddSeconds(3600);
                Check.True((await Run(f, options, Presigned(key, secret, t0, 3600), "10.1.0." + ip++).ConfigureAwait(false)).IsAuthenticated, "presigned URL at the end of its lifetime");
                f.Now = t0.AddSeconds(3601);
                await Refused(f, options, Presigned(key, secret, t0, 3600), 403, S3ErrorCodes.AccessDenied, AuthenticationResultEnum.Invalid, "expired presigned URL", "10.1.0." + ip++).ConfigureAwait(false);
                f.Now = t0.AddSeconds(-901);
                await Refused(f, options, Presigned(key, secret, t0, 3600), 403, S3ErrorCodes.AccessDenied, AuthenticationResultEnum.Invalid, "presigned URL not yet valid", "10.1.0." + ip++).ConfigureAwait(false);
                f.Now = t0;
                await Refused(f, options, Presigned(key, secret, t0, 604801), 400, S3ErrorCodes.AuthorizationQueryParametersError, AuthenticationResultEnum.Invalid, "presigned URL longer than a week", "10.1.0." + ip++).ConfigureAwait(false);
                await Refused(f, options, Presigned(key, secret, t0, 0), 403, S3ErrorCodes.AccessDenied, AuthenticationResultEnum.Invalid, "presigned URL with X-Amz-Expires=0 (S01.4 PRE-3)", "10.1.0." + ip++).ConfigureAwait(false);
                SigV4Request otherService = Request("GET", "/bucket/key", "", "Host", "127.0.0.1:8001");
                Presign(otherService, key, secret, t0, 60, "us-west-1", "ec2");
                await Refused(f, options, otherService, 400, S3ErrorCodes.AuthorizationQueryParametersError, AuthenticationResultEnum.Invalid, "presigned scope for another service (S01.4 PRE-1)", "10.1.0." + ip++).ConfigureAwait(false);
                SigV4Request otherDay = Request("GET", "/bucket/key", "", "Host", "127.0.0.1:8001");
                Presign(otherDay, key, secret, t0, 60, "us-west-1", "s3", t0.AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture));
                await Refused(f, options, otherDay, 400, S3ErrorCodes.AuthorizationQueryParametersError, AuthenticationResultEnum.Invalid, "presigned scope date before X-Amz-Date (S01.4 PRE-2)", "10.1.0." + ip++).ConfigureAwait(false);
                await Refused(f, options, Presigned(key, secret + "x", t0, 60), 403, S3ErrorCodes.AccessDenied, AuthenticationResultEnum.Invalid, "presigned URL with the wrong secret", "10.1.0." + ip++).ConfigureAwait(false);
                SigV4Request tampered = Presigned(key, secret, t0, 60);
                tampered.RawPath = "/bucket/other";
                await Refused(f, options, tampered, 403, S3ErrorCodes.AccessDenied, AuthenticationResultEnum.Invalid, "presigned URL used for another key", "10.1.0." + ip++).ConfigureAwait(false);

                // Streaming seed signature: verified; the chunks are not (Q11).
                SigV4Request streaming = Request("PUT", "/bucket/key", "", "Host", "127.0.0.1:8001", "x-amz-content-sha256", SigV4.StreamingPayload, "Content-Encoding", "aws-chunked", "x-amz-decoded-content-length", "5");
                SignHeader(streaming, key, secret, t0);
                Check.True((await Run(f, options, streaming, "10.1.0." + ip++).ConfigureAwait(false)).IsAuthenticated, "streaming seed signature");
                SigV4Request hashed = Request("PUT", "/bucket/key", "", "Host", "127.0.0.1:8001", "x-amz-content-sha256", EmptySha256);
                SignHeader(hashed, key, secret, t0);
                RequestContext hashedContext = new RequestContext();
                AuthenticationRequest withBody = AuthRequest(hashed, "10.1.0." + ip++);
                withBody.BodySha256 = new string('0', 64);
                AuthenticationOutcome mismatch = await f.Auth.AuthenticateS3Async(hashed, withBody, options, hashedContext).ConfigureAwait(false);
                Check.Equal(S3ErrorCodes.XAmzContentSHA256Mismatch, mismatch.ErrorCode, "buffered body hash checked");

                // Anonymous requests continue unauthenticated; the S3 surface refuses them.
                RequestContext anonymous = new RequestContext();
                AuthenticationOutcome none = await f.Auth.AuthenticateS3Async(Request("GET", "/", "", "Host", "h"), AuthRequest(Request("GET", "/", "", "Host", "h"), "10.1.0." + ip++), options, anonymous).ConfigureAwait(false);
                Check.True(none.Continue && !anonymous.IsAuthenticated, "anonymous continues unauthenticated");

                // Credential state.
                Credential disabled = cred.Credential;
                disabled.Active = false;
                await f.Credentials.UpdateAsync(a.Id, disabled).ConfigureAwait(false);
                await Refused(f, options, Header(key, secret, t0), 403, S3ErrorCodes.AccessDenied, AuthenticationResultEnum.Inactive, "disabled credential", "10.1.0." + ip++).ConfigureAwait(false);

                // Rate limit: repeated failures from one address are slowed down.
                f.Options.RateLimitAttempts = 10;
                for (int i = 0; i < 10; i++)
                {
                    await Run(f, options, Header(signedOnly.Credential.AccessKey, "wrong", t0), "10.2.0.1").ConfigureAwait(false);
                }

                RequestContext limitedContext = new RequestContext();
                AuthenticationOutcome limited = await f.Auth.AuthenticateS3Async(Header(signedOnly.Credential.AccessKey, signedOnly.SecretKey, t0), AuthRequest(Header(signedOnly.Credential.AccessKey, signedOnly.SecretKey, t0), "10.2.0.1"), options, limitedContext).ConfigureAwait(false);
                Check.Equal(503, limited.StatusCode, "rate limited");
                Check.Equal(S3ErrorCodes.SlowDown, limited.ErrorCode, "SlowDown");
                Check.True(limited.RetryAfterSeconds != null, "Retry-After");
                Check.True((await Run(f, options, Header(signedOnly.Credential.AccessKey, signedOnly.SecretKey, t0), "10.2.0.2").ConfigureAwait(false)).IsAuthenticated, "the key from another address");
            }
        }

        private static async Task<RequestContext> Run(WardenAuthFixture f, S3Options options, SigV4Request request, string sourceIp)
        {
            RequestContext context = new RequestContext();
            context.Protocol = ProtocolEnum.S3;
            AuthenticationOutcome outcome = await f.Auth.AuthenticateS3Async(request, AuthRequest(request, sourceIp), options, context).ConfigureAwait(false);
            if (!outcome.Continue) context.Authentication.FailureReason ??= outcome.ErrorCode;
            return context;
        }

        private static async Task Refused(WardenAuthFixture f, S3Options options, SigV4Request request, int status, string code, AuthenticationResultEnum result, string label, string sourceIp)
        {
            RequestContext context = new RequestContext();
            AuthenticationOutcome outcome = await f.Auth.AuthenticateS3Async(request, AuthRequest(request, sourceIp), options, context).ConfigureAwait(false);
            Check.False(outcome.Continue, label + ": refused");
            Check.Equal(status, outcome.StatusCode, label + ": status");
            Check.Equal(code, outcome.ErrorCode, label + ": code (" + context.Authentication.FailureReason + ")");
            Check.Equal(result, outcome.Result, label + ": result");
            Check.False(context.IsAuthenticated, label + ": not authenticated");
        }

        private static AuthenticationRequest AuthRequest(SigV4Request request, string sourceIp)
        {
            AuthenticationRequest auth = new AuthenticationRequest();
            auth.Protocol = ProtocolEnum.S3;
            auth.Method = request.Method;
            auth.Path = request.RawPath;
            auth.Host = "127.0.0.1";
            auth.SourceIp = sourceIp;
            auth.IsTls = false;
            auth.Headers = request.Headers;
            return auth;
        }

        private static SigV4Request Header(string key, string secret, DateTime when, string region = "us-west-1", string service = "s3")
        {
            SigV4Request request = Request("GET", "/bucket/key", "", "Host", "127.0.0.1:8001");
            SignHeader(request, key, secret, when, region, service);
            return request;
        }

        private static SigV4Request Presigned(string key, string secret, DateTime when, int expires)
        {
            SigV4Request request = Request("GET", "/bucket/key", "", "Host", "127.0.0.1:8001");
            Presign(request, key, secret, when, expires);
            return request;
        }

        private static SigV4Request Request(string method, string path, string query, params string[] headers)
        {
            SigV4Request request = new SigV4Request();
            request.Method = method;
            request.RawPath = path;
            request.RawQuery = query;
            request.Headers = Headers(headers);
            return request;
        }

        private static Dictionary<string, string> Headers(params string[] pairs)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) headers[pairs[i]] = pairs[i + 1];
            return headers;
        }

        private static Dictionary<string, string> Merge(Dictionary<string, string> headers, string name, string value)
        {
            Dictionary<string, string> merged = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
            merged[name] = value;
            return merged;
        }
    }
}
