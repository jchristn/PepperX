namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using Test.Shared.ExternalClients;
    using Touchstone.Core;

    /// <summary>
    /// W9.6: the AWS SDK for .NET through Warden's S3 listener to an in-process PepperX node (Memory mode), with the
    /// container namespace either faked (<see cref="InMemoryS3ContainerResolver"/>) or Warden's own (W7, the default
    /// wiring: <see cref="NamespaceS3ContainerResolver"/> over <c>Database.Containers</c>). CRUD, copy (with source
    /// authorization), multipart, presigned URLs, streaming uploads, ListBuckets from the namespace, backend names never
    /// shown, two tenants with the same bucket name, CreateBucket and DeleteBucket through the namespace, wrong secret,
    /// another tenant's credential, a read-only credential, expired presigned URLs, anonymous, unsupported, and
    /// virtual-host requests.
    /// </summary>
    public static class WardenS3EndToEndSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "WardenS3EndToEnd",
                displayName: "Warden S3 data plane end to end",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenS3EndToEnd", "AwsSdk", "AWS SDK through Warden to PepperX: tenants, RBAC, rewrites, presigned URLs", ct => AwsSdkAsync(false, ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "AwsSdkNamespace", "The same through Warden's own container namespace (W7): buckets are frontend containers", ct => AwsSdkAsync(true, ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "ForwardedContentType", "A body-less request whose signed Content-Type an edge dropped authenticates from X-Forwarded-Content-Type, only from a trusted proxy", ct => ForwardedContentTypeAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "BodylessContentLength", "A body-less ranged GET signed with content-length:0 (the AWS CRT client) authenticates when the edge forwarded no Content-Length", ct => BodylessContentLengthAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "ContentMd5", "Content-MD5 reaches the node unchanged through Warden: PutObject, UploadPart, DeleteObjects, tagging, versioning, and lifecycle refuse a wrong digest with 400 BadDigest and a malformed one with 400 InvalidDigest, and the preflight allows the header (S09)", ct => WardenS3ContentMd5Cases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "UploadModes", "S05: over TLS, AWSSDK.S3 at its defaults and with payload signing off, and STREAMING-UNSIGNED-PAYLOAD-TRAILER by hand, store byte-identical objects; the signed modes with placeholder chunk signatures are 403 (S19.3); a wrong decoded length is 400 IncompleteBody and SigV4a is refused", ct => UploadModesAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "ChunkSignatures", "S19.3: Warden verifies chunk and trailer signatures as it forwards: both signed modes stored byte for byte (streamed and in memory, empty body); a flipped byte mid-stream, each forged, missing, or other-key signature, a changed or missing trailer signature, a trailer on the untrailered mode are 403 SignatureDoesNotMatch with CORS, audited, and store nothing; a truncated body is 400 IncompleteBody; a refused overwrite or UploadPart changes nothing; STREAMING-UNSIGNED-PAYLOAD-TRAILER keeps the node's trailer check; a presigned PUT works and one claiming signed chunks is 403; warden_s3_chunk_signatures_total counts verified and failed", ct => WardenS3ChunkSignatureCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "ChunkSignaturesSdkModes", "S19.3: AWSSDK.S3 through Warden over HTTP at its defaults (STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER), with checksums off (STREAMING-AWS4-HMAC-SHA256-PAYLOAD), and TransferUtility multipart, each verified and stored byte for byte", ct => WardenS3ChunkSignatureCases.SdkModesAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "ChunkSignaturesBudget", "S19.3: the bytes Warden holds while a chunk is checked count against DataPlane.HookBufferBudgetBytes: over it, a signed streaming upload (in memory and streamed) is 503 SlowDown with Retry-After and stores nothing; an upload without chunk signatures still works", ct => WardenS3ChunkSignatureCases.BudgetAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "SignedPayloadHash", "L4: the node behind Warden verifies no signatures, so Warden checks x-amz-content-sha256 (a hex digest) itself, on a buffered body and, for a body that streams past the decision, as it forwards: a matching PutObject and UploadPart are stored, and a mismatched body is 400 XAmzContentSHA256Mismatch and stores nothing (a new key, small and 3 MiB, an overwrite, an UploadPart); UNSIGNED-PAYLOAD is forwarded as before", ct => WardenS3SignedPayloadCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "PresignedHeaders", "x-amz-* headers in a presigned URL's query apply through Warden, which never forwards them in the query: a copy source there cannot reach another tenant's bucket, presigned or not", ct => WardenS3PresignedHeaderCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "ChunkSignaturesSettingOff", "S19.3: DataPlane.S3Protocol.VerifyChunkSignatures defaults to true and changes live through PUT /v1.0/settings: off stores a forged chunk signature (the seed signature still checked), on again refuses it", ct => WardenS3ChunkSignatureCases.SettingOffAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "UploadModesSdks", "S05: over TLS, boto3 (tests/boto3/s3_trailers.py) and the AWS SDK for JavaScript v3 (tests/aws-sdk-js/s3_trailers.mjs) at their defaults send trailers and store byte-identical objects, single-part and multipart", ct => UploadModesSdksAsync(ct), skipReason: ExternalToolResolver.SkipReason(ExternalToolEnum.Python, ExternalToolEnum.Node, ExternalToolEnum.Npm)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "ObjectHeaders", "S08: user metadata and content headers through Warden, response-* overrides on a presigned URL, an unsigned x-amz-meta-* header refused, and the headers exposed to a browser", ct => ObjectHeadersAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "HeaderPolicy", "Warden refuses the headers PepperX cannot honor before forwarding and audits it, checks the expected bucket owner against the tenant GUID and does not forward it, and leaves AES256 to the node (S15)", ct => WardenS3HeaderPolicyCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "AccessControl", "ACLs and Object Ownership through Warden (S16): reads need Container:Read or Object:Read and writes Container:Update or Object:Update; every owner in ACLs and listings is the tenant GUID and name (Q6); an owner-only policy read through Warden writes back; non-default ACLs are refused as on the node", ct => WardenS3AccessControlCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "BucketLocation", "GetBucketLocation through Warden: the tenant's bucket answers 200 with its region, and a missing bucket or another tenant's is 404 NoSuchBucket, as on Amazon S3 and the node", ct => WardenS3BucketLocationCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "DeleteObjectIdempotent", "DeleteObject of a missing key through Warden is 204, twice in a row, unversioned and versioned (a delete marker each time); a missing bucket stays 404 NoSuchBucket, a viewer is still refused, and no failure is audited (S03)", ct => WardenS3DeleteObjectCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "ListBucketsPaging", "S04: ListBuckets through Warden with 2,500 buckets: every bucket without max-buckets, pages of 1,000 and of 7 in name order, a prefix echoed, BucketRegion on each bucket of a request with an argument and on none without, a container-scoped caller paging only its bucket, a continuation-token alone returning the rest, bucket-region (another region or not a region is 400 InvalidArgument), a bad max-buckets, and tokens bound to the tenant (another tenant's or a forged one is 400 InvalidArgument)", ct => WardenS3ListBucketsCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "ConditionalReads", "Conditional reads through Warden (S12): AWSSDK.S3 and a presigned URL get 304 with ETag and Last-Modified and no body, and 412 PreconditionFailed naming the condition; a page may send the If-* headers; nothing is audited as a failure", ct => WardenS3ConditionalReadCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "PartReads", "Part-aware reads through Warden (S14): a viewer reads a 3-part object part by part and with TransferUtility's part-based download, byte for byte; PartsCount, 416 InvalidPartNumber, and partNumber with Range (400) come from the node; a presigned part read exposes Content-Range and x-amz-mp-parts-count to a page; nothing is audited as a failure", ct => WardenS3PartReadCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "ConditionalWrites", "Conditional writes through Warden (S13): If-None-Match and If-Match on PutObject, CopyObject, CompleteMultipartUpload, and DeleteObject get 412 PreconditionFailed or 404 NoSuchKey from the node, concurrent If-None-Match: * writers have one winner, and nothing is audited as a failure", ct => WardenS3ConditionalWriteCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "Checksums", "Flexible checksums through Warden (S10): AWSSDK.S3 at its defaults and with each algorithm uploads and validates downloads, a wrong value is 400 BadDigest from the node, an unsigned x-amz-checksum-* header is refused by Warden, and a browser may send and read the checksum headers", ct => WardenS3ChecksumCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "MultipartChecksums", "Multipart checksums through Warden (S11): CreateMultipartUpload with an algorithm and type, part checksums, ListParts, COMPOSITE and FULL_OBJECT results, 400 InvalidPart for a wrong part checksum, and a part read's checksum come back as on the node; TransferUtility at its defaults validates its download; a browser may send x-amz-checksum-type and read x-amz-checksum-algorithm", ct => WardenS3MultipartChecksumCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "VirtualHosted", "S17: AWSSDK.S3 at its default virtual-hosted addressing through Warden, on a tenant S3BaseDomain and on a shared DataPlane.S3Protocol.BaseDomains entry: verified against the signed Host, resolved in the credential's tenant, forwarded path-style; Location and Resource in the request's style; another tenant's credential on a tenant domain is a conflict; path-style still works on both domains", ct => WardenS3VirtualHostCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "VirtualHostedSdks", "S17: over TLS with a wildcard certificate, boto3 (tests/boto3/s3_trailers.py) and the AWS SDK for JavaScript v3 (tests/aws-sdk-js/s3_trailers.mjs) with virtual-hosted addressing through Warden on a shared base domain store byte-identical objects, single-part and multipart", ct => WardenS3VirtualHostCases.RunSdksAsync(ct), skipReason: ExternalToolResolver.SkipReason(ExternalToolEnum.Python, ExternalToolEnum.Node, ExternalToolEnum.Npm)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "PostUploads", "S20: browser-based POST uploads through Warden: a SigV4 form from a page on another origin and AWSSDK.S3 CreatePresignedPost are verified with the credential's secret, authorized as Object:Update in its tenant, checked against the policy with the frontend bucket name, and forwarded to a node that trusts Warden; answers name the frontend bucket and Warden's origin; a wrong signature, an expired policy, a policy for another bucket, a key or size outside it, a viewer, another tenant, SigV2, a refused field, and a form over the body limit are refused and store nothing", ct => WardenS3PostObjectCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "DataPlaneParity", "S21: an S3 preflight is answered by the rules of a node's S3.CorsOrigins (200 with the requested S3 headers echoed; a header S3 does not take, a name that is not a token, another method, or another origin is 403 AccessForbidden with no CORS headers), a forwarded answer exposes the checksum, part-count, and content headers and its own x-amz-meta-* names, and DataPlane.S3Protocol.PostObjectEnabled and BaseDomains change through PUT /v1.0/settings and apply at once (a POST upload refused and audited while turned off; an invalid base domain refused)", ct => WardenS3ParityCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "Telemetry", "S25: the warden_s3_* counters through Warden: 304 and 412 as conditional outcomes read from the node's answer, a forwarded SHA256 verified and a wrong one a mismatch, a storage class Warden refuses and an ACL the node refuses by header family, the not_modified status class, and no bucket or tenant in any label", ct => WardenS3TelemetryCases.RunAsync(ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "LargeGetObject", "A 3 GiB object is uploaded and read back whole through Warden, Switchboard streaming the node's body through with the process under 256 MiB above its baseline working set; a range across the 2 GiB mark returns its bytes (S02)", ct => WardenS3StreamingCases.RunAsync(ct))
                });
        }

        private static async Task ObjectHeadersAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                int port = h.Settings.DataPlane.S3.Port;
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-md" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await CredentialAsync(h, tenant.Id, "admin@md.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("docs", ct).ConfigureAwait(false);
                    PutObjectRequest put = new PutObjectRequest { BucketName = "docs", Key = "report.csv", ContentBody = "a,b\n1,2\n", ContentType = "text/csv" };
                    put.Metadata.Add("mtime", "1700000000");
                    put.Headers.ContentDisposition = "inline";
                    put.Headers.CacheControl = "max-age=60";
                    put.Headers.ContentEncoding = "identity";
                    await s3.PutObjectAsync(put, ct).ConfigureAwait(false);

                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync("docs", "report.csv", ct).ConfigureAwait(false);
                    Check.Equal("1700000000", head.Metadata["x-amz-meta-mtime"], "user metadata through Warden");
                    Check.Equal("inline", head.Headers.ContentDisposition, "Content-Disposition through Warden");
                    Check.Equal("max-age=60", head.Headers.CacheControl, "Cache-Control through Warden");
                    Check.Equal("identity", head.Headers.ContentEncoding, "Content-Encoding through Warden");

                    CopyObjectRequest replace = new CopyObjectRequest { SourceBucket = "docs", SourceKey = "report.csv", DestinationBucket = "docs", DestinationKey = "copy.csv", MetadataDirective = S3MetadataDirective.REPLACE, ContentType = "text/csv" };
                    replace.Metadata.Add("color", "blue");
                    await s3.CopyObjectAsync(replace, ct).ConfigureAwait(false);
                    GetObjectMetadataResponse copied = await s3.GetObjectMetadataAsync("docs", "copy.csv", ct).ConfigureAwait(false);
                    Check.Equal("blue", copied.Metadata["x-amz-meta-color"], "CopyObject REPLACE through Warden (a body-less request's x-amz-meta-* reaches the node)");
                    Check.False(copied.Metadata.Keys.Contains("x-amz-meta-mtime"), "REPLACE dropped the source's");

                    PutObjectRequest tooBig = new PutObjectRequest { BucketName = "docs", Key = "big", ContentBody = "x" };
                    tooBig.Metadata.Add("big", new string('x', 2100));
                    await ExpectErrorAsync(() => s3.PutObjectAsync(tooBig, ct), 400, "MetadataTooLarge", "over 2 KB through Warden").ConfigureAwait(false);

                    // A presigned link that downloads with the requested file name, from a browser page.
                    GetPreSignedUrlRequest presign = new GetPreSignedUrlRequest { BucketName = "docs", Key = "report.csv", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP };
                    presign.ResponseHeaderOverrides.ContentDisposition = "attachment; filename=\"q4.csv\"";
                    string url = s3.GetPreSignedURL(presign);
                    h.Settings.Management.CorsOrigins = new List<string> { "http://127.0.0.1:5173" };
                    using (HttpRequestMessage fromPage = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        fromPage.Headers.Add("Origin", "http://127.0.0.1:5173");
                        using (HttpResponseMessage link = await h.Http.SendAsync(fromPage, ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)link.StatusCode, "presigned GET with an override: " + await link.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                            Check.Equal("attachment; filename=\"q4.csv\"", HeaderOf(link, "Content-Disposition"), "the presigned link downloads with the requested name");
                            Check.Equal("1700000000", HeaderOf(link, "x-amz-meta-mtime"), "user metadata on the presigned GET");
                            string exposed = HeaderOf(link, "Access-Control-Expose-Headers") ?? String.Empty;
                            Check.True(exposed.Contains("x-amz-meta-mtime", StringComparison.OrdinalIgnoreCase), "the user metadata is exposed to the page: " + exposed);
                            Check.True(exposed.Contains("Content-Disposition", StringComparison.OrdinalIgnoreCase), "Content-Disposition is exposed to the page: " + exposed);
                        }
                    }

                    using (HttpRequestMessage preflight = new HttpRequestMessage(HttpMethod.Options, h.S3Url + "/docs/report.csv"))
                    {
                        preflight.Headers.Add("Origin", "http://127.0.0.1:5173");
                        preflight.Headers.Add("Access-Control-Request-Method", "PUT");
                        using (HttpResponseMessage response = await h.Http.SendAsync(preflight, ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)response.StatusCode, "preflight");
                            string allowed = HeaderOf(response, "Access-Control-Allow-Headers") ?? String.Empty;
                            Check.True(allowed.Contains("Content-Disposition", StringComparison.OrdinalIgnoreCase), "a page may send Content-Disposition: " + allowed);
                        }
                    }

                    h.Settings.Management.CorsOrigins = new List<string> { "*" };
                }

                // x-amz-meta-* must be signed like every x-amz-* header.
                SigV4Request request = new SigV4Request();
                request.Method = "GET";
                request.RawPath = "/docs/report.csv";
                request.RawQuery = "";
                Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                headers["Host"] = "127.0.0.1:" + port;
                request.Headers = headers;
                WardenS3Suite.SignHeader(request, admin.Credential.AccessKey, admin.SecretKey, DateTime.UtcNow);
                using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port + "/docs/report.csv"))
                {
                    foreach (KeyValuePair<string, string> header in request.Headers)
                    {
                        if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) message.Headers.Host = header.Value;
                        else message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }

                    message.Headers.TryAddWithoutValidation("x-amz-meta-sneaky", "1");
                    using (HttpResponseMessage unsigned = await h.Http.SendAsync(message, ct).ConfigureAwait(false))
                    {
                        string body = await unsigned.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(403, (int)unsigned.StatusCode, "an unsigned x-amz-meta-* header is refused: " + body);
                        Check.True(body.Contains("<Code>AccessDenied</Code>", StringComparison.Ordinal), "AccessDenied: " + body);
                    }
                }
            }
        }

        private static async Task UploadModesAsync(CancellationToken ct)
        {
            using (WardenTestCertificate cert = WardenTestCertificate.Current())
            {
                WardenHarnessOptions options = new WardenHarnessOptions();
                options.NodeCount = 1;
                options.Websockets = false;
                options.McpHttp = false;
                options.McpTcp = false;
                options.Resp = false;
                options.Configure = w =>
                {
                    w.DataPlane.S3.Ssl = true;
                    w.DataPlane.S3.PemCertificateFile = cert.PemCertificateFile;
                    w.DataPlane.S3.PemPrivateKeyFile = cert.PemPrivateKeyFile;
                };

                await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
                {
                    int port = h.Settings.DataPlane.S3.Port;
                    string url = "https://127.0.0.1:" + port;
                    Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-modes" }, ct).ConfigureAwait(false);
                    CredentialSecret admin = await CredentialAsync(h, tenant.Id, "admin@modes.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                    RecordingHttpClientFactory factory = new RecordingHttpClientFactory(cert.Certificate);
                    AmazonS3Config config = new AmazonS3Config
                    {
                        ServiceURL = url,
                        ForcePathStyle = true,
                        AuthenticationRegion = WardenHarness.S3Region,
                        MaxErrorRetry = 0,
                        HttpClientFactory = factory
                    };

                    using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials(admin.Credential.AccessKey, admin.SecretKey), config))
                    {
                        // The SDK at its defaults over HTTPS, then with payload signing off (STREAMING-UNSIGNED-PAYLOAD-TRAILER).
                        await S3UploadModeCases.SdkRoundTripAsync(s3, "modes-default", ct).ConfigureAwait(false);
                        Check.True(factory.ContentSha256.Any(v => v.StartsWith("STREAMING-", StringComparison.Ordinal)), "the SDK streamed at its defaults: " + String.Join(", ", factory.ContentSha256.Distinct()));

                        await s3.PutBucketAsync("modes", ct).ConfigureAwait(false);
                        byte[] unsignedBody = RandomNumberGenerator.GetBytes(2 * 1024 * 1024 + 7);
                        PutObjectRequest unsignedPut = new PutObjectRequest { BucketName = "modes", Key = "sdk-unsigned", InputStream = new MemoryStream(unsignedBody), DisablePayloadSigning = true };
                        await s3.PutObjectAsync(unsignedPut, ct).ConfigureAwait(false);
                        await S3UploadModeCases.ExpectSdkBodyAsync(s3, "modes", "sdk-unsigned", unsignedBody, ct).ConfigureAwait(false);
                        Check.True(factory.ContentSha256.Contains(SigV4.StreamingUnsignedPayloadTrailer), "STREAMING-UNSIGNED-PAYLOAD-TRAILER was sent: " + String.Join(", ", factory.ContentSha256.Distinct()));

                        // Each STREAMING mode by hand, through Warden to the node. The unsigned trailer mode has no chunk
                        // signatures and is stored; the signed modes carry placeholder chunk and trailer signatures, which
                        // Warden refuses as it forwards (S19.3; WardenS3EndToEnd.ChunkSignatures has correct ones).
                        byte[] payload = RandomNumberGenerator.GetBytes(300000);
                        string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, payload);
                        string chunkSignature = ";chunk-signature=" + new string('a', 64);
                        Dictionary<string, byte[]> modes = new Dictionary<string, byte[]>
                        {
                            { SigV4.StreamingUnsignedPayloadTrailer, S3UploadModeCases.Frame(payload, 65536, null, "x-amz-checksum-crc64nvme:" + crc + "\r\n\r\n") },
                            { SigV4.StreamingPayloadTrailer, S3UploadModeCases.Frame(payload, 65536, chunkSignature, "x-amz-checksum-crc64nvme:" + crc + "\r\nx-amz-trailer-signature:" + new string('b', 64) + "\r\n\r\n") },
                            { SigV4.StreamingPayload, S3UploadModeCases.Frame(payload, 65536, chunkSignature, null) }
                        };

                        using (HttpClient https = Trusting(cert))
                        {
                            int index = 0;
                            foreach (KeyValuePair<string, byte[]> mode in modes)
                            {
                                string key = "raw-" + index++;
                                bool placeholders = mode.Key != SigV4.StreamingUnsignedPayloadTrailer;
                                using (HttpResponseMessage put = await S3UploadModeCases.SignedStreamingAsync(https, "https", port, "/modes/" + key, "", mode.Key, mode.Value, payload.Length, admin.Credential.AccessKey, admin.SecretKey, null, ct).ConfigureAwait(false))
                                {
                                    if (placeholders)
                                    {
                                        await S3UploadModeCases.ExpectErrorAsync(put, 403, "SignatureDoesNotMatch", mode.Key + " with placeholder chunk signatures through Warden", ct).ConfigureAwait(false);
                                    }
                                    else
                                    {
                                        string body = await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                                        Check.Equal(200, (int)put.StatusCode, mode.Key + " through Warden: " + body);
                                    }
                                }

                                if (placeholders)
                                {
                                    try
                                    {
                                        await s3.GetObjectMetadataAsync("modes", key, ct).ConfigureAwait(false);
                                        throw new InvalidOperationException("an upload with placeholder chunk signatures was stored");
                                    }
                                    catch (AmazonS3Exception ex)
                                    {
                                        Check.Equal(404, (int)ex.StatusCode, mode.Key + " with placeholders stored nothing");
                                    }

                                    continue;
                                }

                                await S3UploadModeCases.ExpectSdkBodyAsync(s3, "modes", key, payload, ct).ConfigureAwait(false);
                                await s3.DeleteObjectAsync("modes", key, ct).ConfigureAwait(false);
                            }

                            byte[] small = Encoding.UTF8.GetBytes("refused through warden");
                            byte[] smallFramed = S3UploadModeCases.Frame(small, 8, null, "x-amz-checksum-crc64nvme:" + S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, small) + "\r\n\r\n");
                            using (HttpResponseMessage mismatch = await S3UploadModeCases.SignedStreamingAsync(https, "https", port, "/modes/refused", "", SigV4.StreamingUnsignedPayloadTrailer, smallFramed, small.Length + 1, admin.Credential.AccessKey, admin.SecretKey, null, ct).ConfigureAwait(false))
                            {
                                await S3UploadModeCases.ExpectErrorAsync(mismatch, 400, "IncompleteBody", "a wrong decoded length through Warden", ct).ConfigureAwait(false);
                            }

                            // Warden refuses a SigV4a payload hash at authentication; the node would answer 501.
                            using (HttpResponseMessage sigV4a = await S3UploadModeCases.SignedStreamingAsync(https, "https", port, "/modes/refused", "", S3PayloadMode.StreamingEcdsaPayloadTrailer, smallFramed, small.Length, admin.Credential.AccessKey, admin.SecretKey, null, ct).ConfigureAwait(false))
                            {
                                await S3UploadModeCases.ExpectErrorAsync(sigV4a, 400, S3ErrorCodes.InvalidArgument, "SigV4a streaming through Warden", ct).ConfigureAwait(false);
                            }
                        }

                        try
                        {
                            await s3.GetObjectMetadataAsync("modes", "refused", ct).ConfigureAwait(false);
                            throw new InvalidOperationException("a refused upload was stored");
                        }
                        catch (AmazonS3Exception ex)
                        {
                            Check.Equal(404, (int)ex.StatusCode, "no refused upload stored anything");
                        }

                        await s3.DeleteObjectAsync("modes", "sdk-unsigned", ct).ConfigureAwait(false);
                        await s3.DeleteBucketAsync("modes", ct).ConfigureAwait(false);
                    }
                }
            }
        }

        private static async Task UploadModesSdksAsync(CancellationToken ct)
        {
            // boto3 and the JavaScript SDK send checksums in a header over plain HTTP and switch to aws-chunked bodies
            // with trailers over HTTPS, so their trailer path is exercised here, through Warden's TLS listener.
            ExternalTool node = ExternalToolResolver.Resolve(ExternalToolEnum.Node);
            using (WardenTestCertificate cert = WardenTestCertificate.Current())
            {
                WardenHarnessOptions options = new WardenHarnessOptions();
                options.NodeCount = 1;
                options.Websockets = false;
                options.McpHttp = false;
                options.McpTcp = false;
                options.Resp = false;
                options.Configure = w =>
                {
                    w.DataPlane.S3.Ssl = true;
                    w.DataPlane.S3.PemCertificateFile = cert.PemCertificateFile;
                    w.DataPlane.S3.PemPrivateKeyFile = cert.PemPrivateKeyFile;
                };

                await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
                {
                    string url = "https://127.0.0.1:" + h.Settings.DataPlane.S3.Port;
                    Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-sdk-modes" }, ct).ConfigureAwait(false);
                    CredentialSecret admin = await CredentialAsync(h, tenant.Id, "admin@sdk-modes.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);

                    {
                        ExternalTool boto3 = await InteropPackages.Boto3Async(ct).ConfigureAwait(false);
                        string script = ClientPins.RepositoryPath("tests", "boto3", "s3_trailers.py") ?? throw new InvalidOperationException("tests/boto3/s3_trailers.py not found");
                        ExternalRunRequest request = new ExternalRunRequest("-I", script, "--endpoint", url, "--expect-trailer");
                        request.Environment["PEPPERX_S3_ACCESS_KEY"] = admin.Credential.AccessKey;
                        request.Environment["PEPPERX_S3_SECRET_KEY"] = admin.SecretKey;
                        request.Environment["AWS_CA_BUNDLE"] = cert.PemCertificateFile;
                        request.Timeout = TimeSpan.FromMinutes(5);
                        ExternalRunResult result = await boto3.RunAsync(request, ct).ConfigureAwait(false);
                        Check.Equal(0, result.ExitCode, "s3_trailers.py over TLS: " + result.Describe());
                        Check.True(result.Output.Contains("STREAMING-UNSIGNED-PAYLOAD-TRAILER", StringComparison.Ordinal), "boto3 sent STREAMING-UNSIGNED-PAYLOAD-TRAILER: " + result.Output);
                    }

                    {
                        string dir = await InteropPackages.AwsSdkJsAsync(ct).ConfigureAwait(false);
                        ExternalRunRequest request = new ExternalRunRequest(Path.Combine(dir, "s3_trailers.mjs"), "--endpoint", url, "--expect-trailer");
                        request.WorkDirectory = dir;
                        request.Environment["PEPPERX_S3_ACCESS_KEY"] = admin.Credential.AccessKey;
                        request.Environment["PEPPERX_S3_SECRET_KEY"] = admin.SecretKey;
                        request.Environment["NODE_EXTRA_CA_CERTS"] = cert.PemCertificateFile;
                        request.Timeout = TimeSpan.FromMinutes(5);
                        ExternalRunResult result = await node.RunAsync(request, ct).ConfigureAwait(false);
                        Check.Equal(0, result.ExitCode, "s3_trailers.mjs over TLS: " + result.Describe());
                        Check.True(result.Output.Contains("STREAMING-UNSIGNED-PAYLOAD-TRAILER", StringComparison.Ordinal), "the JavaScript SDK sent STREAMING-UNSIGNED-PAYLOAD-TRAILER: " + result.Output);
                    }
                }
            }
        }

        private static HttpClient Trusting(WardenTestCertificate cert)
        {
            SocketsHttpHandler handler = new SocketsHttpHandler();
            string thumbprint = cert.Certificate.GetCertHashString();
            handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) => certificate != null && certificate.GetCertHashString() == thumbprint;
            return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(2) };
        }

        private static async Task ForwardedContentTypeAsync(CancellationToken ct)
        {
            // The rule itself.
            Dictionary<string, string> dropped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { S3ForwardedContentType.HeaderName, "video/mp4" } };
            Check.True(S3ForwardedContentType.Restore(dropped, true, 0), "restored on a body-less request from a trusted proxy");
            Check.Equal("video/mp4", dropped["Content-Type"], "restored value");
            Dictionary<string, string> untrusted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { S3ForwardedContentType.HeaderName, "video/mp4" } };
            Check.False(S3ForwardedContentType.Restore(untrusted, false, 0), "never from an untrusted peer");
            Check.False(untrusted.ContainsKey("Content-Type"), "untrusted: no Content-Type");
            Dictionary<string, string> withBody = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { S3ForwardedContentType.HeaderName, "video/mp4" } };
            Check.False(S3ForwardedContentType.Restore(withBody, true, 3), "never on a request with a body");
            Dictionary<string, string> present = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "Content-Type", "text/plain" }, { S3ForwardedContentType.HeaderName, "video/mp4" } };
            Check.False(S3ForwardedContentType.Restore(present, true, 0), "never replaces a Content-Type that arrived");
            Check.Equal("text/plain", present["Content-Type"], "the Content-Type that arrived is kept");
            Check.False(S3ForwardedContentType.Restore(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), true, 0), "nothing to restore");

            // Through Warden: the client signs content-type, the request arrives without it (as from an edge on Switchboard
            // before 7.2.2), and the edge's X-Forwarded-Content-Type carries the value.
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = w => w.DataPlane.S3.TrustedProxies = new List<string> { "127.0.0.1/32" };
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                int port = h.Settings.DataPlane.S3.Port;
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-ct" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await CredentialAsync(h, tenant.Id, "admin@ct.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("typed", ct).ConfigureAwait(false);
                }

                using (HttpResponseMessage restored = await DroppedContentTypeAsync(h.Http, port, admin, "video/mp4", ct).ConfigureAwait(false))
                {
                    string body = await restored.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)restored.StatusCode, "CreateMultipartUpload authenticates with the forwarded Content-Type: " + body);
                    Check.True(body.Contains("<UploadId>", StringComparison.Ordinal), "an upload was created");
                }

                using (HttpResponseMessage missing = await DroppedContentTypeAsync(h.Http, port, admin, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(403, (int)missing.StatusCode, "without the forwarded header the signature does not check");
                }

                using (HttpResponseMessage wrong = await DroppedContentTypeAsync(h.Http, port, admin, "text/plain", ct).ConfigureAwait(false))
                {
                    Check.Equal(403, (int)wrong.StatusCode, "a forwarded value other than the signed one does not check");
                }
            }
        }

        private static async Task BodylessContentLengthAsync(CancellationToken ct)
        {
            // The rule itself.
            Dictionary<string, string> missing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Check.True(S3BodylessContentLength.Restore(missing, true), "restored on a body-less request");
            Check.Equal("0", missing["Content-Length"], "restored value");
            Dictionary<string, string> withBody = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Check.False(S3BodylessContentLength.Restore(withBody, false), "never on a request with a body");
            Check.False(withBody.ContainsKey("Content-Length"), "with a body: no Content-Length added");
            Dictionary<string, string> present = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "Content-Length", "7" } };
            Check.False(S3BodylessContentLength.Restore(present, true), "never replaces a Content-Length that arrived");
            Check.Equal("7", present["Content-Length"], "the Content-Length that arrived is kept");
            Dictionary<string, string> chunked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "Transfer-Encoding", "chunked" } };
            Check.False(S3BodylessContentLength.Restore(chunked, true), "never on a chunked request");

            // Through Warden: the client signs content-length:0 on a ranged GET, as the AWS CRT client does for aws s3 cp, and
            // the request arrives without a Content-Length, as Switchboard forwards a body-less request.
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                int port = h.Settings.DataPlane.S3.Port;
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-cl" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await CredentialAsync(h, tenant.Id, "admin@cl.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("ranged", ct).ConfigureAwait(false);
                    PutObjectRequest put = new PutObjectRequest();
                    put.BucketName = "ranged";
                    put.Key = "user:1";
                    put.ContentBody = "hello pepperx";
                    await s3.PutObjectAsync(put, ct).ConfigureAwait(false);
                }

                using (HttpResponseMessage ranged = await BodylessSignedLengthAsync(h.Http, port, admin, "0", ct).ConfigureAwait(false))
                {
                    string body = await ranged.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(206, (int)ranged.StatusCode, "a ranged GET signed with content-length:0 and sent without it authenticates: " + body);
                    Check.Equal("hello", body, "the range is returned");
                }

                using (HttpResponseMessage wrong = await BodylessSignedLengthAsync(h.Http, port, admin, "5", ct).ConfigureAwait(false))
                {
                    Check.Equal(403, (int)wrong.StatusCode, "a signed length the request does not have does not check");
                }
            }
        }

        private static async Task<HttpResponseMessage> BodylessSignedLengthAsync(HttpClient http, int port, CredentialSecret credential, string signedLength, CancellationToken ct)
        {
            SigV4Request request = new SigV4Request();
            request.Method = "GET";
            request.RawPath = "/ranged/user%3A1";
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["Host"] = "127.0.0.1:" + port;
            headers["Content-Length"] = signedLength;
            headers["Range"] = "bytes=0-4";
            request.Headers = headers;
            WardenS3Suite.SignHeader(request, credential.Credential.AccessKey, credential.SecretKey, DateTime.UtcNow);
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port + "/ranged/user%3A1"))
            {
                foreach (KeyValuePair<string, string> header in request.Headers)
                {
                    if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) message.Headers.Host = header.Value;
                    else if (String.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                    else message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                return await http.SendAsync(message, ct).ConfigureAwait(false);
            }
        }

        private static async Task<HttpResponseMessage> DroppedContentTypeAsync(HttpClient http, int port, CredentialSecret credential, string? forwarded, CancellationToken ct)
        {
            SigV4Request request = new SigV4Request();
            request.Method = "POST";
            request.RawPath = "/typed/clip.mp4";
            request.RawQuery = "uploads=";
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["Host"] = "127.0.0.1:" + port;
            headers["Content-Type"] = "video/mp4";
            request.Headers = headers;
            WardenS3Suite.SignHeader(request, credential.Credential.AccessKey, credential.SecretKey, DateTime.UtcNow);
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + port + "/typed/clip.mp4?uploads="))
            {
                foreach (KeyValuePair<string, string> header in request.Headers)
                {
                    if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) message.Headers.Host = header.Value;
                    else if (String.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                    else message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                if (forwarded != null) message.Headers.TryAddWithoutValidation(S3ForwardedContentType.HeaderName, forwarded);
                return await http.SendAsync(message, ct).ConfigureAwait(false);
            }
        }

        private static async Task<List<AuditRecord>> ContainerEventsAsync(WardenServer server, string tenantId, CancellationToken ct)
        {
            AuditFilter filter = new AuditFilter { EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.ContainerProvisioned, AuditEventTypeEnum.ContainerDeleted } };
            PepperX.Warden.Core.Responses.EnumerationResult<AuditRecord> page = await server.Audit!.EnumerateAsync(tenantId, filter, null, ct).ConfigureAwait(false);
            return page.Objects;
        }

        private static async Task<string?> StateOfAsync(WardenServer server, InMemoryS3ContainerResolver fake, bool useNamespace, string tenantId, string name, CancellationToken ct)
        {
            if (!useNamespace) return fake.StateOf(tenantId, name);
            FrontendContainer? container = await server.Database!.Containers.ReadByNameAsync(tenantId, name, ct).ConfigureAwait(false);
            return container?.State.ToString();
        }

        private static async Task AwsSdkAsync(bool useNamespace, CancellationToken ct)
        {
            InMemoryS3ContainerResolver containers = new InMemoryS3ContainerResolver();
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.BeforeStart = w =>
            {
                if (!useNamespace) w.S3Containers = containers;
            };
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                RestTestServer node = h.Node;
                HttpClient http = h.Http;
                WardenServer server = h.Server;
                Check.NotNull(server.S3, "S3 handler registered");
                IS3ContainerResolver resolver = server.S3Containers!;
                Check.Equal(useNamespace, resolver is NamespaceS3ContainerResolver, "S3 buckets come from the namespace by default");

                int port = h.Settings.DataPlane.S3.Port;
                TenantService tenants = h.Tenants;
                Tenant a = await tenants.CreateAsync(new Tenant { Name = "tenant-a", S3BaseDomain = "s3.tenant-a.test" }, ct).ConfigureAwait(false);
                Tenant b = await tenants.CreateAsync(new Tenant { Name = "tenant-b" }, ct).ConfigureAwait(false);
                CredentialSecret adminA = await CredentialAsync(h, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                CredentialSecret adminB = await CredentialAsync(h, b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                CredentialSecret viewerA = await CredentialAsync(h, a.Id, "viewer@a.example", BuiltInRoles.Viewer, ct).ConfigureAwait(false);

                using (AmazonS3Client s3a = h.S3Client(adminA))
                using (AmazonS3Client s3b = h.S3Client(adminB))
                using (AmazonS3Client viewer = h.S3Client(viewerA))
                {
                    // Buckets: created through the namespace, listed from it, backend names never shown.
                    await s3a.PutBucketAsync("images", ct).ConfigureAwait(false);
                    await s3a.PutBucketAsync("archive", ct).ConfigureAwait(false);
                    Check.Equal("Active", await StateOfAsync(server, containers, useNamespace, a.Id, "images", ct).ConfigureAwait(false), "create finished in the namespace");
                    S3BucketMapping images = (await resolver.ResolveAsync(a.Id, "images", ct).ConfigureAwait(false))!;
                    S3BucketMapping archive = (await resolver.ResolveAsync(a.Id, "archive", ct).ConfigureAwait(false))!;
                    if (useNamespace)
                    {
                        // The bucket exists on the node under its backend name only.
                        using (HttpResponseMessage backend = await http.GetAsync(node.BaseUrl.TrimEnd('/') + "/v1.0/containers/" + images.BackendName, ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)backend.StatusCode, "the backend container exists on the node");
                        }

                        using (HttpResponseMessage frontend = await http.GetAsync(node.BaseUrl.TrimEnd('/') + "/v1.0/containers/images", ct).ConfigureAwait(false))
                        {
                            Check.Equal(404, (int)frontend.StatusCode, "no node container carries the frontend name");
                        }
                    }

                    Check.True(images.BackendName.StartsWith("wx-", StringComparison.Ordinal), "backend name");
                    ListBucketsResponse listed = await s3a.ListBucketsAsync(ct).ConfigureAwait(false);
                    Check.Equal("archive,images", Names(listed.Buckets), "ListBuckets answered from the namespace");
                    await ExpectErrorAsync(() => s3a.PutBucketAsync("images", ct), 409, "BucketAlreadyOwnedByYou", "create an existing bucket").ConfigureAwait(false);
                    await ExpectErrorAsync(() => s3a.PutBucketAsync("Bad_Name", ct), 400, "InvalidBucketName", "invalid bucket name").ConfigureAwait(false);

                    // Objects: single PutObject with a streaming (chunk-signed) body, read back.
                    await s3a.PutObjectAsync(new PutObjectRequest { BucketName = "images", Key = "hello.txt", ContentBody = "hello from tenant a" }, ct).ConfigureAwait(false);
                    Check.Equal("hello from tenant a", await ReadAsync(s3a, "images", "hello.txt", ct).ConfigureAwait(false), "GetObject through Warden");
                    GetObjectMetadataResponse head = await s3a.GetObjectMetadataAsync("images", "hello.txt", ct).ConfigureAwait(false);
                    Check.Equal(19L, head.ContentLength, "HeadObject");

                    ListObjectsV2Response objects = await s3a.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "images" }, ct).ConfigureAwait(false);
                    Check.Equal("images", objects.Name, "ListObjectsV2 names the frontend bucket");
                    Check.Equal(1, objects.S3Objects?.Count ?? 0, "one object");
                    ListObjectsResponse objectsV1 = await s3a.ListObjectsAsync(new ListObjectsRequest { BucketName = "images" }, ct).ConfigureAwait(false);
                    Check.Equal("images", objectsV1.Name, "ListObjects names the frontend bucket");

                    // Copy within and across buckets (x-amz-copy-source rewritten).
                    await s3a.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "images", SourceKey = "hello.txt", DestinationBucket = "images", DestinationKey = "copy.txt" }, ct).ConfigureAwait(false);
                    await s3a.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "images", SourceKey = "hello.txt", DestinationBucket = "archive", DestinationKey = "hello.txt" }, ct).ConfigureAwait(false);
                    Check.Equal("hello from tenant a", await ReadAsync(s3a, "archive", "hello.txt", ct).ConfigureAwait(false), "cross-bucket copy");

                    // Copy with a replaced metadata set: the request has no body, so its Content-Type reaches the node only
                    // because Switchboard 7.2.2 forwards content headers on body-less requests (SB-10).
                    await s3a.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "images", SourceKey = "hello.txt", DestinationBucket = "archive", DestinationKey = "typed.txt", MetadataDirective = S3MetadataDirective.REPLACE, ContentType = "application/x-warden-test" }, ct).ConfigureAwait(false);
                    GetObjectMetadataResponse typed = await s3a.GetObjectMetadataAsync("archive", "typed.txt", ct).ConfigureAwait(false);
                    Check.Equal("application/x-warden-test", typed.Headers.ContentType, "CopyObject with MetadataDirective REPLACE keeps the new Content-Type");
                    await s3a.DeleteObjectAsync("archive", "typed.txt", ct).ConfigureAwait(false);
                    await ExpectErrorAsync(() => s3a.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "nothere", SourceKey = "x", DestinationBucket = "images", DestinationKey = "y" }, ct), 404, "NoSuchBucket", "copy from a missing bucket").ConfigureAwait(false);

                    // Multipart: results carry frontend names.
                    byte[] part1 = RandomNumberGenerator.GetBytes(5 * 1024 * 1024);
                    byte[] part2 = RandomNumberGenerator.GetBytes(1024);
                    InitiateMultipartUploadResponse init = await s3a.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = "images", Key = "big.bin" }, ct).ConfigureAwait(false);
                    Check.Equal("images", init.BucketName, "CreateMultipartUpload names the frontend bucket");
                    UploadPartResponse up1 = await s3a.UploadPartAsync(new UploadPartRequest { BucketName = "images", Key = "big.bin", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(part1) }, ct).ConfigureAwait(false);
                    UploadPartResponse up2 = await s3a.UploadPartAsync(new UploadPartRequest { BucketName = "images", Key = "big.bin", UploadId = init.UploadId, PartNumber = 2, InputStream = new MemoryStream(part2) }, ct).ConfigureAwait(false);
                    ListPartsResponse parts = await s3a.ListPartsAsync(new ListPartsRequest { BucketName = "images", Key = "big.bin", UploadId = init.UploadId }, ct).ConfigureAwait(false);
                    Check.Equal("images", parts.BucketName, "ListParts names the frontend bucket");
                    ListMultipartUploadsResponse uploads = await s3a.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = "images" }, ct).ConfigureAwait(false);
                    Check.Equal("images", uploads.BucketName, "ListMultipartUploads names the frontend bucket");
                    CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = "images", Key = "big.bin", UploadId = init.UploadId };
                    complete.AddPartETags(new List<PartETag> { new PartETag(1, up1.ETag), new PartETag(2, up2.ETag) });
                    CompleteMultipartUploadResponse completed = await s3a.CompleteMultipartUploadAsync(complete, ct).ConfigureAwait(false);
                    Check.Equal("images", completed.BucketName, "CompleteMultipartUpload names the frontend bucket");
                    Check.False((completed.Location ?? String.Empty).Contains("wx-", StringComparison.Ordinal), "Location names the frontend bucket: " + completed.Location);
                    Check.Equal(h.S3Url.TrimEnd('/') + "/images/big.bin", completed.Location, "Location is an absolute URL on Warden, not the node (S01.4)");
                    GetObjectMetadataResponse bigHead = await s3a.GetObjectMetadataAsync("images", "big.bin", ct).ConfigureAwait(false);
                    Check.Equal((long)(part1.Length + part2.Length), bigHead.ContentLength, "assembled size");

                    // A body-less request that signs its Content-Type (CreateMultipartUpload with a content type, an empty
                    // PutObject) authenticates, and the type reaches the node.
                    InitiateMultipartUploadResponse typedInit = await s3a.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = "images", Key = "typed.bin", ContentType = "application/x-warden-mpu" }, ct).ConfigureAwait(false);
                    UploadPartResponse typedPart = await s3a.UploadPartAsync(new UploadPartRequest { BucketName = "images", Key = "typed.bin", UploadId = typedInit.UploadId, PartNumber = 1, InputStream = new MemoryStream(part2) }, ct).ConfigureAwait(false);
                    CompleteMultipartUploadRequest typedComplete = new CompleteMultipartUploadRequest { BucketName = "images", Key = "typed.bin", UploadId = typedInit.UploadId };
                    typedComplete.AddPartETags(new List<PartETag> { new PartETag(1, typedPart.ETag) });
                    await s3a.CompleteMultipartUploadAsync(typedComplete, ct).ConfigureAwait(false);
                    Check.Equal("application/x-warden-mpu", (await s3a.GetObjectMetadataAsync("images", "typed.bin", ct).ConfigureAwait(false)).Headers.ContentType, "CreateMultipartUpload with a Content-Type keeps it");
                    await s3a.PutObjectAsync(new PutObjectRequest { BucketName = "images", Key = "empty.txt", InputStream = new MemoryStream(Array.Empty<byte>()), ContentType = "text/x-empty" }, ct).ConfigureAwait(false);
                    Check.Equal("text/x-empty", (await s3a.GetObjectMetadataAsync("images", "empty.txt", ct).ConfigureAwait(false)).Headers.ContentType, "an empty PutObject keeps its Content-Type");
                    await s3a.DeleteObjectAsync("images", "typed.bin", ct).ConfigureAwait(false);
                    await s3a.DeleteObjectAsync("images", "empty.txt", ct).ConfigureAwait(false);

                    // Error bodies name the frontend bucket (raw request signed by the test's own signer).
                    using (HttpResponseMessage missing = await SignedAsync(http, HttpMethod.Get, port, "/images/missing.txt", "", adminA, DateTime.UtcNow, ct).ConfigureAwait(false))
                    {
                        string body = await missing.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(404, (int)missing.StatusCode, "missing key: " + body);
                        Check.True(body.Contains("NoSuchKey", StringComparison.Ordinal), "NoSuchKey");
                        Check.False(body.Contains(images.BackendName, StringComparison.Ordinal), "error body never shows the backend name: " + body);
                    }

                    // Presigned URLs: the SDK's own, and an expired one.
                    string url = s3a.GetPreSignedURL(new GetPreSignedUrlRequest { BucketName = "images", Key = "hello.txt", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP });
                    using (HttpResponseMessage presigned = await http.GetAsync(url, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)presigned.StatusCode, "presigned GET: " + await presigned.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                        Check.Equal("hello from tenant a", await presigned.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "presigned content");
                    }

                    // CORS: the node's own CORS headers are replaced by Warden's policy (Management.CorsOrigins) on
                    // forwarded responses, Warden's own answers follow it, and Warden answers the preflight.
                    h.Settings.Management.CorsOrigins = new List<string> { "http://127.0.0.1:5173" };
                    foreach (string origin in new string[] { "http://127.0.0.1:5173", "http://127.0.0.1:6666" })
                    {
                        string? expected = origin == "http://127.0.0.1:5173" ? origin : null;
                        using (HttpRequestMessage fromPage = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            fromPage.Headers.Add("Origin", origin);
                            using (HttpResponseMessage response = await http.SendAsync(fromPage, ct).ConfigureAwait(false))
                            {
                                Check.Equal(200, (int)response.StatusCode, "presigned GET from " + origin);
                                Check.Equal(expected, HeaderOf(response, "Access-Control-Allow-Origin"), "forwarded S3 answer to " + origin + " carries Warden's CORS only");
                                Check.Equal(null, HeaderOf(response, "Access-Control-Allow-Methods"), "no preflight headers from the node");
                            }
                        }

                        using (HttpRequestMessage refused = new HttpRequestMessage(HttpMethod.Get, h.S3Url + "/images/hello.txt"))
                        {
                            refused.Headers.Add("Origin", origin);
                            using (HttpResponseMessage response = await http.SendAsync(refused, ct).ConfigureAwait(false))
                            {
                                Check.Equal(403, (int)response.StatusCode, "an unsigned request is refused");
                                Check.Equal(expected, HeaderOf(response, "Access-Control-Allow-Origin"), "Warden's own S3 answer to " + origin + " follows the policy");
                            }
                        }

                        using (HttpRequestMessage preflight = new HttpRequestMessage(HttpMethod.Options, h.S3Url + "/images/hello.txt"))
                        {
                            preflight.Headers.Add("Origin", origin);
                            preflight.Headers.Add("Access-Control-Request-Method", "PUT");
                            using (HttpResponseMessage response = await http.SendAsync(preflight, ct).ConfigureAwait(false))
                            {
                                Check.Equal(expected == null ? 403 : 200, (int)response.StatusCode, "S3 preflight from " + origin);
                                Check.Equal(expected, HeaderOf(response, "Access-Control-Allow-Origin"), "S3 preflight CORS for " + origin);
                            }
                        }
                    }

                    h.Settings.Management.CorsOrigins = new List<string> { "*" };

                    SigV4Request expired = new SigV4Request();
                    expired.Method = "GET";
                    expired.RawPath = "/images/hello.txt";
                    Dictionary<string, string> expiredHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    expiredHeaders["Host"] = "127.0.0.1:" + port;
                    expired.Headers = expiredHeaders;
                    WardenS3Suite.Presign(expired, adminA.Credential.AccessKey, adminA.SecretKey, DateTime.UtcNow.AddHours(-2), 60);
                    using (HttpResponseMessage old = await http.GetAsync(h.S3Url + expired.RawPath + "?" + expired.RawQuery, ct).ConfigureAwait(false))
                    {
                        string body = await old.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(403, (int)old.StatusCode, "expired presigned URL: " + body);
                        Check.True(body.Contains("<Code>AccessDenied</Code>", StringComparison.Ordinal) && body.Contains("expired", StringComparison.Ordinal), "S3 XML says it expired");
                    }

                    // Replayed request outside the skew window.
                    using (HttpResponseMessage replay = await SignedAsync(http, HttpMethod.Get, port, "/images/hello.txt", "", adminA, DateTime.UtcNow.AddMinutes(-16), ct).ConfigureAwait(false))
                    {
                        string body = await replay.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(403, (int)replay.StatusCode, "request signed 16 minutes ago");
                        Check.True(body.Contains("RequestTimeTooSkewed", StringComparison.Ordinal), "RequestTimeTooSkewed: " + body);
                    }

                    // Wrong secret.
                    using (AmazonS3Client wrong = h.S3Client(new CredentialSecret(adminA.Credential, adminA.SecretKey + "x")))
                    {
                        await ExpectErrorAsync(() => wrong.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "images" }, ct), 403, "AccessDenied", "wrong secret").ConfigureAwait(false);
                    }

                    // Tenant B: same bucket name, separate data; never sees tenant A's buckets.
                    ListBucketsResponse emptyB = await s3b.ListBucketsAsync(ct).ConfigureAwait(false);
                    Check.Equal(String.Empty, Names(emptyB.Buckets), "tenant B sees no buckets");
                    await ExpectErrorAsync(() => s3b.GetObjectAsync("images", "hello.txt", ct), 404, "NoSuchBucket", "tenant B cannot reach tenant A's bucket").ConfigureAwait(false);
                    await s3b.PutBucketAsync("images", ct).ConfigureAwait(false);
                    await s3b.PutObjectAsync(new PutObjectRequest { BucketName = "images", Key = "hello.txt", ContentBody = "tenant b" }, ct).ConfigureAwait(false);
                    Check.Equal("tenant b", await ReadAsync(s3b, "images", "hello.txt", ct).ConfigureAwait(false), "tenant B reads its own images");
                    Check.Equal("hello from tenant a", await ReadAsync(s3a, "images", "hello.txt", ct).ConfigureAwait(false), "tenant A still reads its own images");
                    await ExpectErrorAsync(() => s3b.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "archive", SourceKey = "hello.txt", DestinationBucket = "images", DestinationKey = "stolen" }, ct), 404, "NoSuchBucket", "tenant B cannot copy from tenant A's bucket").ConfigureAwait(false);

                    // A read-only credential: reads, but cannot write, delete, or copy into a bucket.
                    Check.Equal("hello from tenant a", await ReadAsync(viewer, "images", "hello.txt", ct).ConfigureAwait(false), "viewer reads");
                    Check.Equal("archive,images", Names((await viewer.ListBucketsAsync(ct).ConfigureAwait(false)).Buckets), "viewer lists buckets it can read");
                    await ExpectErrorAsync(() => viewer.PutObjectAsync(new PutObjectRequest { BucketName = "images", Key = "nope.txt", ContentBody = "x" }, ct), 403, "AccessDenied", "viewer cannot write").ConfigureAwait(false);
                    await ExpectErrorAsync(() => viewer.DeleteObjectAsync("images", "hello.txt", ct), 403, "AccessDenied", "viewer cannot delete").ConfigureAwait(false);
                    await ExpectErrorAsync(() => viewer.PutBucketAsync("viewerbucket", ct), 403, "AccessDenied", "viewer cannot create buckets").ConfigureAwait(false);

                    // CopyObject needs Read on the source: an editor of archive only cannot copy out of images.
                    CredentialSecret archiveEditor = await ScopedCredentialAsync(h, a.Id, "editor@a.example", BuiltInRoles.Editor, archive.ContainerId, ct).ConfigureAwait(false);
                    using (AmazonS3Client editor = h.S3Client(archiveEditor))
                    {
                        await editor.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "archive", SourceKey = "hello.txt", DestinationBucket = "archive", DestinationKey = "again.txt" }, ct).ConfigureAwait(false);
                        await ExpectErrorAsync(() => editor.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "images", SourceKey = "hello.txt", DestinationBucket = "archive", DestinationKey = "leak.txt" }, ct), 403, "AccessDenied", "copy source without Read").ConfigureAwait(false);
                        Check.Equal("archive", Names((await editor.ListBucketsAsync(ct).ConfigureAwait(false)).Buckets), "a container-scoped editor lists only its bucket");
                    }

                    // Anonymous, unsupported, and virtual-host requests.
                    using (HttpResponseMessage anonymous = await http.GetAsync(h.S3Url + "/images/hello.txt", ct).ConfigureAwait(false))
                    {
                        string body = await anonymous.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(403, (int)anonymous.StatusCode, "anonymous refused");
                        Check.True(body.Contains("<Code>AccessDenied</Code>", StringComparison.Ordinal), "anonymous gets S3 XML: " + body);
                    }

                    long failuresBefore = await h.FailuresAsync(null, ct).ConfigureAwait(false);
                    using (HttpResponseMessage acl = await SignedAsync(http, HttpMethod.Get, port, "/images", "policy", adminA, DateTime.UtcNow, ct).ConfigureAwait(false))
                    {
                        string body = await acl.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(501, (int)acl.StatusCode, "a subresource PepperX does not implement answers as the node would (UT-13): " + body);
                        Check.True(body.Contains("<Code>NotImplemented</Code>", StringComparison.Ordinal), "NotImplemented: " + body);
                    }

                    await h.ExpectAuditedAsync(null, failuresBefore, "an S3 operation PepperX does not implement", ct).ConfigureAwait(false);

                    using (HttpResponseMessage virtualHost = await SignedAsync(http, HttpMethod.Get, port, "/hello.txt", "", adminA, DateTime.UtcNow, ct, "images.s3.tenant-a.test").ConfigureAwait(false))
                    {
                        // S17: a virtual-hosted request to the tenant's S3 base domain is the path-style request it stands for.
                        string body = await virtualHost.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(200, (int)virtualHost.StatusCode, "virtual-hosted GET on the tenant's base domain: " + body);
                        Check.Equal("hello from tenant a", body, "the tenant's own bucket, not tenant B's of the same name");
                    }

                    using (HttpResponseMessage otherTenant = await SignedAsync(http, HttpMethod.Get, port, "/hello.txt", "", adminB, DateTime.UtcNow, ct, "images.s3.tenant-a.test").ConfigureAwait(false))
                    {
                        // Another tenant's credential under tenant A's base domain is a tenant conflict, not a path-style request.
                        string body = await otherTenant.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(400, (int)otherTenant.StatusCode, "tenant B's credential on tenant A's base domain: " + body);
                        Check.True(body.Contains("<Code>InvalidRequest</Code>", StringComparison.Ordinal), "InvalidRequest: " + body);
                    }

                    // SB-6: a dot segment is refused, never forwarded (it could leave the tenant's bucket at a node that
                    // resolved it), even though Switchboard 7.2 could now forward it literally.
                    using (HttpResponseMessage dots = await SignedAsync(http, HttpMethod.Get, port, "/images/x/%2E%2E/hello.txt", "", adminA, DateTime.UtcNow, ct).ConfigureAwait(false))
                    {
                        string body = await dots.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(400, (int)dots.StatusCode, "a key with a dot segment is refused: " + body);
                        Check.True(body.Contains("InvalidArgument", StringComparison.Ordinal), "InvalidArgument: " + body);
                    }

                    // DeleteBucket: refused while not empty (the mapping stays), then deleted.
                    await ExpectErrorAsync(() => s3a.DeleteBucketAsync("archive", ct), 409, "BucketNotEmpty", "delete a non-empty bucket").ConfigureAwait(false);
                    Check.Equal("Active", await StateOfAsync(server, containers, useNamespace, a.Id, "archive", ct).ConfigureAwait(false), "the failed delete restored the mapping");
                    await s3a.DeleteObjectAsync("archive", "hello.txt", ct).ConfigureAwait(false);
                    await s3a.DeleteObjectAsync("archive", "again.txt", ct).ConfigureAwait(false);
                    await s3a.DeleteBucketAsync("archive", ct).ConfigureAwait(false);
                    Check.Equal(null, await StateOfAsync(server, containers, useNamespace, a.Id, "archive", ct).ConfigureAwait(false), "the mapping is gone");
                    Check.Equal("images", Names((await s3a.ListBucketsAsync(ct).ConfigureAwait(false)).Buckets), "archive no longer listed");

                        // CreateBucket and DeleteBucket write the same container audit events as the REST container routes.
                        List<AuditRecord> events = await ContainerEventsAsync(server, a.Id, ct).ConfigureAwait(false);
                        Check.True(events.Exists(r => r.EventType == AuditEventTypeEnum.ContainerProvisioned && r.ResourceId == archive.ContainerId && r.Protocol == ProtocolEnum.S3), "CreateBucket is audited as ContainerProvisioned");
                        Check.True(events.Exists(r => r.EventType == AuditEventTypeEnum.ContainerDeleted && r.ResourceId == archive.ContainerId && r.Protocol == ProtocolEnum.S3 && r.ResourceType == "container"), "DeleteBucket is audited as ContainerDeleted");
                    if (useNamespace)
                    {
                        using (HttpResponseMessage gone = await http.GetAsync(node.BaseUrl.TrimEnd('/') + "/v1.0/containers/" + archive.BackendName, ct).ConfigureAwait(false))
                        {
                            Check.Equal(404, (int)gone.StatusCode, "the backend container was deleted on the node");
                        }

                        // The name is free again; a new bucket gets a new backend name.
                        await s3a.PutBucketAsync("archive", ct).ConfigureAwait(false);
                        S3BucketMapping again = (await resolver.ResolveAsync(a.Id, "archive", ct).ConfigureAwait(false))!;
                        Check.False(String.Equals(again.BackendName, archive.BackendName, StringComparison.Ordinal), "a recreated bucket has a new backend name");
                        Check.Equal(0, (await s3a.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "archive" }, ct).ConfigureAwait(false)).S3Objects?.Count ?? 0, "the recreated bucket is empty");
                        S3BucketMapping imagesB = (await resolver.ResolveAsync(b.Id, "images", ct).ConfigureAwait(false))!;
                        Check.False(String.Equals(imagesB.BackendName, images.BackendName, StringComparison.Ordinal), "tenants A and B have different backend containers for images");
                    }

                    Check.True(server.Authorization!.Denials > 0, "denials counted");
                }
            }
        }

        private static async Task<CredentialSecret> CredentialAsync(WardenHarness h, string tenantId, string email, string role, CancellationToken ct)
        {
            return await h.CredentialAsync(tenantId, email, role, null, ct).ConfigureAwait(false);
        }

        private static async Task<CredentialSecret> ScopedCredentialAsync(WardenHarness h, string tenantId, string email, string role, string containerId, CancellationToken ct)
        {
            User user = await h.UserAsync(tenantId, email, role, null, ct).ConfigureAwait(false);
            return await h.GrantAsync(tenantId, user.Id, role, containerId, ct).ConfigureAwait(false);
        }

        private static string? HeaderOf(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            if (response.Content.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            return null;
        }

        private static async Task<HttpResponseMessage> SignedAsync(HttpClient http, HttpMethod method, int port, string path, string query, CredentialSecret credential, DateTime when, CancellationToken ct, string? host = null)
        {
            SigV4Request request = new SigV4Request();
            request.Method = method.Method;
            request.RawPath = path;
            request.RawQuery = query;
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["Host"] = host ?? "127.0.0.1:" + port;
            request.Headers = headers;
            WardenS3Suite.SignHeader(request, credential.Credential.AccessKey, credential.SecretKey, when);
            // The path is sent exactly as signed: without this, .NET would resolve a dot segment before sending.
            Uri uri = new Uri("http://127.0.0.1:" + port + path + (query.Length > 0 ? "?" + query : ""), new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
            using (HttpRequestMessage message = new HttpRequestMessage(method, uri))
            {
                foreach (KeyValuePair<string, string> header in request.Headers)
                {
                    if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) message.Headers.Host = header.Value;
                    else message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                return await http.SendAsync(message, ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectErrorAsync(Func<Task> action, int status, string code, string label)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, (int)ex.StatusCode, label + ": status (" + ex.ErrorCode + ": " + ex.Message + ")");
                Check.Equal(code, ex.ErrorCode, label + ": code");
                return;
            }

            throw new Exception("Assertion failed: " + label + " succeeded");
        }

        private static async Task<string> ReadAsync(AmazonS3Client client, string bucket, string key, CancellationToken ct)
        {
            using (GetObjectResponse response = await client.GetObjectAsync(bucket, key, ct).ConfigureAwait(false))
            using (StreamReader reader = new StreamReader(response.ResponseStream, Encoding.UTF8))
            {
                return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }
        }

        private static string Names(List<S3Bucket>? buckets)
        {
            List<string> names = new List<string>();
            if (buckets != null)
            {
                foreach (S3Bucket bucket in buckets) names.Add(bucket.BucketName);
            }

            names.Sort(StringComparer.Ordinal);
            return String.Join(",", names);
        }
    }
}
