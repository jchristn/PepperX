namespace Test.Shared.Suites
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
    using Touchstone.Core;

    /// <summary>
    /// Verifies the S3-compatible surface using the AWS SDK for .NET against an in-process server.
    /// </summary>
    public static class S3ProtocolSuite
    {

        /// <summary>
        /// Cases skipped when the suite is retargeted to Memory mode, with the reason.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips
        {
            get
            {
                Dictionary<string, string> skips = new Dictionary<string, string>(S3StreamingGetCases.MemorySkips);
                foreach (KeyValuePair<string, string> skip in S3ConditionalWriteCases.MemorySkips) skips[skip.Key] = skip.Value;
                foreach (KeyValuePair<string, string> skip in S3SignedPayloadCases.MemorySkips) skips[skip.Key] = skip.Value;
                return skips;
            }
        }

        /// <summary>
        /// Build the S3 protocol suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestSuiteDescriptor("S3Protocol", "S3 protocol", new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("S3Protocol", "Unavailable", "S3 protocol (database unavailable)", _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable")
                });
            }

            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("S3Protocol", "BucketLifecycle", "Bucket create, list, and delete via AWS SDK", async ct =>
                    {
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            string bucket = DbTest.NewContainerName();
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);

                            ListBucketsResponse buckets = await s3.ListBucketsAsync(ct);
                            bool found = false;
                            foreach (S3Bucket b in buckets.Buckets) if (b.BucketName == bucket) found = true;
                            Check.True(found, "bucket listed");

                            await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
                        }
                    }),

                    new TestCaseDescriptor("S3Protocol", "ObjectLifecycle", "Put, get, and delete an object via AWS SDK", async ct =>
                    {
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            string bucket = DbTest.NewContainerName();
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);

                            await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "a/b/c.txt", ContentBody = "s3-payload", ContentType = "text/plain" }, ct);

                            using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "a/b/c.txt" }, ct))
                            using (StreamReader reader = new StreamReader(get.ResponseStream))
                            {
                                string content = await reader.ReadToEndAsync(ct);
                                Check.Equal("s3-payload", content, "object content round-trips via S3");
                            }

                            await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "a/b/c.txt" }, ct);
                        }
                    }),

                    new TestCaseDescriptor("S3Protocol", "CrossProtocol", "Object written via S3 is readable via REST", async ct =>
                    {
                        string bucket = DbTest.NewContainerName();
                        using (AmazonS3Client s3 = await NewClientAsync(ct))
                        {
                            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                            await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "shared", ContentBody = "cross-protocol", ContentType = "text/plain" }, ct);
                        }

                        System.Net.Http.HttpResponseMessage read = await (await SharedServer.GetAsync(ct)).Client.GetAsync("/v1.0/containers/" + bucket + "/object?key=shared", ct);
                        Check.Equal("cross-protocol", await read.Content.ReadAsStringAsync(ct), "S3-written object read via REST");
                    })
                };
            cases.AddRange(EtagAndCopyCases());
            cases.AddRange(S3ListingCases.Build());
            cases.AddRange(S3ListBucketsCases.Build());
            cases.AddRange(S3SubresourceCases.Build());
            cases.AddRange(S3AuthenticationCases.Build());
            cases.AddRange(S3PresignedUrlCases.Build());
            cases.AddRange(S3PresignedHeaderCases.Build());
            cases.AddRange(S3ChunkedBodyCases.Build());
            cases.AddRange(S3UploadModeCases.Build());
            cases.AddRange(S3ChunkSignatureCases.Build());
            cases.AddRange(S3SignedPayloadCases.Build());
            cases.AddRange(S3ObjectHeadersCases.Build());
            cases.AddRange(S3BaselineCases.Build());
            cases.AddRange(S3StreamingGetCases.Build());
            cases.AddRange(S3ContentMd5Cases.Build());
            cases.AddRange(S3HeaderPolicyCases.Build());
            cases.AddRange(S3AccessControlCases.Build());
            cases.AddRange(S3DeleteObjectCases.Build());
            cases.AddRange(S3ConditionalReadCases.Build());
            cases.AddRange(S3PartReadCases.Build());
            cases.AddRange(RestConditionalReadCases.Build());
            cases.AddRange(S3ConditionalWriteCases.Build());
            cases.AddRange(S3ChecksumCases.Build());
            cases.AddRange(S3MultipartChecksumCases.Build());
            cases.AddRange(S3VirtualHostCases.Build());
            cases.AddRange(S3PostObjectCases.Build());
            cases.AddRange(S3CorsCases.Build());

            return new TestSuiteDescriptor(suiteId: "S3Protocol", displayName: "S3 protocol", cases: cases);
        }

        /// <summary>
        /// PutObject ETags and CopyObject (M14 follow-up): both targets, strings and structured values.
        /// </summary>
        /// <returns>Cases.</returns>
        private static List<TestCaseDescriptor> EtagAndCopyCases()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(new TestCaseDescriptor("S3Protocol", "PutObjectEtag", "PutObject returns the quoted MD5 ETag that HeadObject, GetObject, and ListObjects report", async ct =>
            {
                await WithBucketsAsync(1, async (buckets, s3) =>
                {
                    string bucket = buckets[0];
                    byte[] body = Encoding.UTF8.GetBytes("etag-payload-" + Guid.NewGuid().ToString("N"));
                    PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "s", InputStream = new MemoryStream(body), ContentType = "text/plain" }, ct);
                    string expected = "\"" + Md5Hex(body) + "\"";
                    Check.Equal(expected, put.ETag, "PutObject ETag is the quoted MD5 of the body");
                    Check.Equal(expected, (await s3.GetObjectMetadataAsync(bucket, "s", ct)).ETag, "HeadObject ETag");
                    using (GetObjectResponse get = await s3.GetObjectAsync(bucket, "s", ct))
                    {
                        Check.Equal(expected, get.ETag, "GetObject ETag");
                    }
                    ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct);
                    Check.Equal(expected, list.S3Objects[0].ETag, "ListObjects ETag");

                    // Raw HTTP: the header itself, quoted.
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    using (HttpClient http = new HttpClient())
                    {
                        HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, server.S3ServiceUrl + "/" + bucket + "/raw");
                        req.Content = new ByteArrayContent(body);
                        using (HttpResponseMessage resp = await http.SendAsync(req, ct))
                        {
                            Check.Equal(200, (int)resp.StatusCode, "raw put status");
                            Check.Equal(expected, resp.Headers.ETag?.Tag, "raw ETag header");
                        }
                    }

                    // An empty body has the MD5 of no bytes.
                    PutObjectResponse empty = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "empty", InputStream = new MemoryStream(Array.Empty<byte>()) }, ct);
                    Check.Equal("\"d41d8cd98f00b204e9800998ecf8427e\"", empty.ETag, "empty body ETag");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "PutObjectAbove128MiB", "A single PutObject larger than S3Server's 128 MiB default is accepted up to Storage.MaxObjectBytes", async ct =>
            {
                await WithBucketsAsync(1, async (buckets, s3) =>
                {
                    string bucket = buckets[0];
                    byte[] body = new byte[129 * 1024 * 1024];
                    new Random(129).NextBytes(body);
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
                    {
                        HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, server.S3ServiceUrl + "/" + bucket + "/large");
                        req.Content = new ByteArrayContent(body);
                        using (HttpResponseMessage resp = await http.SendAsync(req, ct))
                        {
                            Check.Equal(200, (int)resp.StatusCode, "a 129 MiB single PutObject is accepted");
                            Check.Equal("\"" + Md5Hex(body) + "\"", resp.Headers.ETag?.Tag, "its ETag is the MD5 of the whole body");
                        }
                    }

                    Check.Equal((long)body.Length, (await s3.GetObjectMetadataAsync(bucket, "large", ct)).ContentLength, "HeadObject reports the full length");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "PutObjectEnvelopeEtag", "An envelope PutObject returns the MD5 of the bytes sent; HeadObject and GetObject agree when the envelope is canonical", async ct =>
            {
                await WithBucketsAsync(1, async (buckets, s3) =>
                {
                    string bucket = buckets[0];
                    await DataTypeApi.CommandAsync(bucket, "seed", "HSET", new object?[] { "f1", "v1", "f2", "v2" }, ct);
                    string canonical;
                    using (HttpResponseMessage read = await DataTypeApi.GetObjectAsync(bucket, "seed", String.Empty, ct))
                    {
                        canonical = await read.Content.ReadAsStringAsync(ct);
                    }

                    PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "h", ContentBody = canonical, ContentType = DataTypeApi.EnvelopeType }, ct);
                    string expected = "\"" + Md5Hex(Encoding.UTF8.GetBytes(canonical)) + "\"";
                    Check.Equal(expected, put.ETag, "envelope PutObject ETag");
                    Check.Equal(expected, (await s3.GetObjectMetadataAsync(bucket, "h", ct)).ETag, "HeadObject ETag");
                    using (GetObjectResponse get = await s3.GetObjectAsync(bucket, "h", ct))
                    {
                        Check.Equal(expected, get.ETag, "GetObject ETag");
                    }
                    Check.Equal("hash", (await DataTypeApi.ReplyAsync(bucket, "h", "TYPE", Array.Empty<object?>(), ct)).GetString(), "stored as a hash");

                    // Whitespace the server does not keep: the ETag is still that of the bytes sent.
                    string spaced = "{ \"Type\" : \"Hash\", \"Value\" : { \"a\" : \"1\" } }";
                    PutObjectResponse put2 = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "h2", ContentBody = spaced, ContentType = DataTypeApi.EnvelopeType }, ct);
                    Check.Equal("\"" + Md5Hex(Encoding.UTF8.GetBytes(spaced)) + "\"", put2.ETag, "ETag of the bytes sent");
                    Check.Equal("1", (await DataTypeApi.ReplyAsync(bucket, "h2", "HGET", new object?[] { "a" }, ct)).GetString(), "stored");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "CopyObjectString", "CopyObject within and across buckets keeps bytes, content type, tags, and expiry, and replies with the new ETag", async ct =>
            {
                await WithBucketsAsync(2, async (buckets, s3) =>
                {
                    string a = buckets[0];
                    string b = buckets[1];
                    byte[] body = Encoding.UTF8.GetBytes("copy-me-" + Guid.NewGuid().ToString("N"));
                    PutObjectRequest put = new PutObjectRequest { BucketName = a, Key = "dir/src file+%.txt", InputStream = new MemoryStream(body), ContentType = "text/x-copy" };
                    put.Metadata.Add("pepperx-ttl-seconds", "900");
                    put.TagSet = new List<Tag> { new Tag { Key = "team", Value = "red" } };
                    await s3.PutObjectAsync(put, ct);
                    GetObjectMetadataResponse sourceHead = await s3.GetObjectMetadataAsync(a, "dir/src file+%.txt", ct);
                    string sourceExpiry = sourceHead.Metadata["x-amz-meta-pepperx-expires-utc"];

                    foreach (string target in new string[] { a, b })
                    {
                        CopyObjectResponse copy = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = a, SourceKey = "dir/src file+%.txt", DestinationBucket = target, DestinationKey = "dst" }, ct);
                        string label = target == a ? "same bucket" : "cross bucket";
                        Check.Equal("\"" + Md5Hex(body) + "\"", copy.ETag, label + ": CopyObjectResult ETag");
                        Check.NotNull(copy.LastModified, label + ": LastModified");

                        GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(target, "dst", ct);
                        Check.Equal(copy.ETag, head.ETag, label + ": HeadObject ETag matches");
                        Check.Equal("text/x-copy", head.Headers.ContentType, label + ": content type copied");
                        Check.Equal(sourceExpiry, head.Metadata["x-amz-meta-pepperx-expires-utc"], label + ": expiry copied");
                        Check.Equal(body.Length, (int)head.ContentLength, label + ": length");
                        using (GetObjectResponse get = await s3.GetObjectAsync(target, "dst", ct))
                        using (MemoryStream ms = new MemoryStream())
                        {
                            await get.ResponseStream.CopyToAsync(ms, ct);
                            Check.True(ms.ToArray().AsSpan().SequenceEqual(body), label + ": bytes copied");
                        }
                        GetObjectTaggingResponse tags = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = target, Key = "dst" }, ct);
                        Check.Equal(1, tags.Tagging.Count, label + ": one tag");
                        Check.Equal("red", tags.Tagging[0].Value, label + ": tag copied");
                    }

                    // The copy is independent of the source, and a copy over an existing key replaces it.
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = a, Key = "dir/src file+%.txt", ContentBody = "changed" }, ct);
                    using (GetObjectResponse get = await s3.GetObjectAsync(b, "dst", ct))
                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                    {
                        Check.Equal(Encoding.UTF8.GetString(body), await reader.ReadToEndAsync(ct), "copy unchanged by a later source write");
                    }
                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = a, SourceKey = "dir/src file+%.txt", DestinationBucket = b, DestinationKey = "dst" }, ct);
                    using (GetObjectResponse get = await s3.GetObjectAsync(b, "dst", ct))
                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                    {
                        Check.Equal("changed", await reader.ReadToEndAsync(ct), "copy replaces the destination");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "CopyObjectReplace", "x-amz-metadata-directive and x-amz-tagging-directive REPLACE take content type, expiry, and tags from the request; a self-copy needs REPLACE", async ct =>
            {
                await WithBucketsAsync(1, async (buckets, s3) =>
                {
                    string bucket = buckets[0];
                    PutObjectRequest put = new PutObjectRequest { BucketName = bucket, Key = "src", ContentBody = "replace-me", ContentType = "text/plain" };
                    put.Metadata.Add("pepperx-ttl-seconds", "900");
                    put.TagSet = new List<Tag> { new Tag { Key = "team", Value = "red" } };
                    await s3.PutObjectAsync(put, ct);

                    CopyObjectRequest replace = new CopyObjectRequest
                    {
                        SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "dst",
                        MetadataDirective = S3MetadataDirective.REPLACE, ContentType = "application/x-new",
                        TaggingDirective = TaggingDirective.REPLACE, TagSet = new List<Tag> { new Tag { Key = "team", Value = "blue" } }
                    };
                    replace.Metadata.Add("pepperx-expires-utc", "2099-01-02T03:04:05Z");
                    await s3.CopyObjectAsync(replace, ct);
                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(bucket, "dst", ct);
                    Check.Equal("application/x-new", head.Headers.ContentType, "content type replaced");
                    Check.True(head.Metadata["x-amz-meta-pepperx-expires-utc"].StartsWith("2099-01-02T03:04:05", StringComparison.Ordinal), "expiry replaced");
                    GetObjectTaggingResponse tags = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "dst" }, ct);
                    Check.Equal("blue", tags.Tagging[0].Value, "tags replaced");

                    // REPLACE without expiry metadata: no expiry (the bucket has no default TTL).
                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "plain", MetadataDirective = S3MetadataDirective.REPLACE }, ct);
                    Check.False((await s3.GetObjectMetadataAsync(bucket, "plain", ct)).Metadata.Keys.Contains("x-amz-meta-pepperx-expires-utc"), "no expiry after REPLACE without one");

                    // Copying an object onto itself without REPLACE changes nothing and is refused, as in Amazon S3.
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "src" }, 400, "InvalidRequest", "self copy", ct);

                    // With REPLACE it rewrites the metadata in place and keeps the bytes.
                    CopyObjectResponse self = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "src", MetadataDirective = S3MetadataDirective.REPLACE, ContentType = "text/x-self" }, ct);
                    Check.Equal("\"" + Md5Hex(Encoding.UTF8.GetBytes("replace-me")) + "\"", self.ETag, "self copy ETag");
                    using (GetObjectResponse get = await s3.GetObjectAsync(bucket, "src", ct))
                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                    {
                        Check.Equal("replace-me", await reader.ReadToEndAsync(ct), "bytes kept");
                        Check.Equal("text/x-self", get.Headers.ContentType, "content type replaced in place");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "CopyObjectErrors", "CopyObject conditions and errors: PreconditionFailed, NoSuchKey, NoSuchBucket, InvalidArgument", async ct =>
            {
                await WithBucketsAsync(1, async (buckets, s3) =>
                {
                    string bucket = buckets[0];
                    PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "src", ContentBody = "conditional" }, ct);
                    string etag = put.ETag;
                    DateTime past = DateTime.UtcNow.AddDays(-1);
                    DateTime future = DateTime.UtcNow.AddDays(1);

                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "ok", ETagToMatch = etag, ETagToNotMatch = "\"other\"", ModifiedSinceDate = past, UnmodifiedSinceDate = future }, ct);
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "d", ETagToMatch = "\"other\"" }, 412, "PreconditionFailed", "if-match", ct);
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "d", ETagToNotMatch = etag }, 412, "PreconditionFailed", "if-none-match", ct);
                    DateTime sourceModified = (await s3.GetObjectMetadataAsync(bucket, "src", ct)).LastModified!.Value.ToUniversalTime();
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "d", ModifiedSinceDate = sourceModified }, 412, "PreconditionFailed", "if-modified-since the source's Last-Modified", ct);
                    // Amazon S3 ignores an if-modified-since later than its clock (S01.4 probe CND-10), so the copy succeeds.
                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "future", ModifiedSinceDate = future }, ct);
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "d", UnmodifiedSinceDate = past }, 412, "PreconditionFailed", "if-unmodified-since", ct);
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = bucket, SourceKey = "nope", DestinationBucket = bucket, DestinationKey = "d" }, 404, "NoSuchKey", "missing source", ct);
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = DbTest.NewContainerName(), DestinationKey = "d" }, 404, "NoSuchBucket", "missing destination bucket", ct);
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = DbTest.NewContainerName(), SourceKey = "src", DestinationBucket = bucket, DestinationKey = "d" }, 404, "NoSuchBucket", "missing source bucket", ct);
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", SourceVersionId = "v1", DestinationBucket = bucket, DestinationKey = "d" }, 404, "NoSuchVersion", "unknown source version", ct);
                    CopyObjectRequest badTtl = new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "d", MetadataDirective = S3MetadataDirective.REPLACE };
                    badTtl.Metadata.Add("pepperx-ttl-seconds", "soon");
                    await ExpectCopyErrorAsync(s3, badTtl, 400, "InvalidArgument", "malformed expiry", ct);
                    Check.False(await ExistsAsync(s3, bucket, "d", ct), "no failed copy wrote the destination");

                    // An unknown directive is refused (raw HTTP; the SDK only sends COPY or REPLACE).
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    using (HttpClient http = new HttpClient())
                    {
                        HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, server.S3ServiceUrl + "/" + bucket + "/d");
                        req.Headers.TryAddWithoutValidation("x-amz-copy-source", "/" + bucket + "/src");
                        req.Headers.TryAddWithoutValidation("x-amz-metadata-directive", "MERGE");
                        req.Content = new ByteArrayContent(Array.Empty<byte>());
                        using (HttpResponseMessage resp = await http.SendAsync(req, ct))
                        {
                            string xml = await resp.Content.ReadAsStringAsync(ct);
                            Check.Equal(400, (int)resp.StatusCode, "unknown directive status");
                            Check.True(xml.Contains("<Code>InvalidArgument</Code>"), "unknown directive code: " + xml);
                        }

                        HttpRequestMessage malformed = new HttpRequestMessage(HttpMethod.Put, server.S3ServiceUrl + "/" + bucket + "/d");
                        malformed.Headers.TryAddWithoutValidation("x-amz-copy-source", "no-key-here");
                        malformed.Content = new ByteArrayContent(Array.Empty<byte>());
                        using (HttpResponseMessage resp = await http.SendAsync(malformed, ct))
                        {
                            string xml = await resp.Content.ReadAsStringAsync(ct);
                            Check.Equal(400, (int)resp.StatusCode, "malformed copy source status");
                            Check.True(xml.Contains("<Code>InvalidArgument</Code>"), "malformed copy source code: " + xml);
                        }
                        using (HttpResponseMessage resp = await http.GetAsync(server.S3ServiceUrl + "/" + bucket + "?list-type=2&max-keys=abc", ct))
                        {
                            string xml = await resp.Content.ReadAsStringAsync(ct);
                            Check.Equal(400, (int)resp.StatusCode, "malformed max-keys status (docs/S3_API.md: malformed request)");
                            Check.True(xml.Contains("<Code>InvalidArgument</Code>"), "malformed max-keys code: " + xml);
                        }
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "CopyObjectRaw", "Raw CopyObject replies 200 with CopyObjectResult XML (ETag and LastModified)", async ct =>
            {
                await WithBucketsAsync(1, async (buckets, s3) =>
                {
                    string bucket = buckets[0];
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "a b", ContentBody = "raw-copy" }, ct);
                    RestTestServer server = await SharedServer.GetAsync(ct);
                    using (HttpClient http = new HttpClient())
                    {
                        HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, server.S3ServiceUrl + "/" + bucket + "/c");
                        req.Headers.TryAddWithoutValidation("x-amz-copy-source", bucket + "/a%20b");
                        req.Content = new ByteArrayContent(Array.Empty<byte>());
                        using (HttpResponseMessage resp = await http.SendAsync(req, ct))
                        {
                            string xml = await resp.Content.ReadAsStringAsync(ct);
                            Check.Equal(200, (int)resp.StatusCode, "copy status: " + xml);
                            Check.True(xml.Contains("<CopyObjectResult"), "CopyObjectResult root");
                            Check.True(xml.Contains(Md5Hex(Encoding.UTF8.GetBytes("raw-copy"))), "ETag in the result");
                            Check.True(xml.Contains("<LastModified>"), "LastModified in the result");
                        }
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "CopyObjectStructured", "CopyObject of a structured value copies it as a structured value (RESP COPY), within and across buckets", async ct =>
            {
                await WithBucketsAsync(2, async (buckets, s3) =>
                {
                    string a = buckets[0];
                    string b = buckets[1];
                    await DataTypeApi.CommandAsync(a, "h", "HSET", new object?[] { "f", "v", "g", "w" }, ct);
                    await DataTypeApi.CommandAsync(a, "h", "EXPIRE", new object?[] { 900 }, ct);
                    await DataTypeApi.CommandAsync(a, "z", "ZADD", new object?[] { 1, "one", 2, "two" }, ct);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = b, Key = "h", ContentBody = "a string to replace" }, ct);
                    string sourceEtag = (await s3.GetObjectMetadataAsync(a, "h", ct)).ETag;

                    foreach (string target in new string[] { a, b })
                    {
                        string label = target == a ? "same bucket" : "cross bucket";
                        string key = target == a ? "h2" : "h";
                        CopyObjectResponse copy = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = a, SourceKey = "h", DestinationBucket = target, DestinationKey = key, ETagToMatch = sourceEtag }, ct);
                        Check.Equal("hash", (await DataTypeApi.ReplyAsync(target, key, "TYPE", Array.Empty<object?>(), ct)).GetString(), label + ": a hash");
                        Check.Equal("w", (await DataTypeApi.ReplyAsync(target, key, "HGET", new object?[] { "g" }, ct)).GetString(), label + ": members");
                        long pttl = (await DataTypeApi.ReplyAsync(target, key, "PTTL", Array.Empty<object?>(), ct)).GetInt64();
                        Check.True(pttl > 0 && pttl <= 900000, label + ": expiry copied (" + pttl + ")");
                        GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(target, key, ct);
                        Check.Equal(head.ETag, copy.ETag, label + ": CopyObjectResult ETag is the envelope ETag HeadObject reports");
                        Check.Equal(sourceEtag, copy.ETag, label + ": same envelope as the source");
                    }

                    // Independent of the source.
                    await DataTypeApi.CommandAsync(a, "h", "HSET", new object?[] { "f", "changed" }, ct);
                    Check.Equal("v", (await DataTypeApi.ReplyAsync(b, "h", "HGET", new object?[] { "f" }, ct)).GetString(), "copy independent");

                    // REPLACE takes the expiry from the request.
                    CopyObjectRequest replace = new CopyObjectRequest { SourceBucket = a, SourceKey = "z", DestinationBucket = b, DestinationKey = "z", MetadataDirective = S3MetadataDirective.REPLACE };
                    replace.Metadata.Add("pepperx-ttl-seconds", "60");
                    await s3.CopyObjectAsync(replace, ct);
                    Check.Equal("zset", (await DataTypeApi.ReplyAsync(b, "z", "TYPE", Array.Empty<object?>(), ct)).GetString(), "a sorted set");
                    long zttl = (await DataTypeApi.ReplyAsync(b, "z", "PTTL", Array.Empty<object?>(), ct)).GetInt64();
                    Check.True(zttl > 0 && zttl <= 60000, "expiry from the request (" + zttl + ")");

                    // A self-copy with REPLACE keeps the value and applies the new expiry.
                    CopyObjectRequest persist = new CopyObjectRequest { SourceBucket = b, SourceKey = "z", DestinationBucket = b, DestinationKey = "z", MetadataDirective = S3MetadataDirective.REPLACE };
                    persist.Metadata.Add("pepperx-no-expiry", "true");
                    await s3.CopyObjectAsync(persist, ct);
                    Check.Equal(-1L, (await DataTypeApi.ReplyAsync(b, "z", "PTTL", Array.Empty<object?>(), ct)).GetInt64(), "expiry cleared in place");
                    Check.Equal(2L, (await DataTypeApi.ReplyAsync(b, "z", "ZCARD", Array.Empty<object?>(), ct)).GetInt64(), "members kept");

                    // Conditions use the envelope ETag; new tags cannot be given to a structured copy.
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = a, SourceKey = "z", DestinationBucket = a, DestinationKey = "z9", ETagToNotMatch = (await s3.GetObjectMetadataAsync(a, "z", ct)).ETag }, 412, "PreconditionFailed", "structured if-none-match", ct);
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = a, SourceKey = "z", DestinationBucket = a, DestinationKey = "z9", TaggingDirective = TaggingDirective.REPLACE, TagSet = new List<Tag> { new Tag { Key = "k", Value = "v" } } }, 501, "NotImplemented", "structured tag replace", ct);

                    // A structured copy into a bucket that does not exist fails as a string copy does.
                    await ExpectCopyErrorAsync(s3, new CopyObjectRequest { SourceBucket = a, SourceKey = "h", DestinationBucket = DbTest.NewContainerName(), DestinationKey = "h" }, 404, "NoSuchBucket", "structured copy to a missing bucket", ct);

                    // Module types copy as RESP COPY copies them.
                    await DataTypeApi.CommandAsync(a, "bf", "BF.ADD", new object?[] { "item" }, ct);
                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = a, SourceKey = "bf", DestinationBucket = a, DestinationKey = "bf2" }, ct);
                    Check.True(await ExistsAsync(s3, a, "bf2", ct), "the Bloom filter was copied");
                    Check.False(await ExistsAsync(s3, a, "z9", ct), "refused copies wrote nothing");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "CopyObjectStructuredTags", "A structured copy keeps the source's tags on both targets", async ct =>
            {
                await WithBucketsAsync(1, async (buckets, s3) =>
                {
                    string bucket = buckets[0];
                    PutObjectRequest put = new PutObjectRequest { BucketName = bucket, Key = "l", ContentBody = "{\"Type\":\"List\",\"Value\":[\"a\",\"b\"]}", ContentType = DataTypeApi.EnvelopeType };
                    put.TagSet = new List<Tag> { new Tag { Key = "team", Value = "red" } };
                    await s3.PutObjectAsync(put, ct);
                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "l", DestinationBucket = bucket, DestinationKey = "l2" }, ct);
                    Check.Equal(2L, (await DataTypeApi.ReplyAsync(bucket, "l2", "LLEN", Array.Empty<object?>(), ct)).GetInt64(), "list copied");
                    GetObjectTaggingResponse tags = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "l2" }, ct);
                    Check.Equal(1, tags.Tagging.Count, "one tag");
                    Check.Equal("red", tags.Tagging[0].Value, "tag copied");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "CopyObjectMultipartSource", "The copy of a multipart-assembled object has the plain MD5 ETag of its bytes, as in Amazon S3", async ct =>
            {
                await WithBucketsAsync(1, async (buckets, s3) =>
                {
                    string bucket = buckets[0];
                    byte[] body = Encoding.UTF8.GetBytes("multipart-source-" + Guid.NewGuid().ToString("N"));
                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp" }, ct);
                    UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(body) }, ct);
                    CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId };
                    complete.AddPartETags(new List<PartETag> { new PartETag(1, part.ETag) });
                    CompleteMultipartUploadResponse completed = await s3.CompleteMultipartUploadAsync(complete, ct);
                    Check.True(completed.ETag.EndsWith("-1\"", StringComparison.Ordinal), "multipart ETag carries the part count: " + completed.ETag);
                    Check.Equal(completed.ETag, (await s3.GetObjectMetadataAsync(bucket, "mp", ct)).ETag, "HeadObject reports the multipart ETag");

                    CopyObjectResponse copy = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "mp", DestinationBucket = bucket, DestinationKey = "single", ETagToMatch = completed.ETag }, ct);
                    string expected = "\"" + Md5Hex(body) + "\"";
                    Check.Equal(expected, copy.ETag, "copy ETag is the MD5 of the bytes");
                    Check.Equal(expected, (await s3.GetObjectMetadataAsync(bucket, "single", ct)).ETag, "HeadObject of the copy");
                }, ct);
            }));

            return cases;
        }

        private static async Task WithBucketsAsync(int count, Func<List<string>, AmazonS3Client, Task> body, CancellationToken ct)
        {
            List<string> buckets = new List<string>();
            try
            {
                for (int i = 0; i < count; i++) buckets.Add(await DataTypeApi.NewContainerAsync(ct));
                using (AmazonS3Client s3 = await NewClientAsync(ct))
                {
                    await body(buckets, s3);
                }
            }
            finally
            {
                foreach (string bucket in buckets) await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None);
            }
        }

        private static async Task ExpectCopyErrorAsync(AmazonS3Client s3, CopyObjectRequest request, int status, string code, string label, CancellationToken ct)
        {
            try
            {
                await s3.CopyObjectAsync(request, ct);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, (int)ex.StatusCode, label + ": status");
                Check.Equal(code, ex.ErrorCode, label + ": error code");
                return;
            }
            throw new InvalidOperationException(label + ": expected " + code + " but the copy succeeded");
        }

        private static async Task<bool> ExistsAsync(AmazonS3Client s3, string bucket, string key, CancellationToken ct)
        {
            try
            {
                await s3.GetObjectMetadataAsync(bucket, key, ct);
                return true;
            }
            catch (AmazonS3Exception ex) when ((int)ex.StatusCode == 404)
            {
                return false;
            }
        }

        private static string Md5Hex(byte[] bytes)
        {
            return Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
        }

        internal static async Task<AmazonS3Client> NewClientAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = server.S3ServiceUrl,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1",
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };
            return new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config);
        }
    }
}
