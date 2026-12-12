namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Exceptions;
    using PepperX.Core.S3;
    using Touchstone.Core;

    /// <summary>
    /// <c>Content-MD5</c> on a node (S09 in <c>S3_IMPROVEMENTS_PLAN.md</c>): a correct digest is accepted, a wrong one is
    /// <c>400 BadDigest</c> and a malformed one <c>400 InvalidDigest</c>, on every operation that carries a body
    /// (<c>PutObject</c> plain, <c>aws-chunked</c>, and structured; <c>UploadPart</c>; <c>CompleteMultipartUpload</c>;
    /// <c>DeleteObjects</c>; object and bucket tagging; <c>PutBucketVersioning</c>; <c>PutBucketLifecycleConfiguration</c>;
    /// <c>CreateBucket</c>), and a refused request leaves nothing behind. Part of <see cref="S3ProtocolSuite"/>, so it runs
    /// in Durable and Memory mode.
    /// </summary>
    public static class S3ContentMd5Cases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string Ns = "xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"";
        private const string EnvelopeType = "application/vnd.pepperx.value+json";
        private const string AccessKey = "md5-access";
        private const string SecretKey = "md5-secret";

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
                new TestCaseDescriptor(SuiteId, "ContentMd5Core", "ContentMd5 parses only base64 of 16 bytes, and ContentMd5Stream passes the body through and throws at its end on a mismatch, read whole or trickled", ct => CoreAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ContentMd5PutObject", "PutObject with Content-MD5: correct is stored, wrong is 400 BadDigest and malformed 400 InvalidDigest, plain, aws-chunked, and structured, and a refused write changes nothing", ct => PutObjectAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ContentMd5Multipart", "UploadPart and CompleteMultipartUpload with Content-MD5: a wrong part digest stages nothing and keeps the part already staged; a wrong completion digest completes nothing", ct => MultipartAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ContentMd5Documents", "DeleteObjects, Put(Object|Bucket)Tagging, PutBucketVersioning, PutBucketLifecycleConfiguration, and CreateBucket with a wrong or malformed Content-MD5 change nothing; a correct one applies; a body-less request ignores it", ct => DocumentsAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ContentMd5Large", "A 100 MiB streamed PutObject with a wrong Content-MD5 is 400 BadDigest and leaves no object; with the right one it is stored", ct => LargeAsync(ct)),
                new TestCaseDescriptor(SuiteId, "ContentMd5Sdk", "AWS SDK MD5Digest on PutObject and UploadPart, unsigned and with S3.AllowAnonymous false (streaming and signed payloads)", ct => SdkAsync(ct))
            };
        }

        #endregion

        #region Private-Methods

        private static async Task CoreAsync(CancellationToken ct)
        {
            byte[] body = Encoding.UTF8.GetBytes("The quick brown fox jumps over the lazy dog");

            // RFC 1321 test vector, as Content-MD5 carries it.
            Check.Equal("nhB9nTcrtoJr2B01QqQZ1g==", ContentMd5.Compute(body), "known answer");
            Check.Equal(Md5(body), ContentMd5.Compute(body), "Compute");
            Check.True(ContentMd5.Parse(null) == null, "no header, no digest");
            Check.True(ContentMd5.Parse("nhB9nTcrtoJr2B01QqQZ1g==")!.AsSpan().SequenceEqual(MD5.HashData(body)), "parsed digest");
            Check.True(ContentMd5.Parse("  nhB9nTcrtoJr2B01QqQZ1g==\t") != null, "surrounding whitespace is ignored");
            foreach (string bad in new string[] { "", " ", "nhB9nTcrtoJr2B01QqQZ1g", "nhB9nTcrtoJr2B01QqQZ1g=", "nhB9nTcrtoJr2B01QqQZ1g==A", "9e107d9d372bb6826bd81d3542a419d6", Convert.ToBase64String(new byte[15]), Convert.ToBase64String(new byte[17]), "nhB9nTcrtoJr2B01QqQZ1g-=", "n hB9nTcrtoJr2B01QqQZ1g=" })
            {
                bool refused = false;
                try
                {
                    ContentMd5.Parse(bad);
                }
                catch (InvalidContentDigestException)
                {
                    refused = true;
                }

                Check.True(refused, "refused: '" + bad + "'");
            }

            byte[] expected = MD5.HashData(body);
            ContentMd5.Verify(expected, MD5.HashData(body));
            ContentMd5.VerifyHex(expected, Md5Hex(body).ToUpperInvariant());
            await ExpectMismatchAsync(() => { ContentMd5.Verify(expected, new byte[16]); return Task.CompletedTask; }, "Verify").ConfigureAwait(false);
            await ExpectMismatchAsync(() => { ContentMd5.VerifyHex(expected, "zz"); return Task.CompletedTask; }, "VerifyHex of a non-hex digest").ConfigureAwait(false);

            foreach (int trickle in new int[] { 1, 7, 4096 })
            {
                using (MemoryStream source = new MemoryStream(body))
                using (ContentMd5Stream verifying = new ContentMd5Stream(source, expected))
                using (MemoryStream copy = new MemoryStream())
                {
                    byte[] buffer = new byte[trickle];
                    while (true)
                    {
                        int read = trickle % 2 == 1 ? await verifying.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false) : verifying.Read(buffer, 0, buffer.Length);
                        if (read == 0) break;
                        copy.Write(buffer, 0, read);
                    }

                    Check.True(copy.ToArray().AsSpan().SequenceEqual(body), "passed through at " + trickle);
                    Check.True(verifying.Verified, "verified at " + trickle);
                    Check.Equal(0, verifying.Read(buffer, 0, buffer.Length), "a read after the end is still zero");
                }

                using (MemoryStream source = new MemoryStream(body))
                using (ContentMd5Stream verifying = new ContentMd5Stream(source, new byte[16]))
                {
                    byte[] buffer = new byte[trickle];
                    long passed = 0;
                    await ExpectMismatchAsync(async () =>
                    {
                        while (true)
                        {
                            int read = await verifying.ReadAsync(buffer, ct).ConfigureAwait(false);
                            if (read == 0) break;
                            passed += read;
                        }
                    }, "mismatch at " + trickle).ConfigureAwait(false);
                    Check.Equal((long)body.Length, passed, "every byte passed before the end refused at " + trickle);
                    Check.False(verifying.Verified, "not verified");
                    await ExpectMismatchAsync(() => { int again = verifying.Read(buffer, 0, buffer.Length); Check.Equal(-1, again, "unreachable"); return Task.CompletedTask; }, "a read after a refused end refuses again").ConfigureAwait(false);
                }
            }

            using (MemoryStream empty = new MemoryStream(Array.Empty<byte>()))
            using (ContentMd5Stream verifying = new ContentMd5Stream(empty, Convert.FromBase64String("1B2M2Y8AsgTpgAmY7PhCfg==")))
            {
                Check.Equal(0, await verifying.ReadAsync(new byte[8], 0, 8, ct).ConfigureAwait(false), "an empty body with the MD5 of no bytes");
                Check.True(verifying.Verified, "empty verified");
            }
        }

        private static async Task ExpectMismatchAsync(Func<Task> action, string label)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (ContentDigestMismatchException)
            {
                return;
            }

            throw new Exception("Assertion failed: " + label + " did not throw ContentDigestMismatchException");
        }

        private static async Task PutObjectAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            string url = server.S3ServiceUrl + "/" + bucket;
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    byte[] first = RandomNumberGenerator.GetBytes(4096);
                    byte[] second = RandomNumberGenerator.GetBytes(4096);

                    using (HttpResponseMessage ok = await SendAsync(http, HttpMethod.Put, url + "/k", first, Md5(first), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)ok.StatusCode, "correct Content-MD5 accepted: " + await ok.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                        Check.Equal("\"" + Md5Hex(first) + "\"", ok.Headers.ETag?.Tag, "ETag is the MD5 of the body");
                    }

                    await ExpectAsync(http, HttpMethod.Put, url + "/k", second, Md5(first), 400, "BadDigest", "an overwrite whose digest is another body's", ct).ConfigureAwait(false);
                    await ExpectBytesAsync(http, url + "/k", first, "a refused overwrite leaves the object as it was", ct).ConfigureAwait(false);

                    await ExpectAsync(http, HttpMethod.Put, url + "/new", second, Md5(first), 400, "BadDigest", "a new key with a wrong digest", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, url + "/new", second, "not base64 at all!", 400, "InvalidDigest", "not base64", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, url + "/new", second, Convert.ToBase64String(new byte[15]), 400, "InvalidDigest", "15 bytes", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, url + "/new", second, Md5Hex(second), 400, "InvalidDigest", "hexadecimal instead of base64", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, url + "/new", 404, "no refused PutObject created the key", ct).ConfigureAwait(false);

                    // Surrounding whitespace is tolerated, as HTTP header values allow it.
                    using (HttpResponseMessage padded = await SendAsync(http, HttpMethod.Put, url + "/padded", second, " " + Md5(second) + " ", ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)padded.StatusCode, "a padded digest is accepted");
                    }

                    // aws-chunked: the digest is of the decoded payload.
                    byte[] decoded = Encoding.ASCII.GetBytes("hello world");
                    string framed = "5\r\nhello\r\n6\r\n world\r\n0\r\n\r\n";
                    using (HttpResponseMessage chunked = await SendChunkedAsync(http, url + "/chunked", framed, Md5(decoded), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)chunked.StatusCode, "aws-chunked with the digest of the decoded payload: " + await chunked.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    }

                    using (HttpResponseMessage chunkedWrong = await SendChunkedAsync(http, url + "/chunked", "5\r\nother\r\n0\r\n\r\n", Md5(decoded), ct).ConfigureAwait(false))
                    {
                        string xml = await chunkedWrong.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(400, (int)chunkedWrong.StatusCode, "aws-chunked with a wrong digest: " + xml);
                        Check.True(xml.Contains("<Code>BadDigest</Code>", StringComparison.Ordinal), "aws-chunked code: " + xml);
                    }

                    await ExpectBytesAsync(http, url + "/chunked", decoded, "a refused aws-chunked overwrite changes nothing", ct).ConfigureAwait(false);

                    // A structured value: the digest is of the envelope bytes sent.
                    byte[] envelope = Encoding.UTF8.GetBytes("{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\"}}");
                    await ExpectAsync(http, HttpMethod.Put, url + "/h", envelope, Md5(first), 400, "BadDigest", "a structured PutObject with a wrong digest", ct, EnvelopeType).ConfigureAwait(false);
                    await ExpectStatusAsync(http, url + "/h", 404, "the refused structured PutObject created nothing", ct).ConfigureAwait(false);
                    using (HttpResponseMessage hash = await SendAsync(http, HttpMethod.Put, url + "/h", envelope, Md5(envelope), ct, EnvelopeType).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)hash.StatusCode, "a structured PutObject with the right digest: " + await hash.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    }

                    Check.Equal("1", (await DataTypeApi.ReplyAsync(bucket, "h", "HGET", new object?[] { "a" }, ct).ConfigureAwait(false)).GetString(), "stored as a hash");
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task MultipartAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            string url = server.S3ServiceUrl + "/" + bucket;
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    string uploadId;
                    using (HttpResponseMessage init = await SendAsync(http, HttpMethod.Post, url + "/mp?uploads", Array.Empty<byte>(), null, ct).ConfigureAwait(false))
                    {
                        string xml = await init.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(200, (int)init.StatusCode, "initiate: " + xml);
                        uploadId = Element(xml, "UploadId");
                    }

                    string part = url + "/mp?partNumber=1&uploadId=" + Uri.EscapeDataString(uploadId);
                    byte[] good = RandomNumberGenerator.GetBytes(64 * 1024);
                    byte[] other = RandomNumberGenerator.GetBytes(64 * 1024);
                    string etag;
                    using (HttpResponseMessage staged = await SendAsync(http, HttpMethod.Put, part, good, Md5(good), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)staged.StatusCode, "UploadPart with the right digest");
                        etag = staged.Headers.ETag?.Tag ?? String.Empty;
                        Check.Equal("\"" + Md5Hex(good) + "\"", etag, "part ETag");
                    }

                    await ExpectAsync(http, HttpMethod.Put, part, other, Md5(good), 400, "BadDigest", "re-uploading part 1 with a wrong digest", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, url + "/mp?partNumber=2&uploadId=" + Uri.EscapeDataString(uploadId), other, Md5(good), 400, "BadDigest", "part 2 with a wrong digest", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, url + "/mp?partNumber=2&uploadId=" + Uri.EscapeDataString(uploadId), other, "%%%", 400, "InvalidDigest", "part 2 with a malformed digest", ct).ConfigureAwait(false);

                    string listUrl = url + "/mp?uploadId=" + Uri.EscapeDataString(uploadId);
                    using (HttpResponseMessage parts = await http.GetAsync(listUrl, ct).ConfigureAwait(false))
                    {
                        string xml = await parts.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(200, (int)parts.StatusCode, "ListParts: " + xml);
                        Check.Equal(1, Regex.Matches(xml, "<Part>").Count, "only part 1 is staged: " + xml);
                        Check.True(xml.Contains(Md5Hex(good), StringComparison.Ordinal), "part 1 is still the first upload: " + xml);
                    }

                    byte[] complete = Encoding.UTF8.GetBytes("<CompleteMultipartUpload " + Ns + "><Part><PartNumber>1</PartNumber><ETag>" + etag + "</ETag></Part></CompleteMultipartUpload>");
                    await ExpectAsync(http, HttpMethod.Post, listUrl, complete, Md5(good), 400, "BadDigest", "CompleteMultipartUpload with a wrong digest", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Post, listUrl, complete, "AAAA", 400, "InvalidDigest", "CompleteMultipartUpload with a malformed digest", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, url + "/mp", 404, "a refused completion created no object", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, listUrl, 200, "the upload is still open", ct).ConfigureAwait(false);

                    using (HttpResponseMessage done = await SendAsync(http, HttpMethod.Post, listUrl, complete, Md5(complete), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)done.StatusCode, "CompleteMultipartUpload with the right digest: " + await done.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    }

                    await ExpectBytesAsync(http, url + "/mp", good, "the completed object is part 1 as first uploaded", ct).ConfigureAwait(false);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task DocumentsAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string created = DbTest.NewContainerName();
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            string url = server.S3ServiceUrl + "/" + bucket;
            byte[] wrongBody = Encoding.UTF8.GetBytes("not this body");
            string wrong = Md5(wrongBody);
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    // CreateBucket with a CreateBucketConfiguration body.
                    byte[] configuration = Encoding.UTF8.GetBytes("<CreateBucketConfiguration " + Ns + "><LocationConstraint>us-west-1</LocationConstraint></CreateBucketConfiguration>");
                    await ExpectAsync(http, HttpMethod.Put, server.S3ServiceUrl + "/" + created, configuration, wrong, 400, "BadDigest", "CreateBucket with a wrong digest", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, server.S3ServiceUrl + "/" + created, 404, "the refused CreateBucket created no bucket", ct, HttpMethod.Head).ConfigureAwait(false);
                    using (HttpResponseMessage made = await SendAsync(http, HttpMethod.Put, server.S3ServiceUrl + "/" + created, configuration, Md5(configuration), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)made.StatusCode, "CreateBucket with the right digest: " + await made.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    }

                    byte[] value = Encoding.UTF8.GetBytes("v");
                    foreach (string key in new string[] { "a", "b" })
                    {
                        using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/" + key, value, null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)put.StatusCode, "seed " + key);
                        }
                    }

                    // DeleteObjects.
                    byte[] delete = Encoding.UTF8.GetBytes("<Delete " + Ns + "><Object><Key>a</Key></Object></Delete>");
                    await ExpectAsync(http, HttpMethod.Post, url + "?delete", delete, wrong, 400, "BadDigest", "DeleteObjects with a wrong digest", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Post, url + "?delete", delete, "x", 400, "InvalidDigest", "DeleteObjects with a malformed digest", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, url + "/a", 200, "a refused DeleteObjects deleted nothing", ct).ConfigureAwait(false);
                    using (HttpResponseMessage deleted = await SendAsync(http, HttpMethod.Post, url + "?delete", delete, Md5(delete), ct).ConfigureAwait(false))
                    {
                        string xml = await deleted.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(200, (int)deleted.StatusCode, "DeleteObjects with the right digest: " + xml);
                        Check.True(xml.Contains("<Deleted>", StringComparison.Ordinal), "a reported deleted: " + xml);
                    }

                    await ExpectStatusAsync(http, url + "/a", 404, "a is gone", ct).ConfigureAwait(false);

                    // PutObjectTagging.
                    byte[] tagging = Encoding.UTF8.GetBytes("<Tagging " + Ns + "><TagSet><Tag><Key>env</Key><Value>prod</Value></Tag></TagSet></Tagging>");
                    await ExpectAsync(http, HttpMethod.Put, url + "/b?tagging", tagging, wrong, 400, "BadDigest", "PutObjectTagging with a wrong digest", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, url + "/b?tagging", tagging, "!!", 400, "InvalidDigest", "PutObjectTagging with a malformed digest", ct).ConfigureAwait(false);
                    Check.False((await GetTextAsync(http, url + "/b?tagging", ct).ConfigureAwait(false)).Contains("<Key>env</Key>", StringComparison.Ordinal), "a refused PutObjectTagging set no tag");
                    await ExpectOkAsync(http, HttpMethod.Put, url + "/b?tagging", tagging, Md5(tagging), "PutObjectTagging with the right digest", ct).ConfigureAwait(false);
                    Check.True((await GetTextAsync(http, url + "/b?tagging", ct).ConfigureAwait(false)).Contains("<Key>env</Key>", StringComparison.Ordinal), "the tag is set");

                    // PutBucketTagging.
                    await ExpectAsync(http, HttpMethod.Put, url + "?tagging", tagging, wrong, 400, "BadDigest", "PutBucketTagging with a wrong digest", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, url + "?tagging", 404, "a refused PutBucketTagging set no tag (NoSuchTagSet)", ct).ConfigureAwait(false);
                    await ExpectOkAsync(http, HttpMethod.Put, url + "?tagging", tagging, Md5(tagging), "PutBucketTagging with the right digest", ct).ConfigureAwait(false);
                    Check.True((await GetTextAsync(http, url + "?tagging", ct).ConfigureAwait(false)).Contains("<Key>env</Key>", StringComparison.Ordinal), "the bucket tag is set");

                    // PutBucketVersioning.
                    byte[] versioning = Encoding.UTF8.GetBytes("<VersioningConfiguration " + Ns + "><Status>Enabled</Status></VersioningConfiguration>");
                    await ExpectAsync(http, HttpMethod.Put, url + "?versioning", versioning, wrong, 400, "BadDigest", "PutBucketVersioning with a wrong digest", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, url + "?versioning", versioning, Md5Hex(versioning), 400, "InvalidDigest", "PutBucketVersioning with a malformed digest", ct).ConfigureAwait(false);
                    Check.False((await GetTextAsync(http, url + "?versioning", ct).ConfigureAwait(false)).Contains("<Status>", StringComparison.Ordinal), "a refused PutBucketVersioning left versioning off");
                    await ExpectOkAsync(http, HttpMethod.Put, url + "?versioning", versioning, Md5(versioning), "PutBucketVersioning with the right digest", ct).ConfigureAwait(false);
                    Check.True((await GetTextAsync(http, url + "?versioning", ct).ConfigureAwait(false)).Contains("<Status>Enabled</Status>", StringComparison.Ordinal), "versioning is enabled");

                    // PutBucketLifecycleConfiguration.
                    byte[] lifecycle = Encoding.UTF8.GetBytes("<LifecycleConfiguration " + Ns + "><Rule><ID>a</ID><Filter><Prefix></Prefix></Filter><Status>Enabled</Status><NoncurrentVersionExpiration><NoncurrentDays>10</NoncurrentDays></NoncurrentVersionExpiration></Rule></LifecycleConfiguration>");
                    await ExpectAsync(http, HttpMethod.Put, url + "?lifecycle", lifecycle, wrong, 400, "BadDigest", "PutBucketLifecycleConfiguration with a wrong digest", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, url + "?lifecycle", 404, "a refused PutBucketLifecycleConfiguration set no rule", ct).ConfigureAwait(false);
                    await ExpectOkAsync(http, HttpMethod.Put, url + "?lifecycle", lifecycle, Md5(lifecycle), "PutBucketLifecycleConfiguration with the right digest", ct).ConfigureAwait(false);
                    Check.True((await GetTextAsync(http, url + "?lifecycle", ct).ConfigureAwait(false)).Contains("<NoncurrentDays>10</NoncurrentDays>", StringComparison.Ordinal), "the rule is set");

                    // A request without a body ignores the header, as Amazon S3 does.
                    using (HttpRequestMessage get = new HttpRequestMessage(HttpMethod.Get, url + "/b"))
                    {
                        get.Headers.TryAddWithoutValidation("Content-MD5", "not a digest");
                        using (HttpResponseMessage read = await http.SendAsync(get, ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)read.StatusCode, "GetObject ignores Content-MD5");
                        }
                    }
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
                await DataTypeApi.DeleteContainerAsync(created, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task LargeAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            string url = server.S3ServiceUrl + "/" + bucket;
            try
            {
                byte[] body = new byte[100 * 1024 * 1024];
                new Random(9).NextBytes(body);
                string right = Md5(body);
                byte[] digest = Convert.FromBase64String(right);
                digest[0] ^= 0xFF;
                string wrong = Convert.ToBase64String(digest);

                using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
                {
                    await ExpectAsync(http, HttpMethod.Put, url + "/large", body, wrong, 400, "BadDigest", "100 MiB with a wrong digest", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, url + "/large", 404, "the refused 100 MiB upload left no object", ct, HttpMethod.Head).ConfigureAwait(false);

                    using (HttpResponseMessage ok = await SendAsync(http, HttpMethod.Put, url + "/large", body, right, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)ok.StatusCode, "100 MiB with the right digest");
                        Check.Equal("\"" + Md5Hex(body) + "\"", ok.Headers.ETag?.Tag, "its ETag");
                    }

                    using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, url + "/large"))
                    using (HttpResponseMessage headed = await http.SendAsync(head, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)headed.StatusCode, "HeadObject");
                        Check.Equal((long)body.Length, headed.Content.Headers.ContentLength ?? -1, "HeadObject length");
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
            RestTestServer shared = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            await SdkCasesAsync(shared.S3ServiceUrl!, "pepperx", "pepperx", ct).ConfigureAwait(false);

            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
                s.S3.MultipartMinPartBytes = 0;
            }, ct).ConfigureAwait(false))
            {
                await SdkCasesAsync(server.S3ServiceUrl!, AccessKey, SecretKey, ct).ConfigureAwait(false);
            }
        }

        private static async Task SdkCasesAsync(string url, string accessKey, string secretKey, CancellationToken ct)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = url,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1",
                MaxErrorRetry = 0,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };

            using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config))
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                byte[] body = RandomNumberGenerator.GetBytes(256 * 1024 + 3);
                byte[] other = RandomNumberGenerator.GetBytes(1024);

                foreach (bool chunked in new bool[] { true, false })
                {
                    string label = chunked ? "streaming" : "single-chunk";
                    string key = "sdk-" + (chunked ? "chunked" : "plain");
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, InputStream = new MemoryStream(body), MD5Digest = Md5(body), UseChunkEncoding = chunked }, ct).ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, InputStream = new MemoryStream(other), MD5Digest = Md5(body), UseChunkEncoding = chunked }, ct), "BadDigest", label + " PutObject with a wrong MD5Digest").ConfigureAwait(false);
                    using (GetObjectResponse get = await s3.GetObjectAsync(bucket, key, ct).ConfigureAwait(false))
                    using (MemoryStream read = new MemoryStream())
                    {
                        await get.ResponseStream.CopyToAsync(read, ct).ConfigureAwait(false);
                        Check.True(read.ToArray().AsSpan().SequenceEqual(body), label + ": the refused overwrite left the object as it was");
                    }
                }

                InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp" }, ct).ConfigureAwait(false);
                UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(body), MD5Digest = Md5(body) }, ct).ConfigureAwait(false);
                await ExpectSdkAsync(() => s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(other), MD5Digest = Md5(body) }, ct), "BadDigest", "UploadPart with a wrong MD5Digest").ConfigureAwait(false);
                CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId };
                complete.AddPartETags(new List<PartETag> { new PartETag(1, part.ETag) });
                await s3.CompleteMultipartUploadAsync(complete, ct).ConfigureAwait(false);
                Check.Equal((long)body.Length, (await s3.GetObjectMetadataAsync(bucket, "mp", ct).ConfigureAwait(false)).ContentLength, "the completed object is the part that matched its digest");

                foreach (string key in new string[] { "sdk-chunked", "sdk-plain", "mp" }) await s3.DeleteObjectAsync(bucket, key, ct).ConfigureAwait(false);
                await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectSdkAsync(Func<Task> call, string code, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(400, (int)ex.StatusCode, label + ": status (" + ex.ErrorCode + ": " + ex.Message + ")");
                Check.Equal(code, ex.ErrorCode, label + ": code");
                return;
            }

            throw new Exception("Assertion failed: " + label + " succeeded");
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, byte[] body, string? md5, CancellationToken ct, string? contentType = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                request.Content = new ByteArrayContent(body);
                if (contentType != null) request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                if (md5 != null) request.Content.Headers.TryAddWithoutValidation("Content-MD5", md5);
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task<HttpResponseMessage> SendChunkedAsync(HttpClient http, string url, string framed, string md5, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url))
            {
                request.Headers.TryAddWithoutValidation("x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER");
                request.Content = new ByteArrayContent(Encoding.ASCII.GetBytes(framed));
                request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "aws-chunked");
                request.Content.Headers.TryAddWithoutValidation("Content-MD5", md5);
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectAsync(HttpClient http, HttpMethod method, string url, byte[] body, string md5, int status, string code, string label, CancellationToken ct, string? contentType = null)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, body, md5, ct, contentType).ConfigureAwait(false))
            {
                string xml = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, label + ": status: " + xml);
                Check.True(xml.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": code " + code + ": " + xml);
            }
        }

        private static async Task ExpectOkAsync(HttpClient http, HttpMethod method, string url, byte[] body, string md5, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, body, md5, ct).ConfigureAwait(false))
            {
                int status = (int)response.StatusCode;
                Check.True(status == 200 || status == 204, label + ": status " + status + ": " + await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
        }

        private static async Task ExpectStatusAsync(HttpClient http, string url, int status, string label, CancellationToken ct, HttpMethod? method = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method ?? HttpMethod.Get, url))
            using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
            {
                Check.Equal(status, (int)response.StatusCode, label);
            }
        }

        private static async Task<string> GetTextAsync(HttpClient http, string url, CancellationToken ct)
        {
            using (HttpResponseMessage response = await http.GetAsync(url, ct).ConfigureAwait(false))
            {
                return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectBytesAsync(HttpClient http, string url, byte[] expected, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await http.GetAsync(url, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)response.StatusCode, label + ": read status");
                byte[] actual = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                Check.True(actual.AsSpan().SequenceEqual(expected), label);
            }
        }

        private static string Element(string xml, string name)
        {
            Match match = Regex.Match(xml, "<" + name + ">([^<]*)</" + name + ">");
            Check.True(match.Success, name + " in " + xml);
            return match.Groups[1].Value;
        }

        private static string Md5(byte[] body)
        {
            return Convert.ToBase64String(MD5.HashData(body));
        }

        private static string Md5Hex(byte[] body)
        {
            return Convert.ToHexString(MD5.HashData(body)).ToLowerInvariant();
        }

        #endregion
    }
}
