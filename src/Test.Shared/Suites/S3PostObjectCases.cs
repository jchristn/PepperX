namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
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
    using Touchstone.Core;

    /// <summary>
    /// S20: browser-based POST uploads (Amazon S3 <c>PostObject</c>) on a node. On an anonymous node a form needs no
    /// signature, but its policy is enforced; with <c>S3.AllowAnonymous</c> false the policy signature (SigV4, and SigV2
    /// per D7) is verified, and AWSSDK.S3 <c>CreatePresignedPost</c> works. The form's fields set the object's content
    /// type, content headers, user metadata, tags, and checksum; <c>success_action_status</c> and
    /// <c>success_action_redirect</c> shape the answer; the header rules of <c>PutObject</c> (S15, S16) and D9 apply to the
    /// fields; and a trusted proxy's <c>x-pepperx-post-policy-verified</c> is honored only from <c>S3.TrustedProxies</c>.
    /// Part of <see cref="S3ProtocolSuite"/>, so Durable and Memory.
    /// </summary>
    internal static class S3PostObjectCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string AccessKey = "post-access";
        private const string SecretKey = "post-secret-key";
        private const string Region = "us-west-1";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "PostObjectForm", "S20: on an anonymous node a form upload stores the file with its Content-Type, content headers, x-amz-meta-*, tagging, and checksum; ${filename} takes the file's base name; success_action_status 200, 201 (PostResponse), and the default 204, and success_action_redirect (303 with bucket, key, etag) answer as Amazon S3 does", ct => FormAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PostObjectRefusals", "S20: a form's fields get PutObject's rules: a public ACL is AccessControlListNotSupported, a storage class InvalidStorageClass, SSE-C NotImplemented, the structured envelope type InvalidArgument (D9), a wrong checksum or Content-MD5 BadDigest, a missing key or file InvalidArgument, a missing bucket NoSuchBucket, a body that is not a form 412; none stores anything", ct => RefusalsAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PostObjectPolicy", "S20: an unsigned form's policy is still enforced: eq, starts-with (and Content-Type's per-value rule), the bucket, extra fields (x-ignore-* exempt), expiration, a policy that does not decode, and content-length-range (EntityTooLarge, EntityTooSmall) are refused as Amazon S3 refuses them and store nothing; x-pepperx-post-policy-verified from an untrusted peer changes nothing", ct => PolicyAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PostObjectAuthenticated", "S20: with S3.AllowAnonymous false a SigV4 form and a SigV2 form (D7) are verified; a wrong secret is SignatureDoesNotMatch, an unknown key or an unsigned form AccessDenied, and a signed form still has its policy enforced; AWSSDK.S3 CreatePresignedPost with a key prefix and a size range uploads, and a file over the range is refused", ct => AuthenticatedAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PostObjectAwsAnswers", "S01.4 probes POST-1 to POST-11: the policy is evaluated after ${filename} is replaced; a form without Content-Type stores binary/octet-stream; an unknown operator and a two-property object condition are InvalidPolicyDocument with Amazon S3's messages; with S3.AllowAnonymous false a malformed credential or another service is 400 InvalidArgument and an x-amz-date on another day than the scope is accepted", ct => AwsAnswersAsync(ct)),
                new TestCaseDescriptor(SuiteId, "PostObjectTrustedProxy", "S20: x-pepperx-post-policy-verified from an S3.TrustedProxies peer skips policy evaluation with S3.BehindWarden (Warden evaluated it against the bucket name its client used); without the setting or the header the policy is evaluated", ct => TrustedProxyAsync(ct))
            };
        }

        #endregion

        #region Private-Methods

        private static async Task FormAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, null, ct).ConfigureAwait(false))
            using (HttpClient http = NoRedirects())
            using (AmazonS3Client s3 = Client(server.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string url = server.S3ServiceUrl!.TrimEnd('/');
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                byte[] file = RandomNumberGenerator.GetBytes(70 * 1024 + 5);

                // The default answer: 204 with Location and ETag, the file stored byte for byte.
                S3PostFormBuilder form = new S3PostFormBuilder { File = file };
                form.Add("key", "plain.bin");
                using (HttpResponseMessage post = await form.PostAsync(http, url + "/" + bucket, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)post.StatusCode, "default answer: " + await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    Check.Equal("\"" + Convert.ToHexString(MD5.HashData(file)).ToLowerInvariant() + "\"", post.Headers.ETag?.ToString(), "ETag is the file's MD5");
                    Check.True(post.Headers.Location != null && post.Headers.Location.ToString().EndsWith("/" + bucket + "/plain.bin", StringComparison.Ordinal), "Location names the object: " + post.Headers.Location);
                    Check.True(post.Headers.Contains("x-amz-checksum-crc64nvme"), "the default CRC64NVME is computed and returned (D6)");
                }

                Check.True((await ReadAsync(s3, bucket, "plain.bin", ct).ConfigureAwait(false)).AsSpan().SequenceEqual(file), "stored byte for byte");

                // Every field an object takes, and ${filename} with a path in the filename (only the base name counts).
                byte[] text = Encoding.UTF8.GetBytes("hello form upload");
                form = new S3PostFormBuilder { File = text, FileName = "C:/Users/ada/photo one.txt" };
                form.Add("key", "uploads/${filename}")
                    .Add("Content-Type", "text/plain")
                    .Add("Content-Disposition", "attachment; filename=\"${filename}\"")
                    .Add("Cache-Control", "max-age=60")
                    .Add("Content-Language", "en")
                    .Add("x-amz-meta-color", "blue")
                    .Add("x-amz-meta-Owner", "Ada")
                    .Add("tagging", "<Tagging><TagSet><Tag><Key>team</Key><Value>web</Value></Tag><Tag><Key>tier</Key><Value>1</Value></Tag></TagSet></Tagging>")
                    .Add("x-amz-checksum-crc32", S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, text))
                    .Add("success_action_status", "201");
                form.After.Add(new KeyValuePair<string, string>("x-amz-meta-after", "ignored"));
                using (HttpResponseMessage post = await form.PostAsync(http, url + "/" + bucket, null, ct).ConfigureAwait(false))
                {
                    string xml = await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(201, (int)post.StatusCode, "success_action_status 201: " + xml);
                    Check.True(xml.Contains("<PostResponse", StringComparison.Ordinal), "a PostResponse body: " + xml);
                    Check.True(xml.Contains("<Bucket>" + bucket + "</Bucket>", StringComparison.Ordinal), "PostResponse Bucket");
                    Check.True(xml.Contains("<Key>uploads/photo one.txt</Key>", StringComparison.Ordinal), "PostResponse Key with ${filename} replaced by the base name: " + xml);
                    Check.True(xml.Contains("<ETag>", StringComparison.Ordinal) && xml.Contains("<Location>", StringComparison.Ordinal), "PostResponse ETag and Location");
                    Check.Equal(S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, text), Header(post, "x-amz-checksum-crc32"), "the CRC32 is returned");
                }

                GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "uploads/photo one.txt", ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false);
                Check.Equal("text/plain", head.Headers.ContentType, "Content-Type from the form");
                Check.Equal("attachment; filename=\"photo one.txt\"", head.Headers.ContentDisposition, "Content-Disposition, ${filename} replaced in it too");
                Check.Equal("max-age=60", head.Headers.CacheControl, "Cache-Control");
                Check.Equal("en", head.Headers["Content-Language"], "Content-Language");
                Check.Equal("blue", head.Metadata["color"], "x-amz-meta-color");
                Check.Equal("Ada", head.Metadata["owner"], "x-amz-meta-Owner, its name lowercased");
                Check.True(head.Metadata["after"] == null, "a field after the file is ignored");
                Check.Equal(S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, text), head.ChecksumCRC32, "the CRC32 is stored");
                GetObjectTaggingResponse tags = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "uploads/photo one.txt" }, ct).ConfigureAwait(false);
                Check.Equal("team=web,tier=1", String.Join(",", tags.Tagging.OrderBy(t => t.Key).Select(t => t.Key + "=" + t.Value)), "tags from the tagging field");

                // success_action_status 200, and a value Amazon S3 does not take (answered 204).
                foreach (KeyValuePair<string, int> status in new Dictionary<string, int> { { "200", 200 }, { "202", 204 } })
                {
                    form = new S3PostFormBuilder { File = text };
                    form.Add("key", "status-" + status.Key).Add("success_action_status", status.Key);
                    using (HttpResponseMessage post = await form.PostAsync(http, url + "/" + bucket, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(status.Value, (int)post.StatusCode, "success_action_status " + status.Key);
                        Check.Equal(String.Empty, await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "success_action_status " + status.Key + ": no body");
                    }
                }

                // success_action_redirect: 303 to the page with bucket, key, and etag added.
                form = new S3PostFormBuilder { File = text, FileName = "done.txt" };
                form.Add("key", "redirect/${filename}").Add("success_action_redirect", "https://app.example.com/uploaded?from=form");
                using (HttpResponseMessage post = await form.PostAsync(http, url + "/" + bucket, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(303, (int)post.StatusCode, "success_action_redirect");
                    string location = post.Headers.Location?.ToString() ?? String.Empty;
                    Check.True(location.StartsWith("https://app.example.com/uploaded?from=form&bucket=" + bucket + "&key=redirect%2Fdone.txt&etag=", StringComparison.Ordinal), "303 Location: " + location);
                }

                Check.Equal("hello form upload", Encoding.UTF8.GetString(await ReadAsync(s3, bucket, "redirect/done.txt", ct).ConfigureAwait(false)), "the redirected upload is stored");

                // x-amz-checksum-algorithm alone has the node compute that algorithm.
                form = new S3PostFormBuilder { File = text };
                form.Add("key", "sha256").Add("x-amz-checksum-algorithm", "SHA256");
                using (HttpResponseMessage post = await form.PostAsync(http, url + "/" + bucket, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)post.StatusCode, "x-amz-checksum-algorithm SHA256");
                    Check.Equal(S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Sha256, text), Header(post, "x-amz-checksum-sha256"), "the SHA-256 is computed and returned");
                }

                // PepperX's expiry metadata works in a form as in a header.
                form = new S3PostFormBuilder { File = text };
                form.Add("key", "ttl").Add(PepperX.Core.Constants.S3TtlSecondsMetadata, "3600");
                using (HttpResponseMessage post = await form.PostAsync(http, url + "/" + bucket, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)post.StatusCode, "expiry metadata");
                }

                GetObjectMetadataResponse ttl = await s3.GetObjectMetadataAsync(bucket, "ttl", ct).ConfigureAwait(false);
                Check.True(ttl.Metadata[PepperX.Core.Constants.S3ExpiresUtcMetadata.Substring("x-amz-meta-".Length)] != null, "the object expires");
            }
        }

        private static async Task RefusalsAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, null, ct).ConfigureAwait(false))
            using (HttpClient http = NoRedirects())
            using (AmazonS3Client s3 = Client(server.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string url = server.S3ServiceUrl!.TrimEnd('/');
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                byte[] text = Encoding.UTF8.GetBytes("refused");

                await ExpectAsync(http, url + "/" + bucket, Form(text, "acl-public", "acl", "public-read"), 400, "AccessControlListNotSupported", "acl public-read", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(text, "acl-bogus", "acl", "everyone"), 400, "InvalidArgument", "an acl Amazon S3 does not define", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(text, "grant", "x-amz-grant-read", "id=someone"), 400, "AccessControlListNotSupported", "x-amz-grant-read", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(text, "glacier", "x-amz-storage-class", "GLACIER"), 400, "InvalidStorageClass", "x-amz-storage-class GLACIER", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(text, "ssec", "x-amz-server-side-encryption-customer-algorithm", "AES256"), 501, "NotImplemented", "SSE-C", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(text, "kms", "x-amz-server-side-encryption", "aws:kms"), 501, "NotImplemented", "SSE-KMS", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(text, "lock", "x-amz-object-lock-mode", "GOVERNANCE"), 501, "NotImplemented", "object lock", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(Encoding.UTF8.GetBytes("{\"ValueType\":\"Hash\",\"Value\":{\"a\":\"1\"}}"), "structured", "Content-Type", PepperX.Core.Constants.ValueEnvelopeContentType), 400, "InvalidArgument", "the structured envelope type (D9)", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(text, "badcrc", "x-amz-checksum-crc32", "AAAAAA=="), 400, "BadDigest", "a wrong x-amz-checksum-crc32", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(text, "badmd5", "Content-MD5", Convert.ToBase64String(new byte[16])), 400, "BadDigest", "a wrong Content-MD5", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(text, "badalg", "x-amz-checksum-algorithm", "MD4"), 400, "InvalidRequest", "an unknown x-amz-checksum-algorithm", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(text, "badtags", "tagging", "<Tagging><TagSet>"), 400, "MalformedXML", "tagging that does not parse", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/no-such-bucket-" + Guid.NewGuid().ToString("N").Substring(0, 8), Form(text, "nobucket"), 404, "NoSuchBucket", "a missing bucket", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/" + bucket, Form(text, "expected-owner", "x-amz-expected-bucket-owner", "123456789012"), 403, "AccessDenied", "x-amz-expected-bucket-owner other than the node's owner", ct).ConfigureAwait(false);

                S3PostFormBuilder noKey = new S3PostFormBuilder { File = text };
                noKey.Add("Content-Type", "text/plain");
                await ExpectAsync(http, url + "/" + bucket, noKey, 400, "InvalidArgument", "no key field", ct).ConfigureAwait(false);

                using (StringContent notForm = new StringContent("key=x", Encoding.UTF8, "application/x-www-form-urlencoded"))
                using (HttpResponseMessage post = await http.PostAsync(url + "/" + bucket, notForm, ct).ConfigureAwait(false))
                {
                    Check.Equal(412, (int)post.StatusCode, "a POST body that is not multipart/form-data");
                    Check.True((await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Contains("<Code>PreconditionFailed</Code>", StringComparison.Ordinal), "PreconditionFailed");
                }

                ListObjectsV2Response listed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct).ConfigureAwait(false);
                Check.Equal(0, listed.S3Objects?.Count ?? 0, "no refused form stored anything");

                // The owner-only canned ACLs are accepted.
                foreach (string acl in new string[] { "private", "bucket-owner-full-control" })
                {
                    using (HttpResponseMessage post = await Form(text, "acl-" + acl, "acl", acl).PostAsync(http, url + "/" + bucket, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(204, (int)post.StatusCode, "acl " + acl + " is accepted");
                    }
                }
            }
        }

        private static async Task PolicyAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, null, ct).ConfigureAwait(false))
            using (HttpClient http = NoRedirects())
            using (AmazonS3Client s3 = Client(server.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string url = server.S3ServiceUrl!.TrimEnd('/');
                string bucket = DbTest.NewContainerName();
                string target = url + "/" + bucket;
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                byte[] text = Encoding.UTF8.GetBytes("0123456789");
                DateTime later = DateTime.UtcNow.AddMinutes(10);
                string[] good = new string[] { "{\"bucket\":\"" + bucket + "\"}", "[\"starts-with\",\"$key\",\"user/ada/\"]", "[\"starts-with\",\"$Content-Type\",\"image/\"]", "[\"content-length-range\",5,20]" };

                S3PostFormBuilder ok = Unsigned(text, S3PostFormBuilder.Policy(later, good), "user/ada/a.png", "image/png");
                ok.Add("x-ignore-tracking", "anything");
                using (HttpResponseMessage post = await ok.PostAsync(http, target, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)post.StatusCode, "a form inside its policy: " + await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                }

                await ExpectAsync(http, target, Unsigned(text, S3PostFormBuilder.Policy(later, good), "user/bob/a.png", "image/png"), 403, "AccessDenied", "starts-with $key", ct, "Invalid according to Policy: Policy Condition failed: [\"starts-with\", \"$key\", \"user/ada/\"]").ConfigureAwait(false);
                await ExpectAsync(http, target, Unsigned(text, S3PostFormBuilder.Policy(later, good), "user/ada/a.png", "image/png, text/html"), 403, "AccessDenied", "starts-with $Content-Type checks each value", ct).ConfigureAwait(false);
                await ExpectAsync(http, target, Unsigned(text, S3PostFormBuilder.Policy(later, "{\"bucket\":\"another-bucket\"}", "{\"key\":\"k\"}", "{\"Content-Type\":\"image/png\"}"), "k", "image/png"), 403, "AccessDenied", "the bucket condition", ct, "Policy Condition failed: [\"eq\", \"$bucket\", \"another-bucket\"]").ConfigureAwait(false);
                await ExpectAsync(http, target, Unsigned(text, S3PostFormBuilder.Policy(later, "{\"key\":\"k\"}", "{\"Content-Type\":\"image/gif\"}"), "k", "image/png"), 403, "AccessDenied", "eq $Content-Type", ct).ConfigureAwait(false);

                S3PostFormBuilder extra = Unsigned(text, S3PostFormBuilder.Policy(later, good), "user/ada/b.png", "image/png");
                extra.Add("x-amz-meta-unlisted", "1");
                await ExpectAsync(http, target, extra, 403, "AccessDenied", "a field no condition names", ct, "Invalid according to Policy: Extra input fields: x-amz-meta-unlisted").ConfigureAwait(false);

                await ExpectAsync(http, target, Unsigned(text, S3PostFormBuilder.Policy(DateTime.UtcNow.AddMinutes(-1), good), "user/ada/c.png", "image/png"), 403, "AccessDenied", "an expired policy", ct, "Invalid according to Policy: Policy expired.").ConfigureAwait(false);
                await ExpectAsync(http, target, Unsigned(RandomNumberGenerator.GetBytes(21), S3PostFormBuilder.Policy(later, good), "user/ada/big.png", "image/png"), 400, "EntityTooLarge", "a file over content-length-range", ct).ConfigureAwait(false);
                await ExpectAsync(http, target, Unsigned(RandomNumberGenerator.GetBytes(4), S3PostFormBuilder.Policy(later, good), "user/ada/small.png", "image/png"), 400, "EntityTooSmall", "a file under content-length-range", ct).ConfigureAwait(false);
                await ExpectAsync(http, target, Unsigned(RandomNumberGenerator.GetBytes(2 * 1024 * 1024), S3PostFormBuilder.Policy(later, "[\"starts-with\",\"$key\",\"\"]", "[\"starts-with\",\"$Content-Type\",\"\"]", "[\"content-length-range\",0,1048576]"), "huge.bin", "application/octet-stream"), 400, "EntityTooLarge", "a 2 MiB file over a 1 MiB range, refused while it streams", ct).ConfigureAwait(false);

                S3PostFormBuilder undecodable = new S3PostFormBuilder { File = text };
                undecodable.Add("key", "x").Add("policy", "not base64!");
                await ExpectAsync(http, target, undecodable, 400, "InvalidPolicyDocument", "a policy that is not base64", ct).ConfigureAwait(false);

                // The trusted proxy header is ignored from a peer S3.TrustedProxies does not list (none here).
                S3PostFormBuilder spoof = Unsigned(text, S3PostFormBuilder.Policy(later, good), "user/eve/a.png", "image/png");
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, target))
                {
                    request.Content = spoof.Content();
                    request.Headers.TryAddWithoutValidation(S3PostForm.PolicyVerifiedHeader, "true");
                    using (HttpResponseMessage post = await http.SendAsync(request, ct).ConfigureAwait(false))
                    {
                        Check.Equal(403, (int)post.StatusCode, "x-pepperx-post-policy-verified from an untrusted peer is ignored");
                    }
                }

                ListObjectsV2Response listed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct).ConfigureAwait(false);
                Check.Equal("user/ada/a.png", String.Join(",", (listed.S3Objects ?? new List<S3Object>()).Select(o => o.Key)), "only the form inside its policy stored anything");
            }
        }

        private static async Task AuthenticatedAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
            }, ct).ConfigureAwait(false))
            using (HttpClient http = NoRedirects())
            using (AmazonS3Client s3 = Client(server.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string url = server.S3ServiceUrl!.TrimEnd('/');
                string bucket = DbTest.NewContainerName();
                string target = url + "/" + bucket;
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                byte[] text = Encoding.UTF8.GetBytes("signed form upload");
                DateTime now = DateTime.UtcNow;
                DateTime later = now.AddMinutes(10);

                // SigV4.
                List<string> conditions = new List<string>(S3PostFormBuilder.SigV4Conditions(AccessKey, Region, now)) { "{\"bucket\":\"" + bucket + "\"}", "[\"starts-with\",\"$key\",\"in/\"]" };
                string policy = S3PostFormBuilder.Policy(later, conditions.ToArray());
                S3PostFormBuilder v4 = new S3PostFormBuilder { File = text };
                v4.Add("key", "in/v4.txt").SignV4(policy, AccessKey, SecretKey, Region, now);
                using (HttpResponseMessage post = await v4.PostAsync(http, target, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)post.StatusCode, "a SigV4 form: " + await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                }

                Check.Equal("signed form upload", Encoding.UTF8.GetString(await ReadAsync(s3, bucket, "in/v4.txt", ct).ConfigureAwait(false)), "the SigV4 form stored the file");

                S3PostFormBuilder wrongSecret = new S3PostFormBuilder { File = text };
                wrongSecret.Add("key", "in/wrong.txt").SignV4(policy, AccessKey, "not-the-secret", Region, now);
                await ExpectAsync(http, target, wrongSecret, 403, "SignatureDoesNotMatch", "signed with another secret", ct).ConfigureAwait(false);

                S3PostFormBuilder unknown = new S3PostFormBuilder { File = text };
                unknown.Add("key", "in/unknown.txt").SignV4(S3PostFormBuilder.Policy(later, S3PostFormBuilder.SigV4Conditions("someone-else", Region, now).Concat(new string[] { "[\"starts-with\",\"$key\",\"\"]" }).ToArray()), "someone-else", SecretKey, Region, now);
                await ExpectAsync(http, target, unknown, 403, "AccessDenied", "an unknown access key", ct).ConfigureAwait(false);

                await ExpectAsync(http, target, Form(text, "in/unsigned.txt"), 403, "AccessDenied", "an unsigned form", ct).ConfigureAwait(false);

                S3PostFormBuilder outside = new S3PostFormBuilder { File = text };
                outside.Add("key", "elsewhere/v4.txt").SignV4(policy, AccessKey, SecretKey, Region, now);
                await ExpectAsync(http, target, outside, 403, "AccessDenied", "a signed form outside its policy", ct, "Policy Condition failed").ConfigureAwait(false);

                // SigV2 (D7: a node accepts SigV2).
                string v2Policy = S3PostFormBuilder.Policy(later, "{\"bucket\":\"" + bucket + "\"}", "[\"starts-with\",\"$key\",\"in/\"]");
                S3PostFormBuilder v2 = new S3PostFormBuilder { File = text };
                v2.Add("key", "in/v2.txt").SignV2(v2Policy, AccessKey, SecretKey);
                using (HttpResponseMessage post = await v2.PostAsync(http, target, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)post.StatusCode, "a SigV2 form: " + await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                }

                // AWSSDK.S3 CreatePresignedPost: a key prefix and a size range.
                CreatePresignedPostRequest presign = new CreatePresignedPostRequest
                {
                    BucketName = bucket,
                    Key = "sdk/${filename}",
                    Expires = DateTime.UtcNow.AddMinutes(10)
                };
                presign.Conditions.Add(S3PostCondition.StartsWith("key", "sdk/"));
                presign.Conditions.Add(S3PostCondition.ContentLengthRange(1, 1024));
                presign.Fields["Content-Type"] = "text/plain";
                presign.Conditions.Add(S3PostCondition.ExactMatch("Content-Type", "text/plain"));
                CreatePresignedPostResponse presigned = await s3.CreatePresignedPostAsync(presign).ConfigureAwait(false);
                Check.True(presigned.Fields.ContainsKey("x-amz-signature"), "the SDK signs the policy with SigV4: " + String.Join(",", presigned.Fields.Keys));

                S3PostFormBuilder sdk = new S3PostFormBuilder { File = text, FileName = "from-sdk.txt" };
                foreach (KeyValuePair<string, string> field in presigned.Fields) sdk.Add(field.Key, field.Value);
                using (HttpResponseMessage post = await sdk.PostAsync(http, presigned.Url, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)post.StatusCode, "the SDK's presigned POST to " + presigned.Url + ": " + await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                }

                GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(bucket, "sdk/from-sdk.txt", ct).ConfigureAwait(false);
                Check.Equal("text/plain", head.Headers.ContentType, "the SDK's Content-Type field");

                S3PostFormBuilder tooBig = new S3PostFormBuilder { File = RandomNumberGenerator.GetBytes(2048), FileName = "big.txt" };
                foreach (KeyValuePair<string, string> field in presigned.Fields) tooBig.Add(field.Key, field.Value);
                await ExpectAsync(http, presigned.Url, tooBig, 400, "EntityTooLarge", "a file over the SDK's size range", ct).ConfigureAwait(false);
            }
        }

        private static async Task AwsAnswersAsync(CancellationToken ct)
        {
            byte[] text = Encoding.UTF8.GetBytes("aws answers");
            DateTime later = DateTime.UtcNow.AddMinutes(10);

            // An anonymous node still evaluates the policy.
            await using (RestTestServer open = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, null, ct).ConfigureAwait(false))
            using (HttpClient http = NoRedirects())
            using (AmazonS3Client s3 = Client(open.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string target = open.S3ServiceUrl!.TrimEnd('/') + "/" + DbTest.NewContainerName();
                string bucket = target.Substring(target.LastIndexOf('/') + 1);
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);

                // POST-1: conditions see the key after ${filename} is replaced.
                S3PostFormBuilder substituted = new S3PostFormBuilder { File = text, FileName = "a.txt" };
                substituted.Add("key", "u/${filename}").Add("policy", S3PostFormBuilder.Policy(later, "[\"eq\",\"$key\",\"u/a.txt\"]"));
                using (HttpResponseMessage post = await substituted.PostAsync(http, target, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)post.StatusCode, "POST-1 an eq naming the substituted key holds: " + await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                }

                S3PostFormBuilder literal = new S3PostFormBuilder { File = text, FileName = "b.txt" };
                literal.Add("key", "u/${filename}").Add("policy", S3PostFormBuilder.Policy(later, "[\"eq\",\"$key\",\"u/${filename}\"]"));
                await ExpectAsync(http, target, literal, 403, "AccessDenied", "POST-1 an eq naming the literal ${filename} fails", ct, "Invalid according to Policy: Policy Condition failed").ConfigureAwait(false);

                // POST-5: no Content-Type field stores binary/octet-stream (the file part says application/octet-stream).
                using (HttpResponseMessage head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, target + "/u/a.txt"), ct).ConfigureAwait(false))
                {
                    Check.Equal("binary/octet-stream", head.Content.Headers.ContentType?.ToString(), "POST-5 the stored Content-Type of a form without one");
                }

                // POST-10, POST-11.
                // On an anonymous node S3Server decodes the policy before any PepperX hook runs, and S3Server 8.3.3 words an
                // unknown operator "Invalid Simple-Condition" where Amazon S3 says "Invalid Condition" (POST-10). The signed
                // case below gets Amazon S3's message.
                await ExpectAsync(http, target, Unsigned(text, S3PostFormBuilder.Policy(later, "[\"sounds-like\",\"$key\",\"x\"]"), "u/x.txt", null), 400, "InvalidPolicyDocument", "POST-10 an unknown operator (anonymous node, S3Server's wording)", ct, "unknown operation 'sounds-like'.").ConfigureAwait(false);
                await ExpectAsync(http, target, Unsigned(text, S3PostFormBuilder.Policy(later, "{\"bucket\":\"" + bucket + "\",\"x-amz-meta-probe\":\"expected\"}", "[\"starts-with\",\"$key\",\"u/\"]"), "u/x.txt", null), 400, "InvalidPolicyDocument", "POST-11 an object condition with two properties", ct, "Simple-Conditions must have exactly one property specified.").ConfigureAwait(false);
            }

            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
            }, ct).ConfigureAwait(false))
            using (HttpClient http = NoRedirects())
            using (AmazonS3Client s3 = Client(server.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string bucket = DbTest.NewContainerName();
                string target = server.S3ServiceUrl!.TrimEnd('/') + "/" + bucket;
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                DateTime now = DateTime.UtcNow;

                // POST-2: a malformed credential; POST-4: a scope for another service (signed with that scope).
                S3PostFormBuilder malformed = new S3PostFormBuilder { File = text };
                malformed.Add("key", "in/m.txt").Add("x-amz-algorithm", "AWS4-HMAC-SHA256").Add("x-amz-credential", "not-a-credential")
                    .Add("x-amz-date", now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)).Add("policy", S3PostFormBuilder.Policy(later, "{\"bucket\":\"" + bucket + "\"}")).Add("x-amz-signature", new string('0', 64));
                await ExpectAsync(http, target, malformed, 400, "InvalidArgument", "POST-2 a malformed credential", ct, "the Credential is mal-formed; expecting \"&lt;YOUR-AKID&gt;/YYYYMMDD/REGION/SERVICE/aws4_request\".").ConfigureAwait(false);

                await ExpectAsync(http, target, Scoped(bucket, "in/e.txt", text, now, now.ToString("yyyyMMdd", CultureInfo.InvariantCulture), "ec2"), 400, "InvalidArgument", "POST-4 a scope for another service", ct, "incorrect service \"ec2\". This endpoint belongs to \"s3\".").ConfigureAwait(false);

                // POST-10 on a node that verifies signatures: Amazon S3's message.
                await ExpectAsync(http, target, Scoped(bucket, "in/u.txt", text, now, now.ToString("yyyyMMdd", CultureInfo.InvariantCulture), "s3", "[\"sounds-like\",\"$key\",\"x\"]"), 400, "InvalidPolicyDocument", "POST-10 an unknown operator in a signed form", ct, "Invalid Policy: Invalid Condition: unknown operation 'sounds-like'.").ConfigureAwait(false);

                // POST-3: an x-amz-date a day after the scope date is accepted.
                using (HttpResponseMessage post = await Scoped(bucket, "in/d.txt", text, now, now.AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture), "s3").PostAsync(http, target, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)post.StatusCode, "POST-3 x-amz-date on another day than the scope: " + await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                }
            }
        }

        /// <summary>
        /// A SigV4 form whose credential scope names <paramref name="scopeDate"/> and <paramref name="service"/>, signed with
        /// that scope, and whose x-amz-date is <paramref name="signedAt"/>.
        /// </summary>
        private static S3PostFormBuilder Scoped(string bucket, string key, byte[] file, DateTime signedAt, string scopeDate, string service, string? extraCondition = null)
        {
            string amzDate = signedAt.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string credential = AccessKey + "/" + scopeDate + "/" + Region + "/" + service + "/aws4_request";
            List<string> conditions = new List<string> { "{\"bucket\":\"" + bucket + "\"}", "[\"starts-with\",\"$key\",\"in/\"]",
                "{\"x-amz-algorithm\":\"AWS4-HMAC-SHA256\"}", "{\"x-amz-credential\":\"" + credential + "\"}", "{\"x-amz-date\":\"" + amzDate + "\"}" };
            if (extraCondition != null) conditions.Add(extraCondition);
            string policy = S3PostFormBuilder.Policy(signedAt.AddMinutes(10), conditions.ToArray());
            S3PostFormBuilder form = new S3PostFormBuilder { File = file };
            form.Add("key", key).Add("x-amz-algorithm", "AWS4-HMAC-SHA256").Add("x-amz-credential", credential).Add("x-amz-date", amzDate).Add("policy", policy);
            form.Add("x-amz-signature", S3PostForm.SignV4(policy, SecretKey, scopeDate, Region, service));
            return form;
        }

        private static async Task TrustedProxyAsync(CancellationToken ct)
        {
            await TrustedProxyAsync(true, ct).ConfigureAwait(false);
            await TrustedProxyAsync(false, ct).ConfigureAwait(false);
        }

        private static async Task TrustedProxyAsync(bool behindWarden, CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.BehindWarden = behindWarden;
                s.S3.TrustedProxies = new List<string> { "127.0.0.1/32", "::1/128" };
            }, ct).ConfigureAwait(false))
            using (HttpClient http = NoRedirects())
            using (AmazonS3Client s3 = Client(server.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string url = server.S3ServiceUrl!.TrimEnd('/');
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                byte[] text = Encoding.UTF8.GetBytes("verified upstream");

                // The policy names the bucket by the name the client used through Warden, not the node's.
                string policy = S3PostFormBuilder.Policy(DateTime.UtcNow.AddMinutes(10), "{\"bucket\":\"frontend-name\"}", "{\"key\":\"k\"}");
                foreach (bool verified in new bool[] { false, true })
                {
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, url + "/" + bucket))
                    {
                        request.Content = Unsigned(text, policy, "k", null).Content();
                        if (verified) request.Headers.TryAddWithoutValidation(S3PostForm.PolicyVerifiedHeader, "true");
                        using (HttpResponseMessage post = await http.SendAsync(request, ct).ConfigureAwait(false))
                        {
                            Check.Equal(verified && behindWarden ? 204 : 403, (int)post.StatusCode, "header " + verified + ", S3.BehindWarden " + behindWarden + ": policy evaluation is skipped only with both");
                        }
                    }
                }

                if (behindWarden) Check.Equal("verified upstream", Encoding.UTF8.GetString(await ReadAsync(s3, bucket, "k", ct).ConfigureAwait(false)), "stored");
            }
        }

        private static S3PostFormBuilder Form(byte[] file, string key, params string[] nameValues)
        {
            S3PostFormBuilder form = new S3PostFormBuilder { File = file };
            form.Add("key", key);
            for (int i = 0; i + 1 < nameValues.Length; i += 2) form.Add(nameValues[i], nameValues[i + 1]);
            return form;
        }

        private static S3PostFormBuilder Unsigned(byte[] file, string policy, string key, string? contentType)
        {
            S3PostFormBuilder form = new S3PostFormBuilder { File = file };
            form.Add("key", key);
            if (contentType != null) form.Add("Content-Type", contentType);
            form.Add("policy", policy);
            return form;
        }

        private static async Task ExpectAsync(HttpClient http, string url, S3PostFormBuilder form, int status, string code, string label, CancellationToken ct, string? message = null)
        {
            using (HttpResponseMessage post = await form.PostAsync(http, url, null, ct).ConfigureAwait(false))
            {
                string xml = await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)post.StatusCode, label + ": " + xml);
                Check.True(xml.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": " + code + ": " + xml);
                if (message != null) Check.True(xml.Contains(System.Security.SecurityElement.Escape(message) ?? message, StringComparison.Ordinal) || xml.Contains(message, StringComparison.Ordinal), label + ": message '" + message + "': " + xml);
            }
        }

        private static string? Header(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            return response.Headers.TryGetValues(name, out values) ? values.FirstOrDefault() : null;
        }

        private static async Task<byte[]> ReadAsync(AmazonS3Client s3, string bucket, string key, CancellationToken ct)
        {
            using (GetObjectResponse get = await s3.GetObjectAsync(bucket, key, ct).ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                await get.ResponseStream.CopyToAsync(ms, ct).ConfigureAwait(false);
                return ms.ToArray();
            }
        }

        private static HttpClient NoRedirects()
        {
            return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        }

        private static AmazonS3Client Client(string url, string accessKey, string secretKey)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = url,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = Region,
                MaxErrorRetry = 0,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };
            return new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config);
        }

        #endregion
    }
}
