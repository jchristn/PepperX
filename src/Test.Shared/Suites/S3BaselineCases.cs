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
    using Test.Shared.ExternalClients;
    using Touchstone.Core;

    /// <summary>
    /// S3_IMPROVEMENTS_PLAN.md S01: the conformance baseline. One case per row of the plan's gap traceability table,
    /// named for the item that changes the behavior (<c>BaselineS03...</c> is flipped by S03). Each case asserts what a
    /// node does today, so it passes on the current build; when an item changes the behavior, its case fails, and the
    /// item rewrites the case to assert the Amazon S3 behavior in its description. A case that cannot run cheaply is
    /// skipped with a reason.
    /// </summary>
    internal static class S3BaselineCases
    {
        #region Private-Members

        private const string Suite = "S3Protocol";
        private const string AccessKey = "baseline-access";
        private const string SecretKey = "baseline-secret-key";
        private const string Region = "us-west-1";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // BaselineS02LargeGetObject is flipped by S02 and lives in S3StreamingGetCases with the other streaming cases.

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS03DeleteMissingKey", "S03 (flipped from the S01 baseline): DeleteObject of a missing key is 204, as in Amazon S3, raw and through AWSSDK.S3, twice in a row; a missing bucket stays 404 NoSuchBucket", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            using (HttpResponseMessage deleted = await SendAsync(http, HttpMethod.Delete, url + "/" + bucket + "/missing", null, null, ct))
                            {
                                Check.Equal(204, (int)deleted.StatusCode, "DeleteObject of a missing key, attempt " + (i + 1));
                            }
                        }
                        await ExpectErrorAsync(http, HttpMethod.Delete, url + "/" + DbTest.NewContainerName() + "/missing", null, null, 404, "NoSuchBucket", "DeleteObject in a missing bucket", ct);
                    }

                    using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                    {
                        DeleteObjectResponse first = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "missing" }, ct);
                        DeleteObjectResponse second = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "missing" }, ct);
                        Check.Equal(204, (int)first.HttpStatusCode, "AWSSDK.S3 sees 204");
                        Check.Equal(204, (int)second.HttpStatusCode, "AWSSDK.S3 sees 204 again");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS12ConditionalReads", "S12 (flipped from the S01 baseline): GetObject and HeadObject answer a matching If-None-Match, If-None-Match: *, and a later If-Modified-Since with 304, and a mismatched If-Match and an earlier If-Unmodified-Since with 412 PreconditionFailed, as Amazon S3 does; a ranged GetObject too", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        string etag = await PutAsync(http, url + "/" + bucket + "/k", "hello", null, ct);
                        List<KeyValuePair<string, Dictionary<string, string>>> conditions = new List<KeyValuePair<string, Dictionary<string, string>>>
                        {
                            new KeyValuePair<string, Dictionary<string, string>>("a matching If-None-Match", Headers("If-None-Match", etag)),
                            new KeyValuePair<string, Dictionary<string, string>>("If-None-Match: *", Headers("If-None-Match", "*")),
                            new KeyValuePair<string, Dictionary<string, string>>("a mismatched If-Match", Headers("If-Match", "\"0123456789abcdef0123456789abcdef\"")),
                            new KeyValuePair<string, Dictionary<string, string>>("If-Modified-Since of now", Headers("If-Modified-Since", DateTime.UtcNow.ToString("R", System.Globalization.CultureInfo.InvariantCulture))),
                            new KeyValuePair<string, Dictionary<string, string>>("If-Unmodified-Since in the past", Headers("If-Unmodified-Since", "Sat, 01 Jan 2000 00:00:00 GMT"))
                        };
                        foreach (KeyValuePair<string, Dictionary<string, string>> condition in conditions)
                        {
                            int expected = condition.Value.ContainsKey("If-Match") || condition.Value.ContainsKey("If-Unmodified-Since") ? 412 : 304;
                            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/" + bucket + "/k", condition.Value, null, ct))
                            {
                                Check.Equal(expected, (int)get.StatusCode, "GetObject with " + condition.Key);
                                string text = await get.Content.ReadAsStringAsync(ct);
                                if (expected == 304) Check.Equal(String.Empty, text, "GetObject with " + condition.Key + " has no body");
                                else Check.True(text.Contains("<Code>PreconditionFailed</Code>", StringComparison.Ordinal), "GetObject with " + condition.Key + " is PreconditionFailed: " + text);
                            }
                            using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/" + bucket + "/k", condition.Value, null, ct))
                            {
                                Check.Equal(expected, (int)head.StatusCode, "HeadObject with " + condition.Key);
                            }
                        }

                        Dictionary<string, string> ranged = Headers("If-None-Match", etag);
                        ranged["Range"] = "bytes=0-1";
                        using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/" + bucket + "/k", ranged, null, ct))
                        {
                            Check.Equal(304, (int)get.StatusCode, "a ranged GetObject with a matching If-None-Match is 304");
                        }
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS13ConditionalWrites", "S13 (was the S01 baseline): If-None-Match: * on an existing key and a stale If-Match are 412 PreconditionFailed and write nothing; If-Match on a missing key is 404 NoSuchKey", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        string first = await PutAsync(http, url + "/" + bucket + "/k", "first", null, ct);
                        await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + bucket + "/k", Headers("If-None-Match", "*"), Encoding.UTF8.GetBytes("second"), 412, "PreconditionFailed", "If-None-Match: * on an existing key", ct);
                        string second = await PutAsync(http, url + "/" + bucket + "/k", "second", Headers("If-Match", first), ct);
                        await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + bucket + "/k", Headers("If-Match", first), Encoding.UTF8.GetBytes("third"), 412, "PreconditionFailed", "a stale If-Match", ct);
                        Check.Equal("second", await GetTextAsync(http, url + "/" + bucket + "/k", ct), "only the matching If-Match wrote");
                        await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + bucket + "/absent", Headers("If-Match", second), Encoding.UTF8.GetBytes("created"), 404, "NoSuchKey", "If-Match on a missing key", ct);
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS08UserMetadata", "S08 (was the S01 baseline): x-amz-meta-* user metadata is stored and HeadObject returns it with the value type metadata", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                    {
                        PutObjectRequest put = new PutObjectRequest { BucketName = bucket, Key = "m", ContentBody = "metadata" };
                        put.Metadata.Add("color", "blue");
                        put.Metadata.Add("mtime", "1700000000");
                        await s3.PutObjectAsync(put, ct);
                        GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(bucket, "m", ct);
                        List<string> keys = head.Metadata.Keys.ToList();
                        keys.Sort(StringComparer.Ordinal);
                        Check.Equal("x-amz-meta-color,x-amz-meta-mtime,x-amz-meta-pepperx-value-type", String.Join(",", keys), "user metadata and the value type metadata are reported");
                        Check.Equal("blue", head.Metadata["color"], "color");
                        Check.Equal("1700000000", head.Metadata["mtime"], "mtime");
                        Check.Equal("String", head.Metadata["pepperx-value-type"], "value type");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS08ContentHeaders", "S08 (was the S01 baseline): Content-Disposition, Content-Encoding, Cache-Control, Content-Language, and Expires are stored and returned, and response-* overrides replace them on one response", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        Dictionary<string, string> headers = new Dictionary<string, string>
                        {
                            { "Content-Type", "text/plain" },
                            { "Content-Disposition", "attachment; filename=\"report.txt\"" },
                            { "Content-Encoding", "identity" },
                            { "Cache-Control", "max-age=60" },
                            { "Content-Language", "en" },
                            { "Expires", "Wed, 01 Jan 2098 00:00:00 GMT" }
                        };
                        await PutAsync(http, url + "/" + bucket + "/h", "headers", headers, ct);
                        using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/" + bucket + "/h", null, null, ct))
                        {
                            Check.Equal(200, (int)head.StatusCode, "HeadObject");
                            foreach (KeyValuePair<string, string> header in headers)
                            {
                                Check.Equal(header.Value, HeaderOf(head, header.Key), header.Key + " is returned");
                            }
                        }

                        string overrides = "?response-content-type=application/x-override&response-content-disposition=inline&response-cache-control=no-cache&response-content-language=fr&response-expires=Thu,%2001%20Jan%202099%2000:00:00%20GMT";
                        using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/" + bucket + "/h" + overrides, null, null, ct))
                        {
                            Check.Equal(200, (int)get.StatusCode, "GetObject with response-* overrides");
                            Check.Equal("application/x-override", HeaderOf(get, "Content-Type"), "response-content-type");
                            Check.Equal("inline", HeaderOf(get, "Content-Disposition"), "response-content-disposition");
                            Check.Equal("no-cache", HeaderOf(get, "Cache-Control"), "response-cache-control");
                            Check.Equal("fr", HeaderOf(get, "Content-Language"), "response-content-language");
                            Check.Equal("Thu, 01 Jan 2099 00:00:00 GMT", HeaderOf(get, "Expires"), "response-expires");
                            Check.Equal("identity", HeaderOf(get, "Content-Encoding"), "the stored Content-Encoding where none is overridden");
                        }
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS09ContentMd5", "S01 baseline, flipped by S09: a Content-MD5 that does not match the body is 400 BadDigest and one that is not base64 of 16 bytes 400 InvalidDigest, as in Amazon S3; nothing is stored, and the right digest is accepted", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        byte[] payload = Encoding.UTF8.GetBytes("payload");
                        string md5Of = Convert.ToBase64String(MD5.HashData(Encoding.UTF8.GetBytes("something else")));
                        await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + bucket + "/wrong", Headers("Content-MD5", md5Of), payload, 400, "BadDigest", "a wrong Content-MD5", ct);
                        await ExpectMissingAsync(await SharedServer.GetAsync(ct), bucket, "wrong", ct);

                        // Malformed: not base64, base64 of the wrong length (15 and 17 bytes), and hexadecimal instead of base64.
                        string[] malformed = new string[]
                        {
                            "not-base64!",
                            Convert.ToBase64String(new byte[15]),
                            Convert.ToBase64String(new byte[17]),
                            Convert.ToHexString(MD5.HashData(payload))
                        };
                        foreach (string value in malformed)
                        {
                            await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + bucket + "/malformed", Headers("Content-MD5", value), payload, 400, "InvalidDigest", "a malformed Content-MD5 '" + value + "'", ct);
                        }

                        await ExpectMissingAsync(await SharedServer.GetAsync(ct), bucket, "malformed", ct);
                        await PutAsync(http, url + "/" + bucket + "/right", "payload", Headers("Content-MD5", Convert.ToBase64String(MD5.HashData(payload))), ct);
                        Check.Equal("payload", await GetTextAsync(http, url + "/" + bucket + "/right", ct), "stored with the right Content-MD5");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS10FlexibleChecksums", "S01 baseline, flipped by S10: a wrong x-amz-checksum-* is 400 BadDigest with Amazon S3's message and stores nothing; a right one is stored and returned by PutObject and, with x-amz-checksum-mode, HeadObject and GetObject (AWSSDK.S3 validates it)", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        Dictionary<string, string> wrong = Headers("x-amz-checksum-crc32", "AAAAAA==");
                        wrong["x-amz-sdk-checksum-algorithm"] = "CRC32";
                        using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/" + bucket + "/c", wrong, Encoding.UTF8.GetBytes("checksum"), ct))
                        {
                            string xml = await put.Content.ReadAsStringAsync(ct);
                            Check.Equal(400, (int)put.StatusCode, "a wrong CRC32 is refused: " + xml);
                            Check.True(xml.Contains("<Code>BadDigest</Code>", StringComparison.Ordinal), "BadDigest: " + xml);
                            Check.True(xml.Contains("The CRC32 you specified did not match the calculated checksum.", StringComparison.Ordinal), "Amazon S3's message: " + xml);
                        }
                        await ExpectMissingAsync(await SharedServer.GetAsync(ct), bucket, "c", ct);

                        string right = PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Crc32, Encoding.UTF8.GetBytes("checksum"));
                        Dictionary<string, string> good = Headers("x-amz-checksum-crc32", right);
                        good["x-amz-sdk-checksum-algorithm"] = "CRC32";
                        using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/" + bucket + "/c", good, Encoding.UTF8.GetBytes("checksum"), ct))
                        {
                            Check.Equal(200, (int)put.StatusCode, "the right CRC32 is accepted");
                            Check.Equal(right, HeaderOf(put, "x-amz-checksum-crc32"), "PutObject returns the checksum");
                            Check.Equal("FULL_OBJECT", HeaderOf(put, "x-amz-checksum-type"), "PutObject returns the type");
                        }
                        using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/" + bucket + "/c", Headers("x-amz-checksum-mode", "ENABLED"), null, ct))
                        {
                            Check.Equal(200, (int)head.StatusCode, "HeadObject with checksum mode");
                            Check.Equal(right, HeaderOf(head, "x-amz-checksum-crc32"), "HeadObject returns the checksum");
                        }
                    }

                    // AWSSDK.S3 at its default checksum settings (WHEN_SUPPORTED) sends the checksum and validates a returned one.
                    using (AmazonS3Client s3 = DefaultChecksumClient((await SharedServer.GetAsync(ct)).S3ServiceUrl!, "pepperx", "pepperx"))
                    {
                        PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "sdk", ContentBody = "sdk default checksum", ChecksumAlgorithm = ChecksumAlgorithm.SHA256 }, ct);
                        string sha = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("sdk default checksum")));
                        Check.Equal(sha, put.ChecksumSHA256, "the SHA256 in the PutObject response");
                        using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "sdk", ChecksumMode = ChecksumMode.ENABLED }, ct))
                        using (StreamReader reader = new StreamReader(get.ResponseStream))
                        {
                            Check.Equal("sdk default checksum", await reader.ReadToEndAsync(ct), "bytes");
                            Check.Equal(sha, get.ChecksumSHA256, "the SHA256 on GetObject");
                        }
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS05UnsignedPayloadTrailer", "S05: STREAMING-UNSIGNED-PAYLOAD-TRAILER (the AWS CLI's s3 cp at its defaults) is stored correctly on an anonymous node and on an authenticated one (S01 found 403 SignatureDoesNotMatch there)", async ct =>
            {
                byte[] data = Encoding.UTF8.GetBytes("unsigned payload with a trailer");
                byte[] body = S3RawSigner.UnsignedTrailerBody(new List<byte[]> { data }, "x-amz-checksum-crc32", PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Crc32, data));
                Dictionary<string, string> extra = new Dictionary<string, string>
                {
                    { "x-amz-decoded-content-length", data.Length.ToString(CultureInfo.InvariantCulture) },
                    { "x-amz-trailer", "x-amz-checksum-crc32" },
                    { "x-amz-sdk-checksum-algorithm", "CRC32" }
                };

                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        Uri target = new Uri(url + "/" + bucket + "/trailer");
                        Dictionary<string, string> headers = S3RawSigner.SignHeaders("PUT", target, "STREAMING-UNSIGNED-PAYLOAD-TRAILER", extra, "pepperx", "pepperx", Region, DateTime.UtcNow);
                        headers["Content-Encoding"] = "aws-chunked";
                        using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, target.ToString(), headers, body, ct))
                        {
                            Check.Equal(200, (int)put.StatusCode, "anonymous node: accepted");
                        }
                        Check.Equal(Encoding.UTF8.GetString(data), await GetTextAsync(http, target.ToString(), ct), "anonymous node: the decoded bytes are stored");
                    }
                }, ct);

                await WithAuthenticatedServerAsync(async (server, http, bucket) =>
                {
                    Uri target = new Uri(server.S3ServiceUrl + "/" + bucket + "/trailer");
                    Dictionary<string, string> headers = S3RawSigner.SignHeaders("PUT", target, "STREAMING-UNSIGNED-PAYLOAD-TRAILER", extra, AccessKey, SecretKey, Region, DateTime.UtcNow);
                    headers["Content-Encoding"] = "aws-chunked";
                    using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, target.ToString(), headers, body, ct))
                    {
                        Check.Equal(200, (int)put.StatusCode, "authenticated node: accepted: " + await put.Content.ReadAsStringAsync(ct));
                    }
                    using (AmazonS3Client s3 = S3UploadModeCases.DefaultClient(server.S3ServiceUrl!, AccessKey, SecretKey))
                    {
                        await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "trailer", data, ct);
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS05ChunkedTransferEncoding", "S05: a PutObject body sent with Transfer-Encoding: chunked (the AWS SDK for JavaScript v3 with a stream Body), plain or aws-chunked inside, is answered and stores exactly the payload, on an anonymous and an authenticated node (S01 found no answer and the HTTP framing stored)", async ct =>
            {
                byte[] data = Encoding.UTF8.GetBytes("hello chunked, " + new string('x', 70000));
                byte[] framed = S3UploadModeCases.Frame(data, 8192, null, "x-amz-checksum-crc32:" + PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Crc32, data) + "\r\n\r\n");
                Dictionary<string, string> extra = new Dictionary<string, string>
                {
                    { "x-amz-decoded-content-length", data.Length.ToString(CultureInfo.InvariantCulture) },
                    { "x-amz-trailer", "x-amz-checksum-crc32" },
                    { "x-amz-sdk-checksum-algorithm", "CRC32" }
                };

                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                    {
                        using (HttpResponseMessage put = await ChunkedPutAsync(http, url + "/" + bucket + "/plain", null, data, ct))
                        {
                            Check.Equal(200, (int)put.StatusCode, "plain chunked PutObject is answered");
                            Check.Equal("\"" + Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant() + "\"", put.Headers.ETag?.Tag, "ETag is the MD5 of the payload");
                        }
                        Check.Equal(Encoding.UTF8.GetString(data), await GetTextAsync(http, url + "/" + bucket + "/plain", ct), "plain chunked: exactly the payload is stored");

                        Dictionary<string, string> headers = new Dictionary<string, string>(extra) { { "x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER" }, { "Content-Encoding", "aws-chunked" } };
                        using (HttpResponseMessage put = await ChunkedPutAsync(http, url + "/" + bucket + "/aws", headers, framed, ct))
                        {
                            Check.Equal(200, (int)put.StatusCode, "aws-chunked inside HTTP chunking is answered");
                        }
                        Check.Equal(Encoding.UTF8.GetString(data), await GetTextAsync(http, url + "/" + bucket + "/aws", ct), "aws-chunked inside HTTP chunking: exactly the payload is stored");

                        using (HttpResponseMessage put = await ChunkedPutAsync(http, url + "/" + bucket + "-missing/plain", null, data, ct))
                        {
                            Check.Equal(404, (int)put.StatusCode, "a chunked PutObject to a missing bucket gets its error (S3Server disposed the connection before sending it)");
                            Check.True((await put.Content.ReadAsStringAsync(ct)).Contains("<Code>NoSuchBucket</Code>", StringComparison.Ordinal), "NoSuchBucket");
                        }

                        byte[] cut = new byte[framed.Length / 2];
                        Array.Copy(framed, cut, cut.Length);
                        using (HttpResponseMessage put = await ChunkedPutAsync(http, url + "/" + bucket + "/cut", headers, cut, ct))
                        {
                            Check.Equal(400, (int)put.StatusCode, "an aws-chunked body cut short inside complete HTTP chunking is refused");
                            Check.True((await put.Content.ReadAsStringAsync(ct)).Contains("<Code>IncompleteBody</Code>", StringComparison.Ordinal), "IncompleteBody");
                        }
                    }
                }, ct);

                await WithAuthenticatedServerAsync(async (server, http, bucket) =>
                {
                    Uri target = new Uri(server.S3ServiceUrl + "/" + bucket + "/signed");
                    Dictionary<string, string> headers = S3RawSigner.SignHeaders("PUT", target, "STREAMING-UNSIGNED-PAYLOAD-TRAILER", extra, AccessKey, SecretKey, Region, DateTime.UtcNow);
                    headers["Content-Encoding"] = "aws-chunked";
                    using (HttpResponseMessage put = await ChunkedPutAsync(http, target.ToString(), headers, framed, ct))
                    {
                        Check.Equal(200, (int)put.StatusCode, "authenticated node: chunked STREAMING-UNSIGNED-PAYLOAD-TRAILER accepted: " + await put.Content.ReadAsStringAsync(ct));
                    }
                    using (AmazonS3Client s3 = S3UploadModeCases.DefaultClient(server.S3ServiceUrl!, AccessKey, SecretKey))
                    {
                        await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "signed", data, ct);
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS04ListBucketsCap", "S04 done (flipped): ListBuckets returns every bucket (1,001 here) without max-buckets, honors max-buckets with a continuation token, and filters by prefix", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, null, ct))
                using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
                {
                    string prefix = "lb" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    for (int start = 0; start < 1001; start += 50)
                    {
                        List<Task> batch = new List<Task>();
                        for (int i = start; i < Math.Min(start + 50, 1001); i++)
                        {
                            batch.Add(PutAsync(http, server.S3ServiceUrl + "/" + prefix + i.ToString("D4", CultureInfo.InvariantCulture), String.Empty, null, ct));
                        }
                        await Task.WhenAll(batch);
                    }

                    string all = await GetTextAsync(http, server.S3ServiceUrl + "/", ct);
                    Check.Equal(1001, Count(all, "<Bucket>"), "ListBuckets returns all 1,001 buckets");
                    Check.False(all.Contains("ContinuationToken", StringComparison.Ordinal), "ListBuckets without max-buckets has no continuation token");

                    string paged = await GetTextAsync(http, server.S3ServiceUrl + "/?max-buckets=5", ct);
                    Check.Equal(5, Count(paged, "<Bucket>"), "max-buckets=5 returns 5 buckets");
                    Check.True(paged.Contains("<ContinuationToken>", StringComparison.Ordinal), "max-buckets=5 has a continuation token");

                    string filtered = await GetTextAsync(http, server.S3ServiceUrl + "/?max-buckets=5&prefix=" + prefix + "0001", ct);
                    Check.Equal(1, Count(filtered, "<Bucket>"), "the prefix matches one bucket");
                    Check.False(filtered.Contains("ContinuationToken", StringComparison.Ordinal), "the prefix page is complete");
                }
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS14PartNumber", "S14 done (flipped): partNumber selects a part on GetObject and HeadObject: 206 with the part, Content-Range, and x-amz-mp-parts-count, partNumber=1 of a single-part object is the whole object, and a part past the last is 416 InvalidPartNumber", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                    {
                        await PutAsync(http, url + "/" + bucket + "/single", "single part", null, ct);
                        using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/" + bucket + "/single?partNumber=2", null, null, ct))
                        {
                            Check.Equal(416, (int)get.StatusCode, "partNumber=2 of a single-part object is 416");
                            Check.True((await get.Content.ReadAsStringAsync(ct)).Contains("<Code>InvalidPartNumber</Code>", StringComparison.Ordinal), "InvalidPartNumber");
                        }
                        using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/" + bucket + "/single?partNumber=1", null, null, ct))
                        {
                            Check.Equal(206, (int)get.StatusCode, "partNumber=1 of a single-part object is 206");
                            Check.Equal("single part", await get.Content.ReadAsStringAsync(ct), "the whole object");
                        }

                        byte[] part1 = RandomNumberGenerator.GetBytes(5 * 1024 * 1024);
                        byte[] part2 = Encoding.UTF8.GetBytes("tail");
                        InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp" }, ct);
                        UploadPartResponse up1 = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(part1) }, ct);
                        UploadPartResponse up2 = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId, PartNumber = 2, InputStream = new MemoryStream(part2) }, ct);
                        CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId };
                        complete.AddPartETags(new List<PartETag> { new PartETag(1, up1.ETag), new PartETag(2, up2.ETag) });
                        await s3.CompleteMultipartUploadAsync(complete, ct);

                        foreach (HttpMethod method in new HttpMethod[] { HttpMethod.Get, HttpMethod.Head })
                        {
                            using (HttpResponseMessage response = await SendAsync(http, method, url + "/" + bucket + "/mp?partNumber=1", null, null, ct))
                            {
                                Check.Equal(206, (int)response.StatusCode, method + " partNumber=1 of a two-part object is 206");
                                Check.Equal((long)part1.Length, response.Content.Headers.ContentLength ?? -1, method + " returns the part's length");
                                Check.Equal("2", HeaderOf(response, "x-amz-mp-parts-count"), method + " has x-amz-mp-parts-count");
                                Check.Equal("bytes 0-" + (part1.Length - 1) + "/" + (part1.Length + part2.Length), HeaderOf(response, "Content-Range"), method + " has the part's Content-Range");
                            }
                        }

                        GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "mp", PartNumber = 2 }, ct);
                        Check.Equal(2, head.PartsCount, "AWSSDK.S3 sees PartsCount");
                        Check.Equal((long)part2.Length, head.ContentLength, "AWSSDK.S3 sees part 2's length");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS15RefusedHeaders", "S15 done (flipped from BaselineS15IgnoredHeaders): SSE, SSE-C, a storage class other than STANDARD, object lock, website redirect, and a wrong expected bucket owner are refused before anything is stored, as D3 asks; STANDARD and the node's own owner ID are accepted", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        List<KeyValuePair<string, Dictionary<string, string>>> writes = new List<KeyValuePair<string, Dictionary<string, string>>>
                        {
                            new KeyValuePair<string, Dictionary<string, string>>("501 NotImplemented sse-kms", Headers("x-amz-server-side-encryption", "aws:kms")),
                            new KeyValuePair<string, Dictionary<string, string>>("501 NotImplemented sse-aes", Headers("x-amz-server-side-encryption", "AES256")),
                            new KeyValuePair<string, Dictionary<string, string>>("501 NotImplemented sse-c", SseC()),
                            new KeyValuePair<string, Dictionary<string, string>>("400 InvalidStorageClass glacier", Headers("x-amz-storage-class", "GLACIER")),
                            new KeyValuePair<string, Dictionary<string, string>>("501 NotImplemented lock", Headers("x-amz-object-lock-mode", "COMPLIANCE", "x-amz-object-lock-retain-until-date", "2098-01-01T00:00:00Z")),
                            new KeyValuePair<string, Dictionary<string, string>>("501 NotImplemented hold", Headers("x-amz-object-lock-legal-hold", "ON")),
                            new KeyValuePair<string, Dictionary<string, string>>("501 NotImplemented redirect", Headers("x-amz-website-redirect-location", "/elsewhere")),
                            new KeyValuePair<string, Dictionary<string, string>>("403 AccessDenied owner", Headers("x-amz-expected-bucket-owner", "111122223333"))
                        };
                        foreach (KeyValuePair<string, Dictionary<string, string>> write in writes)
                        {
                            string[] parts = write.Key.Split(' ');
                            string key = parts[2];
                            await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + bucket + "/" + key, write.Value, Encoding.UTF8.GetBytes(key), Int32.Parse(parts[0], CultureInfo.InvariantCulture), parts[1], "PutObject with " + key + " headers", ct);
                            using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/" + bucket + "/" + key, null, null, ct))
                            {
                                Check.Equal(404, (int)head.StatusCode, key + ": nothing was stored");
                            }
                        }

                        await PutAsync(http, url + "/" + bucket + "/standard", "standard", Headers("x-amz-storage-class", "STANDARD", "x-amz-expected-bucket-owner", "pepperx"), ct);
                        using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/" + bucket + "/standard", Headers("x-amz-expected-bucket-owner", "pepperx"), null, ct))
                        {
                            Check.Equal(200, (int)head.StatusCode, "HeadObject with the node's own owner ID is 200");
                            Check.Equal("STANDARD", HeaderOf(head, "x-amz-storage-class"), "the storage class reported is STANDARD");
                            Check.Equal(null, HeaderOf(head, "x-amz-server-side-encryption"), "no encryption is reported (S3.AttestEncryptionAtRest is false)");
                        }
                        using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/" + bucket + "/standard", Headers("x-amz-expected-bucket-owner", "111122223333"), null, ct))
                        {
                            Check.Equal(403, (int)head.StatusCode, "HeadObject with a wrong expected bucket owner is 403");
                        }
                        await ExpectErrorAsync(http, HttpMethod.Get, url + "/" + bucket + "/standard", SseC(), null, 501, "NotImplemented", "GetObject with SSE-C headers", ct);
                        await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + bucket + "/copy", Headers("x-amz-copy-source", "/" + bucket + "/standard", "x-amz-server-side-encryption", "aws:kms"), null, 501, "NotImplemented", "CopyObject with SSE", ct);
                        await ExpectErrorAsync(http, HttpMethod.Post, url + "/" + bucket + "/mp?uploads", Headers("x-amz-storage-class", "DEEP_ARCHIVE"), null, 400, "InvalidStorageClass", "CreateMultipartUpload with DEEP_ARCHIVE", ct);

                        string locked = DbTest.NewContainerName();
                        await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + locked, Headers("x-amz-bucket-object-lock-enabled", "true"), null, 501, "NotImplemented", "CreateBucket with object lock enabled", ct);
                        using (HttpResponseMessage headBucket = await SendAsync(http, HttpMethod.Head, url + "/" + locked, null, null, ct))
                        {
                            Check.Equal(404, (int)headBucket.StatusCode, "the object-lock bucket was not created");
                        }
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS16AclAndOwnership", "S16 (flipped from the S01 baseline): a non-default x-amz-acl or any x-amz-grant-* on a write is 400 AccessControlListNotSupported and stores nothing; ACL reads return the owner with FULL_CONTROL; ownership controls answer BucketOwnerEnforced, as Amazon S3 answers for a bucket with ACLs disabled", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + bucket + "/public", Headers("x-amz-acl", "public-read"), Encoding.UTF8.GetBytes("x"), 400, "AccessControlListNotSupported", "PutObject public-read", ct);
                        await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + bucket + "/granted", Headers("x-amz-grant-read", "uri=\"http://acs.amazonaws.com/groups/global/AllUsers\""), Encoding.UTF8.GetBytes("x"), 400, "AccessControlListNotSupported", "PutObject x-amz-grant-read", ct);
                        await ExpectErrorAsync(http, HttpMethod.Get, url + "/" + bucket + "/public", null, null, 404, "NoSuchKey", "the refused PutObject stored nothing", ct);
                        await PutAsync(http, url + "/" + bucket + "/private", "x", Headers("x-amz-acl", "private"), ct);
                        await PutAsync(http, url + "/" + bucket + "/owner", "x", Headers("x-amz-acl", "bucket-owner-full-control"), ct);

                        string open = DbTest.NewContainerName();
                        await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + open, Headers("x-amz-acl", "public-read-write"), null, 400, "AccessControlListNotSupported", "CreateBucket public-read-write", ct);
                        using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/" + open, null, null, ct))
                        {
                            Check.Equal(404, (int)head.StatusCode, "the refused CreateBucket created nothing");
                        }

                        string acl = await GetTextAsync(http, url + "/" + bucket + "?acl", ct);
                        Check.True(acl.Contains("<Owner><ID>pepperx</ID>", StringComparison.Ordinal) && acl.Contains("<Permission>FULL_CONTROL</Permission>", StringComparison.Ordinal) && Count(acl, "<Grant>") == 1, "GetBucketAcl: the owner with FULL_CONTROL: " + acl);
                        await PutAsync(http, url + "/" + bucket + "?acl", String.Empty, Headers("x-amz-acl", "private"), ct);
                        string objectAcl = await GetTextAsync(http, url + "/" + bucket + "/private?acl", ct);
                        Check.True(objectAcl.Contains("<Permission>FULL_CONTROL</Permission>", StringComparison.Ordinal), "GetObjectAcl: " + objectAcl);
                        await PutAsync(http, url + "/" + bucket + "/private?acl", String.Empty, Headers("x-amz-acl", "private"), ct);
                        await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + bucket + "/private?acl", Headers("x-amz-acl", "public-read"), null, 400, "AccessControlListNotSupported", "PutObjectAcl public-read", ct);

                        string ownershipRead = await GetTextAsync(http, url + "/" + bucket + "?ownershipControls", ct);
                        Check.True(ownershipRead.Contains("<ObjectOwnership>BucketOwnerEnforced</ObjectOwnership>", StringComparison.Ordinal), "GetBucketOwnershipControls: " + ownershipRead);
                        string ownership = "<OwnershipControls xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Rule><ObjectOwnership>BucketOwnerEnforced</ObjectOwnership></Rule></OwnershipControls>";
                        await PutAsync(http, url + "/" + bucket + "?ownershipControls", ownership, null, ct);
                        await ExpectErrorAsync(http, HttpMethod.Put, url + "/" + bucket + "?ownershipControls", null, Encoding.UTF8.GetBytes(ownership.Replace("BucketOwnerEnforced", "ObjectWriter", StringComparison.Ordinal)), 400, "InvalidRequest", "PutBucketOwnershipControls ObjectWriter", ct);
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineVersioningProbes", "S01 baseline, already implemented (S3_VERSIONING_PLAN.md V6, V7; supersedes S16.4 and S16.5): a never-versioned bucket answers GetBucketVersioning with an empty configuration and lists its objects as version null", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        await PutAsync(http, url + "/" + bucket + "/k", "v", null, ct);
                        string versioning = await GetTextAsync(http, url + "/" + bucket + "?versioning", ct);
                        Check.True(versioning.Contains("<VersioningConfiguration", StringComparison.Ordinal) && !versioning.Contains("<Status>", StringComparison.Ordinal), "an empty VersioningConfiguration: " + versioning);
                        string versions = await GetTextAsync(http, url + "/" + bucket + "?versions", ct);
                        Check.True(versions.Contains("<Key>k</Key><VersionId>null</VersionId><IsLatest>true</IsLatest>", StringComparison.Ordinal), "version null, latest: " + versions);
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS17VirtualHosted", "S17 (flipped from BaselineS17PathStyleOnly): with S3.BaseDomains, a virtual-hosted request (Host: <bucket>.<domain>) addresses the bucket and GET / lists it; without base domains (the default) it is read path-style as before, so the key is taken as the bucket", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    {
                        await PutAsync(http, url + "/" + bucket + "/k", "virtual", null, ct);
                        Dictionary<string, string> host = Headers("Host", bucket + ".s3.pepperx.test");
                        await ExpectErrorAsync(http, HttpMethod.Get, url + "/k", host, null, 404, "NoSuchBucket", "GetObject virtual-hosted", ct);
                        using (HttpResponseMessage list = await SendAsync(http, HttpMethod.Get, url + "/", host, null, ct))
                        {
                            Check.Equal(200, (int)list.StatusCode, "GET / virtual-hosted");
                            Check.True((await list.Content.ReadAsStringAsync(ct)).Contains("<ListAllMyBucketsResult", StringComparison.Ordinal), "GET / virtual-hosted is ListBuckets, not ListObjects");
                        }
                    }
                }, ct);

                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s => s.S3.BaseDomains = new List<string> { "s3.pepperx.test" }, ct))
                using (HttpClient http = new HttpClient())
                {
                    string url = server.S3ServiceUrl!;
                    string bucket = DbTest.NewContainerName();
                    using (HttpResponseMessage created = await SendAsync(http, HttpMethod.Put, url + "/" + bucket, null, null, ct))
                    {
                        Check.Equal(200, (int)created.StatusCode, "CreateBucket path-style");
                    }
                    await PutAsync(http, url + "/" + bucket + "/k", "virtual", null, ct);
                    Dictionary<string, string> host = Headers("Host", bucket + ".s3.pepperx.test");
                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/k", host, null, ct))
                    {
                        Check.Equal(200, (int)get.StatusCode, "GetObject virtual-hosted (S17)");
                        Check.Equal("virtual", await get.Content.ReadAsStringAsync(ct), "GetObject virtual-hosted body");
                    }
                    using (HttpResponseMessage list = await SendAsync(http, HttpMethod.Get, url + "/", host, null, ct))
                    {
                        string body = await list.Content.ReadAsStringAsync(ct);
                        Check.Equal(200, (int)list.StatusCode, "GET / virtual-hosted");
                        Check.True(body.Contains("<ListBucketResult", StringComparison.Ordinal) && body.Contains("<Key>k</Key>", StringComparison.Ordinal), "GET / virtual-hosted is ListObjects of the bucket: " + body);
                    }
                    using (HttpResponseMessage deleted = await SendAsync(http, HttpMethod.Delete, url + "/k", host, null, ct))
                    {
                        Check.Equal(204, (int)deleted.StatusCode, "DeleteObject virtual-hosted");
                    }
                    using (HttpResponseMessage dropped = await SendAsync(http, HttpMethod.Delete, url + "/", host, null, ct))
                    {
                        Check.Equal(204, (int)dropped.StatusCode, "DeleteBucket virtual-hosted");
                    }
                }
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS18Presigned", "S18 (flipped from the S01 baseline): on an authenticated node a SigV4 presigned URL is verified and served, a wrongly signed one is refused with 403 SignatureDoesNotMatch; SigV2 (header and presigned query, D7) is verified and accepted as before", async ct =>
            {
                await WithAuthenticatedServerAsync(async (server, http, bucket) =>
                {
                    string url = server.S3ServiceUrl + "/" + bucket + "/k";
                    await SignedPutAsync(http, new Uri(url), "presigned", ct);

                    using (HttpResponseMessage v4 = await SendAsync(http, HttpMethod.Get, S3RawSigner.PresignV4("GET", new Uri(url), AccessKey, SecretKey, Region, DateTime.UtcNow, 300), null, null, ct))
                    {
                        Check.Equal(200, (int)v4.StatusCode, "a valid SigV4 presigned GET is served (S18)");
                        Check.Equal("presigned", await v4.Content.ReadAsStringAsync(ct), "SigV4 presigned body");
                    }
                    using (HttpResponseMessage v4Wrong = await SendAsync(http, HttpMethod.Get, S3RawSigner.PresignV4("GET", new Uri(url), AccessKey, "wrong-secret", Region, DateTime.UtcNow, 300), null, null, ct))
                    {
                        Check.Equal(403, (int)v4Wrong.StatusCode, "a SigV4 presigned GET with a wrong signature is refused");
                        Check.True((await v4Wrong.Content.ReadAsStringAsync(ct)).Contains("<Code>SignatureDoesNotMatch</Code>", StringComparison.Ordinal), "SignatureDoesNotMatch");
                    }

                    long expires = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 300;
                    using (HttpResponseMessage v2 = await SendAsync(http, HttpMethod.Get, S3RawSigner.PresignV2("GET", new Uri(url), AccessKey, SecretKey, expires), null, null, ct))
                    {
                        Check.Equal(200, (int)v2.StatusCode, "a valid SigV2 presigned GET is served");
                        Check.Equal("presigned", await v2.Content.ReadAsStringAsync(ct), "SigV2 presigned body");
                    }
                    using (HttpResponseMessage tampered = await SendAsync(http, HttpMethod.Get, S3RawSigner.PresignV2("GET", new Uri(url), AccessKey, "wrong-secret", expires), null, null, ct))
                    {
                        Check.Equal(403, (int)tampered.StatusCode, "a SigV2 presigned GET with a wrong signature is refused");
                    }

                    string date = DateTime.UtcNow.ToString("r", CultureInfo.InvariantCulture);
                    Dictionary<string, string> v2Header = Headers("Date", date, "Authorization", S3RawSigner.SignV2Header("GET", new Uri(url).AbsolutePath, date, AccessKey, SecretKey));
                    using (HttpResponseMessage header = await SendAsync(http, HttpMethod.Get, url, v2Header, null, ct))
                    {
                        Check.Equal(200, (int)header.StatusCode, "a SigV2 Authorization header is accepted (D7)");
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS19ChunkSignatures", "S01 baseline, flipped by S19: on an authenticated node chunk signatures are verified, so a streamed upload with a forged chunk signature or altered chunk data is 403 SignatureDoesNotMatch and stores nothing, as Amazon S3 answers", async ct =>
            {
                await WithAuthenticatedServerAsync(async (server, http, bucket) =>
                {
                    List<byte[]> chunks = new List<byte[]> { Encoding.UTF8.GetBytes(new string('a', 64)), Encoding.UTF8.GetBytes(new string('b', 64)), Encoding.UTF8.GetBytes("end") };
                    string expected = new string('a', 64) + new string('b', 64) + "end";

                    // A correct chain, a forged signature on the middle chunk, and the middle chunk's data altered after signing.
                    foreach (string mode in new string[] { "valid", "forged", "altered" })
                    {
                        Uri target = new Uri(server.S3ServiceUrl + "/" + bucket + "/" + mode);
                        DateTime now = DateTime.UtcNow;
                        Dictionary<string, string> extra = new Dictionary<string, string> { { "x-amz-decoded-content-length", expected.Length.ToString(CultureInfo.InvariantCulture) } };
                        Dictionary<string, string> headers = S3RawSigner.SignHeaders("PUT", target, "STREAMING-AWS4-HMAC-SHA256-PAYLOAD", extra, AccessKey, SecretKey, Region, now);
                        headers["Content-Encoding"] = "aws-chunked";
                        byte[] body = S3RawSigner.SignedChunkedBody(chunks, S3RawSigner.SignatureOf(headers["Authorization"]), SecretKey, Region, now, mode == "forged" ? 1 : -1);
                        if (mode == "altered")
                        {
                            string text = Encoding.ASCII.GetString(body).Replace(new string('b', 64), new string('c', 64), StringComparison.Ordinal);
                            body = Encoding.ASCII.GetBytes(text);
                        }

                        using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, target.ToString(), headers, body, ct))
                        {
                            if (mode == "valid")
                            {
                                Check.Equal(200, (int)put.StatusCode, mode + " chunk signatures: accepted");
                            }
                            else
                            {
                                string xml = await put.Content.ReadAsStringAsync(ct);
                                Check.Equal(403, (int)put.StatusCode, mode + " chunk signatures: refused, " + xml);
                                Check.True(xml.Contains("<Code>SignatureDoesNotMatch</Code>", StringComparison.Ordinal), mode + " chunk signatures: SignatureDoesNotMatch");
                            }
                        }

                        if (mode == "valid") Check.Equal(expected, await SignedGetTextAsync(http, target, ct), mode + " chunk signatures: stored");
                        else await ExpectMissingAsync(server, bucket, mode, ct);
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS20PostUpload", "S01 baseline, S20 flips: a browser form upload (POST multipart/form-data to the bucket) is 501 NotImplemented and stores nothing; any other POST body is Amazon S3's 412 PreconditionFailed", async ct =>
            {
                await WithBucketAsync(async (url, bucket) =>
                {
                    using (HttpClient http = new HttpClient())
                    using (MultipartFormDataContent form = new MultipartFormDataContent())
                    {
                        form.Add(new StringContent("form.txt"), "key");
                        form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("form body")), "file", "form.txt");
                        // S3Server 8.2.0 routes the form to Object.Post, which the node does not register until S20.
                        using (HttpResponseMessage post = await http.PostAsync(url + "/" + bucket, form, ct))
                        {
                            Check.Equal(501, (int)post.StatusCode, "POST form upload status");
                            Check.True((await post.Content.ReadAsStringAsync(ct)).Contains("<Code>NotImplemented</Code>", StringComparison.Ordinal), "NotImplemented");
                        }

                        // A POST to the bucket that is not a form is Amazon S3's 412 (recorded by S3Server 8.2.0).
                        using (StringContent text = new StringContent("not a form", Encoding.UTF8, "text/plain"))
                        using (HttpResponseMessage post = await http.PostAsync(url + "/" + bucket, text, ct))
                        {
                            Check.Equal(412, (int)post.StatusCode, "POST text body status");
                            Check.True((await post.Content.ReadAsStringAsync(ct)).Contains("<Code>PreconditionFailed</Code>", StringComparison.Ordinal), "PreconditionFailed");
                        }
                        using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/" + bucket + "/form.txt", null, null, ct))
                        {
                            Check.Equal(404, (int)head.StatusCode, "nothing stored");
                        }
                    }
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "BaselineS29PostmanWording", "S01 baseline, S29: the Postman collection already says a node verifies signatures with S3.AllowAnonymous false (the gap table's wording row is out of date)", _ =>
            {
                string? path = ClientPins.RepositoryPath("postman", "PepperX.postman_collection.json");
                if (path == null) throw new InvalidOperationException("postman/PepperX.postman_collection.json not found");
                string text = File.ReadAllText(path);
                Check.False(text.Contains("accepted rather than verified", StringComparison.OrdinalIgnoreCase), "no 'accepted rather than verified'");
                Check.True(text.Contains("with false it verifies each signature", StringComparison.Ordinal), "the collection says signatures are verified with AllowAnonymous false");
                return Task.CompletedTask;
            }));

            return cases;
        }

        #endregion

        #region Private-Methods

        private static async Task WithBucketAsync(Func<string, string, Task> body, CancellationToken ct)
        {
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                await body(server.S3ServiceUrl!, bucket).ConfigureAwait(false);
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task WithAuthenticatedServerAsync(Func<RestTestServer, HttpClient, string, Task> body, CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
            }, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                string bucket = DbTest.NewContainerName();
                Uri target = new Uri(server.S3ServiceUrl + "/" + bucket);
                Dictionary<string, string> headers = S3RawSigner.SignHeaders("PUT", target, S3RawSigner.EmptySha256, null, AccessKey, SecretKey, Region, DateTime.UtcNow);
                using (HttpResponseMessage made = await SendAsync(http, HttpMethod.Put, target.ToString(), headers, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)made.StatusCode, "signed CreateBucket");
                }
                await body(server, http, bucket).ConfigureAwait(false);
            }
        }

        private static async Task SignedPutAsync(HttpClient http, Uri target, string text, CancellationToken ct)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            Dictionary<string, string> headers = S3RawSigner.SignHeaders("PUT", target, S3RawSigner.Hex(SHA256.HashData(bytes)), null, AccessKey, SecretKey, Region, DateTime.UtcNow);
            using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, target.ToString(), headers, bytes, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)put.StatusCode, "signed PutObject");
            }
        }

        private static async Task<string> SignedGetTextAsync(HttpClient http, Uri target, CancellationToken ct)
        {
            Dictionary<string, string> headers = S3RawSigner.SignHeaders("GET", target, S3RawSigner.EmptySha256, null, AccessKey, SecretKey, Region, DateTime.UtcNow);
            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, target.ToString(), headers, null, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)get.StatusCode, "signed GetObject of " + target.AbsolutePath);
                return await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
        }

        private static async Task<HttpResponseMessage> ChunkedPutAsync(HttpClient http, string url, IDictionary<string, string>? headers, byte[] body, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url))
            {
                // Sent with Transfer-Encoding: chunked and no Content-Length, as the JavaScript SDK sends a stream Body.
                request.Content = new StreamContent(new MemoryStream(body, false));
                request.Headers.TransferEncodingChunked = true;
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers)
                    {
                        if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) request.Headers.Host = header.Value;
                        else if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value)) request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectMissingAsync(RestTestServer server, string bucket, string key, CancellationToken ct)
        {
            using (HttpResponseMessage rest = await server.Client.GetAsync("/v1.0/containers/" + bucket + "/object?key=" + key, ct).ConfigureAwait(false))
            {
                Check.Equal(404, (int)rest.StatusCode, "nothing was stored at " + key);
            }
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, IDictionary<string, string>? headers, byte[]? body, CancellationToken ct)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, url);
            if (body != null) request.Content = new ByteArrayContent(body);
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> header in headers)
                {
                    if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase))
                    {
                        request.Headers.Host = header.Value;
                        continue;
                    }
                    if (request.Headers.TryAddWithoutValidation(header.Key, header.Value)) continue;
                    if (request.Content == null) request.Content = new ByteArrayContent(Array.Empty<byte>());
                    request.Content.Headers.Remove(header.Key);
                    request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }
            try
            {
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
            finally
            {
                request.Dispose();
            }
        }

        private static async Task<string> PutAsync(HttpClient http, string url, string text, IDictionary<string, string>? headers, CancellationToken ct)
        {
            using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url, headers, Encoding.UTF8.GetBytes(text), ct).ConfigureAwait(false))
            {
                if ((int)put.StatusCode != 200) throw new InvalidOperationException("PUT " + url + " returned " + (int)put.StatusCode + ": " + await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                return put.Headers.ETag?.Tag ?? String.Empty;
            }
        }

        private static async Task<string> GetTextAsync(HttpClient http, string url, CancellationToken ct)
        {
            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, null, null, ct).ConfigureAwait(false))
            {
                string text = await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if ((int)get.StatusCode != 200) throw new InvalidOperationException("GET " + url + " returned " + (int)get.StatusCode + ": " + text);
                return text;
            }
        }

        private static async Task ExpectErrorAsync(HttpClient http, HttpMethod method, string url, IDictionary<string, string>? headers, byte[]? body, int status, string code, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, headers, body, ct).ConfigureAwait(false))
            {
                Check.Equal(status, (int)response.StatusCode, label + ": status");
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.True(text.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": code " + code + ", got " + text);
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

        private static Dictionary<string, string> SseC()
        {
            byte[] key = new byte[32];
            return Headers(
                "x-amz-server-side-encryption-customer-algorithm", "AES256",
                "x-amz-server-side-encryption-customer-key", Convert.ToBase64String(key),
                "x-amz-server-side-encryption-customer-key-MD5", Convert.ToBase64String(MD5.HashData(key)));
        }

        private static int Count(string text, string needle)
        {
            int count = 0;
            int at = text.IndexOf(needle, StringComparison.Ordinal);
            while (at >= 0)
            {
                count++;
                at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal);
            }
            return count;
        }

        private static AmazonS3Client DefaultChecksumClient(string url, string accessKey, string secretKey)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = url,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = Region,
                MaxErrorRetry = 0
            };
            return new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config);
        }

        #endregion
    }
}
