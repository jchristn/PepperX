namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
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
    /// S18: presigned URLs on a node with <c>S3.AllowAnonymous</c> false. Signature Version 4 presigned URLs (AWSSDK.S3
    /// <c>GetPreSignedURL</c> for GET, PUT, and HEAD, and URLs signed here for the time rules) and SigV2 query signing are
    /// verified against the static credential; expired, not yet valid, too long, tampered, and wrongly keyed ones are
    /// refused before anything runs.
    /// </summary>
    internal static class S3PresignedUrlCases
    {
        #region Private-Members

        private const string AccessKey = "presign-access";
        private const string SecretKey = "presign-secret-key";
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

            cases.Add(new TestCaseDescriptor("S3Protocol", "PresignedUrls", "With S3.AllowAnonymous false, SigV4 presigned GET, PUT, and HEAD (AWSSDK.S3) and SigV2 query signing work; expired, not yet valid, over 7 days, tampered, wrong secret, and unknown key are refused", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = AccessKey;
                    s.S3.StaticSecretKey = SecretKey;
                }, ct))
                using (HttpClient http = new HttpClient())
                using (AmazonS3Client s3 = Client(server.S3ServiceUrl!, AccessKey, SecretKey))
                {
                    string url = server.S3ServiceUrl!.TrimEnd('/');
                    string bucket = DbTest.NewContainerName();
                    await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "hello.txt", ContentBody = "hello presigned", ContentType = "text/plain" }, ct);

                    // SigV4, AWSSDK.S3 GetPreSignedURL.
                    string get = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = bucket, Key = "hello.txt", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP });
                    Check.True(get.Contains("X-Amz-Signature=", StringComparison.Ordinal), "the SDK presigns with SigV4: " + get);
                    Check.Equal("hello presigned", await ExpectBodyAsync(http, HttpMethod.Get, get, null, 200, "presigned GET", ct), "presigned GET returns the object");

                    string head = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = bucket, Key = "hello.txt", Verb = HttpVerb.HEAD, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP });
                    await ExpectBodyAsync(http, HttpMethod.Head, head, null, 200, "presigned HEAD", ct);

                    string put = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = bucket, Key = "uploaded.bin", Verb = HttpVerb.PUT, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP });
                    byte[] payload = RandomNumberGenerator.GetBytes(64 * 1024 + 3);
                    await ExpectBodyAsync(http, HttpMethod.Put, put, payload, 200, "presigned PUT", ct);
                    using (GetObjectResponse uploaded = await s3.GetObjectAsync(bucket, "uploaded.bin", ct))
                    using (System.IO.MemoryStream buffer = new System.IO.MemoryStream())
                    {
                        await uploaded.ResponseStream.CopyToAsync(buffer, ct);
                        Check.True(buffer.ToArray().AsSpan().SequenceEqual(payload), "the presigned PUT stored the bytes sent");
                    }

                    // A URL is for its own method, key, and query.
                    await ExpectErrorAsync(http, HttpMethod.Delete, get, 403, "SignatureDoesNotMatch", null, "another method", ct);
                    await ExpectErrorAsync(http, HttpMethod.Get, get.Replace("/hello.txt?", "/uploaded.bin?", StringComparison.Ordinal), 403, "SignatureDoesNotMatch", null, "another key", ct);
                    await ExpectErrorAsync(http, HttpMethod.Get, Tamper(get), 403, "SignatureDoesNotMatch", null, "a tampered signature", ct);
                    await ExpectErrorAsync(http, HttpMethod.Get, get + "&versionId=null", 403, "SignatureDoesNotMatch", null, "an added parameter", ct);
                    await ExpectErrorAsync(http, HttpMethod.Get, get.Replace("X-Amz-Algorithm=AWS4-HMAC-SHA256", "X-Amz-Algorithm=AWS4-HMAC-SHA1", StringComparison.Ordinal), 400, "AuthorizationQueryParametersError", null, "another algorithm", ct);

                    using (HttpRequestMessage both = new HttpRequestMessage(HttpMethod.Get, get))
                    {
                        both.Headers.TryAddWithoutValidation("Authorization", "AWS4-HMAC-SHA256 Credential=" + AccessKey + "/20260101/us-west-1/s3/aws4_request, SignedHeaders=host, Signature=00");
                        using (HttpResponseMessage response = await http.SendAsync(both, ct))
                        {
                            string text = await response.Content.ReadAsStringAsync(ct);
                            Check.Equal(400, (int)response.StatusCode, "an Authorization header and presign parameters together: " + text);
                            Check.True(text.Contains("<Code>InvalidArgument</Code>", StringComparison.Ordinal), "InvalidArgument (S01.4 PRE-4): " + text);
                        }
                    }

                    using (AmazonS3Client wrongSecret = Client(url, AccessKey, "not-the-secret"))
                    {
                        string forged = await wrongSecret.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = bucket, Key = "hello.txt", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP });
                        await ExpectErrorAsync(http, HttpMethod.Get, forged, 403, "SignatureDoesNotMatch", null, "signed with another secret", ct);
                    }

                    using (AmazonS3Client wrongKey = Client(url, "someone-else", SecretKey))
                    {
                        string unknown = await wrongKey.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = bucket, Key = "hello.txt", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP });
                        await ExpectErrorAsync(http, HttpMethod.Get, unknown, 403, "AccessDenied", null, "an unknown access key", ct);
                    }

                    // The time rules, with URLs signed here (the SDK will not sign an expired one).
                    DateTime now = DateTime.UtcNow;
                    Check.Equal("hello presigned", await ExpectBodyAsync(http, HttpMethod.Get, PresignV4(url, "GET", bucket, "hello.txt", SecretKey, now.AddMinutes(-10), 3600), null, 200, "signed 10 minutes ago, valid for an hour", ct), "a URL inside its validity works");
                    await ExpectErrorAsync(http, HttpMethod.Get, PresignV4(url, "GET", bucket, "hello.txt", SecretKey, now.AddMinutes(-10), 60), 403, "AccessDenied", "Request has expired", "expired", ct);
                    await ExpectErrorAsync(http, HttpMethod.Get, PresignV4(url, "GET", bucket, "hello.txt", SecretKey, now.AddMinutes(30), 3600), 403, "AccessDenied", "not valid yet", "signed 30 minutes in the future", ct);
                    Check.Equal("hello presigned", await ExpectBodyAsync(http, HttpMethod.Get, PresignV4(url, "GET", bucket, "hello.txt", SecretKey, now.AddMinutes(5), 3600), null, 200, "signed 5 minutes ahead, inside the 15 minute skew", ct), "clock skew is allowed");
                    await ExpectErrorAsync(http, HttpMethod.Get, PresignV4(url, "GET", bucket, "hello.txt", SecretKey, now, SigV4Presign.MaxExpirySeconds + 1), 400, "AuthorizationQueryParametersError", null, "X-Amz-Expires over 7 days", ct);
                    Check.Equal("hello presigned", await ExpectBodyAsync(http, HttpMethod.Get, PresignV4(url, "GET", bucket, "hello.txt", SecretKey, now, SigV4Presign.MaxExpirySeconds), null, 200, "X-Amz-Expires of exactly 7 days", ct), "7 days is allowed");

                    // SigV2 query signing (D7: a node accepts SigV2).
                    long future = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
                    Check.Equal("hello presigned", await ExpectBodyAsync(http, HttpMethod.Get, PresignV2(url, bucket, "hello.txt", AccessKey, SecretKey, future), null, 200, "SigV2 presigned GET", ct), "SigV2 presigned GET returns the object");
                    long past = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds();
                    await ExpectErrorAsync(http, HttpMethod.Get, PresignV2(url, bucket, "hello.txt", AccessKey, SecretKey, past), 403, "AccessDenied", null, "SigV2 expired", ct);
                    await ExpectErrorAsync(http, HttpMethod.Get, PresignV2(url, bucket, "hello.txt", AccessKey, "not-the-secret", future), 403, "SignatureDoesNotMatch", null, "SigV2 signed with another secret", ct);
                    await ExpectErrorAsync(http, HttpMethod.Get, PresignV2(url, bucket, "hello.txt", "someone-else", SecretKey, future), 403, "AccessDenied", null, "SigV2 unknown access key", ct);

                    // A SigV2 URL with a response-* override (boto3's default presign for a custom endpoint, S08): the
                    // override's decoded value is what is signed.
                    string disposition = "attachment; filename=\"q4.csv\"";
                    using (HttpResponseMessage overridden = await http.GetAsync(PresignV2(url, bucket, "hello.txt", AccessKey, SecretKey, future, disposition), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)overridden.StatusCode, "SigV2 presigned GET with response-content-disposition: " + await overridden.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                        Check.Equal(disposition, overridden.Content.Headers.ContentDisposition?.ToString(), "the override applies");
                    }

                    await ExpectErrorAsync(http, HttpMethod.Get, PresignV2(url, bucket, "hello.txt", AccessKey, SecretKey, future, disposition).Replace("q4.csv", "q5.csv", StringComparison.Ordinal), 403, "SignatureDoesNotMatch", null, "SigV2 with a changed response-content-disposition", ct);

                    // An unsigned request is still refused, and a refused presigned PUT stores nothing.
                    await ExpectErrorAsync(http, HttpMethod.Get, url + "/" + bucket + "/hello.txt", 403, "AccessDenied", null, "unsigned GET", ct);
                    string expiredPut = PresignV4(url, "PUT", bucket, "never.bin", SecretKey, now.AddMinutes(-10), 60);
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, expiredPut))
                    {
                        request.Content = new ByteArrayContent(payload);
                        using (HttpResponseMessage response = await http.SendAsync(request, ct))
                        {
                            Check.Equal(403, (int)response.StatusCode, "expired presigned PUT");
                        }
                    }

                    try
                    {
                        await s3.GetObjectMetadataAsync(bucket, "never.bin", ct);
                        throw new InvalidOperationException("the refused presigned PUT stored an object");
                    }
                    catch (AmazonS3Exception ex)
                    {
                        Check.Equal(404, (int)ex.StatusCode, "nothing stored by the refused PUT");
                    }

                    foreach (string key in new string[] { "hello.txt", "uploaded.bin" })
                    {
                        await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = key }, ct);
                    }

                    await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
                }
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "PresignedUrlsAwsAnswers", "S01.4 probes PRE-1 to PRE-6: a credential scope for another service or date is 400 AuthorizationQueryParametersError with Amazon S3's message, X-Amz-Expires=0 and an expired SigV2 URL are 403 AccessDenied 'Request has expired', and a SigV4 or SigV2 presigned URL with an Authorization header is 400 InvalidArgument", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = AccessKey;
                    s.S3.StaticSecretKey = SecretKey;
                }, ct))
                using (HttpClient http = new HttpClient())
                using (AmazonS3Client s3 = Client(server.S3ServiceUrl!, AccessKey, SecretKey))
                {
                    string url = server.S3ServiceUrl!.TrimEnd('/');
                    string bucket = DbTest.NewContainerName();
                    await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "aws answers" }, ct);
                    DateTime now = DateTime.UtcNow;
                    string today = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                    string yesterday = now.AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture);

                    await ExpectErrorAsync(http, HttpMethod.Get, PresignV4(url, "GET", bucket, "k", SecretKey, now, 300, "ec2"), 400, "AuthorizationQueryParametersError",
                        "Error parsing the X-Amz-Credential parameter; incorrect service \"ec2\". This endpoint belongs to \"s3\".", "PRE-1 scope for another service", ct);
                    await ExpectErrorAsync(http, HttpMethod.Get, PresignV4(url, "GET", bucket, "k", SecretKey, now, 300, "s3", yesterday), 400, "AuthorizationQueryParametersError",
                        "Invalid credential date \"" + yesterday + "\". This date is not the same as X-Amz-Date: \"" + today + "\".", "PRE-2 scope date before X-Amz-Date", ct);
                    await ExpectErrorAsync(http, HttpMethod.Get, PresignV4(url, "GET", bucket, "k", SecretKey, now, 0), 403, "AccessDenied", "<Message>Request has expired</Message>", "PRE-3 X-Amz-Expires=0", ct);

                    string v4 = PresignV4(url, "GET", bucket, "k", SecretKey, now, 300);
                    string v2 = PresignV2(url, bucket, "k", AccessKey, SecretKey, DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds());
                    foreach (KeyValuePair<string, string> presigned in new[] { new KeyValuePair<string, string>("PRE-4 SigV4", v4), new KeyValuePair<string, string>("PRE-5 SigV2", v2) })
                    {
                        using (HttpRequestMessage both = new HttpRequestMessage(HttpMethod.Get, presigned.Value))
                        {
                            both.Headers.TryAddWithoutValidation("Authorization", "AWS4-HMAC-SHA256 Credential=" + AccessKey + "/" + today + "/us-west-1/s3/aws4_request, SignedHeaders=host, Signature=00");
                            using (HttpResponseMessage response = await http.SendAsync(both, ct))
                            {
                                string text = await response.Content.ReadAsStringAsync(ct);
                                Check.Equal(400, (int)response.StatusCode, presigned.Key + " with an Authorization header: " + text);
                                Check.True(text.Contains("<Code>InvalidArgument</Code>", StringComparison.Ordinal), presigned.Key + ": InvalidArgument: " + text);
                                Check.True(text.Contains("<Message>" + SigV4Presign.MixedAuthenticationMessage + "</Message>", StringComparison.Ordinal), presigned.Key + ": Amazon S3's message: " + text);
                            }
                        }
                    }

                    long past = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds();
                    await ExpectErrorAsync(http, HttpMethod.Get, PresignV2(url, bucket, "k", AccessKey, SecretKey, past), 403, "AccessDenied", "<Message>Request has expired</Message>", "PRE-6 SigV2 expired", ct);

                    // Valid URLs still work.
                    Check.Equal("aws answers", await ExpectBodyAsync(http, HttpMethod.Get, v4, null, 200, "SigV4 presigned GET", ct), "SigV4 still works");
                    Check.Equal("aws answers", await ExpectBodyAsync(http, HttpMethod.Get, v2, null, 200, "SigV2 presigned GET", ct), "SigV2 still works");
                    await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "k" }, ct);
                    await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
                }
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "PresignedUrlsAnonymousNode", "With S3.AllowAnonymous true (the default) a presigned URL is accepted without verification, as before", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct);
                string url = server.S3ServiceUrl!.TrimEnd('/');
                string bucket = DbTest.NewContainerName();
                using (HttpClient http = new HttpClient())
                using (AmazonS3Client s3 = Client(url, "anything", "anything"))
                {
                    await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "open" }, ct);
                    Check.Equal("open", await ExpectBodyAsync(http, HttpMethod.Get, PresignV4(url, "GET", bucket, "k", "whatever", DateTime.UtcNow.AddDays(-30), 60), null, 200, "an expired URL on an anonymous node", ct), "nothing is verified");
                    await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "k" }, ct);
                    await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
                }
            }));

            return cases;
        }

        #endregion

        #region Private-Methods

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

        /// <summary>
        /// A SigV4 presigned URL for a path-style object, signed with the shared signer at a chosen time.
        /// </summary>
        private static string PresignV4(string baseUrl, string method, string bucket, string key, string secretKey, DateTime signedUtc, int expiresSeconds, string service = "s3", string? scopeDate = null)
        {
            Uri endpoint = new Uri(baseUrl);
            SigV4Signature sig = new SigV4Signature();
            sig.IsPresigned = true;
            sig.AccessKey = AccessKey;
            sig.SignedUtc = new DateTime(signedUtc.Year, signedUtc.Month, signedUtc.Day, signedUtc.Hour, signedUtc.Minute, signedUtc.Second, DateTimeKind.Utc);
            sig.AmzDate = sig.SignedUtc.ToString(SigV4.DateFormat, CultureInfo.InvariantCulture);
            sig.ScopeDate = scopeDate ?? sig.SignedUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            sig.Region = Region;
            sig.Service = service;
            sig.Terminator = SigV4.Terminator;
            sig.SignedHeaders = new List<string> { "host" };
            sig.ExpiresSeconds = expiresSeconds;
            sig.PayloadHash = SigV4.UnsignedPayload;

            string path = "/" + bucket + "/" + key;
            string query = "X-Amz-Algorithm=" + SigV4.Algorithm
                + "&X-Amz-Credential=" + Uri.EscapeDataString(sig.AccessKey + "/" + sig.Scope)
                + "&X-Amz-Date=" + sig.AmzDate
                + "&X-Amz-Expires=" + expiresSeconds.ToString(CultureInfo.InvariantCulture)
                + "&X-Amz-SignedHeaders=host";
            SigV4Request request = new SigV4Request();
            request.Method = method;
            request.RawPath = path;
            request.RawQuery = query;
            request.Headers = new Dictionary<string, string> { { "host", endpoint.Authority } };
            string signature = SigV4.Compute(request, sig, secretKey);
            return baseUrl + path + "?" + query + "&X-Amz-Signature=" + signature;
        }

        /// <summary>
        /// A SigV2 query-signed URL for a path-style GET, optionally with a <c>response-content-disposition</c> override.
        /// </summary>
        private static string PresignV2(string baseUrl, string bucket, string key, string accessKey, string secretKey, long expires, string? responseContentDisposition = null)
        {
            string path = "/" + bucket + "/" + key;
            string toSign = "GET\n\n\n" + expires.ToString(CultureInfo.InvariantCulture) + "\n" + path
                + (responseContentDisposition != null ? "?response-content-disposition=" + responseContentDisposition : "");
            string signature = Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(toSign)));
            return baseUrl + path + "?" + (responseContentDisposition != null ? "response-content-disposition=" + Uri.EscapeDataString(responseContentDisposition) + "&" : "")
                + "AWSAccessKeyId=" + Uri.EscapeDataString(accessKey) + "&Expires=" + expires.ToString(CultureInfo.InvariantCulture) + "&Signature=" + Uri.EscapeDataString(signature);
        }

        private static string Tamper(string url)
        {
            int at = url.IndexOf("X-Amz-Signature=", StringComparison.Ordinal) + "X-Amz-Signature=".Length;
            char c = url[at] == '0' ? '1' : '0';
            return url.Substring(0, at) + c + url.Substring(at + 1);
        }

        private static async Task<string> ExpectBodyAsync(HttpClient http, HttpMethod method, string url, byte[]? body, int status, string label, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (body != null) request.Content = new ByteArrayContent(body);
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(status, (int)response.StatusCode, label + ": status (" + text + ")");
                    return text;
                }
            }
        }

        private static async Task ExpectErrorAsync(HttpClient http, HttpMethod method, string url, int status, string code, string? message, string label, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, label + ": status (" + text + ")");
                Check.True(text.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": code " + code + ", got " + text);
                if (message != null) Check.True(text.Contains(message, StringComparison.Ordinal), label + ": message contains '" + message + "', got " + text);
            }
        }

        #endregion
    }
}
