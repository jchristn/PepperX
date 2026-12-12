namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.S3;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// The header policy on a node (S15 in <c>S3_IMPROVEMENTS_PLAN.md</c>, D3): every row of the plan's table, on every
    /// operation that takes the header in Amazon S3, refused before anything is stored; the headers PepperX can honor
    /// (<c>STANDARD</c>, the node's own owner ID) and the harmless ones accepted; and <c>S3.AttestEncryptionAtRest</c>.
    /// Part of <see cref="S3ProtocolSuite"/>, so it runs in Durable and Memory mode.
    /// </summary>
    public static class S3HeaderPolicyCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string Owner = "pepperx";
        private const string AccessKey = "sse-access";
        private const string SecretKey = "sse-secret";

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
                new TestCaseDescriptor(SuiteId, "HeaderPolicyCore", "S3HeaderPolicy decides every row of the S15 table on the operations that take each header, and leaves other operations and harmless headers alone", _ => CoreAsync()),
                new TestCaseDescriptor(SuiteId, "HeaderPolicyRequests", "Every refused header on PutObject, CopyObject, CreateMultipartUpload, UploadPart, UploadPartCopy, CompleteMultipartUpload, GetObject, HeadObject, and CreateBucket: the S3 error, and nothing stored, staged, or created", ct => RequestsAsync(ct)),
                new TestCaseDescriptor(SuiteId, "HeaderPolicyAttest", "S3.AttestEncryptionAtRest: false by default (AES256 is 501, nothing reports encryption), true from the setting or PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST, and then AES256 is accepted and every object write and read reports it; KMS and SSE-C stay refused", ct => AttestAsync(ct)),
                new TestCaseDescriptor(SuiteId, "HeaderPolicySdk", "AWSSDK.S3 with ServerSideEncryptionMethod, StorageClass, ObjectLockMode, WebsiteRedirectLocation, ExpectedBucketOwner, and ObjectLockEnabledForBucket gets Amazon S3's error codes, unsigned and with S3.AllowAnonymous false", ct => SdkAsync(ct))
            };
        }

        #endregion

        #region Private-Methods

        private static Task CoreAsync()
        {
            Func<string, string?> none = _ => null;
            Check.True(S3HeaderPolicy.Evaluate("PutObject", none, false, Owner) == null, "no header, no refusal");
            Check.True(S3HeaderPolicy.Evaluate(null, Lookup("x-amz-server-side-encryption", "aws:kms"), false, Owner) == null, "no operation, no refusal");

            string[] writes = new string[] { "PutObject", "CopyObject", "CreateMultipartUpload" };
            foreach (string op in writes)
            {
                Expect(op, Lookup("x-amz-server-side-encryption", "aws:kms"), false, 501, "NotImplemented", "x-amz-server-side-encryption");
                Expect(op, Lookup("x-amz-server-side-encryption", "aws:kms:dsse"), true, 501, "NotImplemented", "x-amz-server-side-encryption");
                Expect(op, Lookup("x-amz-server-side-encryption", "AES256"), false, 501, "NotImplemented", "x-amz-server-side-encryption");
                Check.True(S3HeaderPolicy.Evaluate(op, Lookup("x-amz-server-side-encryption", "AES256"), true, Owner) == null, op + ": AES256 accepted when attested");
                Expect(op, Lookup("x-amz-server-side-encryption", "rot13"), true, 400, "InvalidArgument", "x-amz-server-side-encryption");
                Expect(op, Lookup("x-amz-server-side-encryption-aws-kms-key-id", "arn:aws:kms:us-west-1:111122223333:key/x"), true, 501, "NotImplemented", "x-amz-server-side-encryption-aws-kms-key-id");
                Expect(op, Lookup("x-amz-server-side-encryption-context", "e30="), true, 501, "NotImplemented", "x-amz-server-side-encryption-context");
                Expect(op, Lookup("x-amz-server-side-encryption-bucket-key-enabled", "true"), true, 501, "NotImplemented", "x-amz-server-side-encryption-bucket-key-enabled");
                Check.True(S3HeaderPolicy.Evaluate(op, Lookup("x-amz-server-side-encryption-bucket-key-enabled", "false"), false, Owner) == null, op + ": bucket key false is nothing to honor");
                Expect(op, Lookup("x-amz-storage-class", "GLACIER"), true, 400, "InvalidStorageClass", "x-amz-storage-class");
                Expect(op, Lookup("x-amz-storage-class", "standard"), true, 400, "InvalidStorageClass", "x-amz-storage-class");
                Check.True(S3HeaderPolicy.Evaluate(op, Lookup("x-amz-storage-class", "STANDARD"), false, Owner) == null, op + ": STANDARD accepted");
                Expect(op, Lookup("x-amz-object-lock-mode", "GOVERNANCE"), true, 501, "NotImplemented", "x-amz-object-lock-mode");
                Expect(op, Lookup("x-amz-object-lock-retain-until-date", "2099-01-01T00:00:00Z"), true, 501, "NotImplemented", "x-amz-object-lock-retain-until-date");
                Expect(op, Lookup("x-amz-object-lock-legal-hold", "OFF"), true, 501, "NotImplemented", "x-amz-object-lock-legal-hold");
                Expect(op, Lookup("x-amz-website-redirect-location", "/x"), true, 501, "NotImplemented", "x-amz-website-redirect-location");
            }

            string[] sseC = new string[] { "PutObject", "CopyObject", "CreateMultipartUpload", "UploadPart", "UploadPartCopy", "CompleteMultipartUpload", "GetObject", "HeadObject" };
            foreach (string op in sseC)
            {
                Expect(op, Lookup("x-amz-server-side-encryption-customer-algorithm", "AES256"), true, 501, "NotImplemented", "x-amz-server-side-encryption-customer-algorithm");
                Expect(op, Lookup("x-amz-server-side-encryption-customer-key", "AAAA"), true, 501, "NotImplemented", "x-amz-server-side-encryption-customer-key");
                Expect(op, Lookup("x-amz-server-side-encryption-customer-key-md5", "AAAA"), true, 501, "NotImplemented", "x-amz-server-side-encryption-customer-key-md5");
                Check.True(S3HeaderPolicy.ReportsEncryption(op), op + " reports encryption");
            }

            foreach (string op in new string[] { "CopyObject", "UploadPartCopy" })
            {
                Expect(op, Lookup("x-amz-copy-source-server-side-encryption-customer-algorithm", "AES256"), true, 501, "NotImplemented", "x-amz-copy-source-server-side-encryption-customer-algorithm");
                Expect(op, Lookup("x-amz-source-expected-bucket-owner", "111122223333"), true, 403, "AccessDenied", "x-amz-source-expected-bucket-owner");
                Check.True(S3HeaderPolicy.Evaluate(op, Lookup("x-amz-source-expected-bucket-owner", Owner), true, Owner) == null, op + ": the right source owner");
            }

            Expect("CreateBucket", Lookup("x-amz-bucket-object-lock-enabled", "true"), true, 501, "NotImplemented", "x-amz-bucket-object-lock-enabled");
            Expect("CreateBucket", Lookup("x-amz-bucket-object-lock-enabled", "TRUE"), true, 501, "NotImplemented", "x-amz-bucket-object-lock-enabled");
            Check.True(S3HeaderPolicy.Evaluate("CreateBucket", Lookup("x-amz-bucket-object-lock-enabled", "false"), false, Owner) == null, "CreateBucket without object lock");
            Check.True(S3HeaderPolicy.Evaluate("CreateBucket", Lookup("x-amz-expected-bucket-owner", "111122223333"), false, Owner) == null, "CreateBucket takes no expected bucket owner");
            Check.True(S3HeaderPolicy.Evaluate("ListBuckets", Lookup("x-amz-expected-bucket-owner", "111122223333"), false, Owner) == null, "ListBuckets takes no expected bucket owner");

            foreach (string op in new string[] { "GetObject", "HeadObject", "DeleteObject", "ListObjects", "HeadBucket", "DeleteBucket", "PutObjectTagging", "UploadPart", "PutObject" })
            {
                Expect(op, Lookup("x-amz-expected-bucket-owner", "111122223333"), true, 403, "AccessDenied", "x-amz-expected-bucket-owner");
                Check.True(S3HeaderPolicy.Evaluate(op, Lookup("x-amz-expected-bucket-owner", Owner), true, Owner) == null, op + ": the right owner");
                Check.True(S3HeaderPolicy.Evaluate(op, Lookup("x-amz-expected-bucket-owner", "111122223333"), true, null) == null, op + ": no owner ID, no check");
            }

            // Headers on operations that do not take them in Amazon S3, and harmless headers, are not refused.
            Check.True(S3HeaderPolicy.Evaluate("DeleteObject", Lookup("x-amz-server-side-encryption-customer-algorithm", "AES256"), false, Owner) == null, "DeleteObject ignores SSE-C");
            Check.True(S3HeaderPolicy.Evaluate("GetObject", Lookup("x-amz-storage-class", "GLACIER"), false, Owner) == null, "GetObject ignores a storage class");
            Check.True(S3HeaderPolicy.Evaluate("UploadPart", Lookup("x-amz-server-side-encryption", "aws:kms"), false, Owner) == null, "UploadPart takes no x-amz-server-side-encryption");
            Check.True(S3HeaderPolicy.Evaluate("PutObject", Lookup("x-amz-copy-source-server-side-encryption-customer-algorithm", "AES256"), false, Owner) == null, "PutObject has no copy source");
            foreach (string harmless in new string[] { "x-amz-request-payer", "x-amz-sdk-checksum-algorithm", "x-amz-user-agent", "x-amz-security-token", "x-amz-acl", "x-amz-grant-read" })
            {
                Check.True(S3HeaderPolicy.Evaluate("PutObject", Lookup(harmless, "requester"), false, Owner) == null, harmless + " is not decided by S15");
            }

            Check.False(S3HeaderPolicy.ReportsEncryption("ListObjects"), "ListObjects reports no encryption");
            Check.False(S3HeaderPolicy.ReportsEncryption(null), "null reports no encryption");
            return Task.CompletedTask;
        }

        private static async Task RequestsAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string url = server.S3ServiceUrl!;
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    string b = url + "/" + bucket;
                    await SendOkAsync(http, HttpMethod.Put, b + "/source", null, Encoding.UTF8.GetBytes("source"), ct).ConfigureAwait(false);

                    // The three writes: every row, nothing stored.
                    List<S3HeaderPolicyRow> rows = WriteRows();
                    foreach (S3HeaderPolicyRow row in rows)
                    {
                        await ExpectAsync(http, HttpMethod.Put, b + "/put", row.Headers, Encoding.UTF8.GetBytes("x"), row, "PutObject", ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Put, b + "/copy", With(row.Headers, "x-amz-copy-source", "/" + bucket + "/source"), null, row, "CopyObject", ct).ConfigureAwait(false);
                        await ExpectAsync(http, HttpMethod.Post, b + "/mp?uploads", row.Headers, null, row, "CreateMultipartUpload", ct).ConfigureAwait(false);
                    }

                    await ExpectStatusAsync(http, HttpMethod.Head, b + "/put", null, 404, "the refused PutObjects stored nothing", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, HttpMethod.Head, b + "/copy", null, 404, "the refused CopyObjects copied nothing", ct).ConfigureAwait(false);
                    string uploads = await SendOkAsync(http, HttpMethod.Get, b + "?uploads", null, null, ct).ConfigureAwait(false);
                    Check.False(uploads.Contains("<Upload>", StringComparison.Ordinal), "the refused CreateMultipartUploads started nothing: " + uploads);

                    // An existing object is not overwritten by a refused PutObject.
                    await ExpectAsync(http, HttpMethod.Put, b + "/source", Map("x-amz-storage-class", "GLACIER"), Encoding.UTF8.GetBytes("changed"), new S3HeaderPolicyRow(400, "InvalidStorageClass", null), "PutObject over an existing key", ct).ConfigureAwait(false);
                    Check.Equal("source", await SendOkAsync(http, HttpMethod.Get, b + "/source", null, null, ct).ConfigureAwait(false), "the existing object is unchanged");

                    // SSE-C on the reads and on the multipart operations; the copy-source form on the copies.
                    S3HeaderPolicyRow sseC = new S3HeaderPolicyRow(501, "NotImplemented", SseC());
                    await ExpectAsync(http, HttpMethod.Get, b + "/source", sseC.Headers, null, sseC, "GetObject", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, HttpMethod.Head, b + "/source", sseC.Headers, 501, "HeadObject with SSE-C is 501", ct).ConfigureAwait(false);

                    string init = await SendOkAsync(http, HttpMethod.Post, b + "/mp?uploads", null, null, ct).ConfigureAwait(false);
                    string uploadId = Between(init, "<UploadId>", "</UploadId>");
                    await ExpectAsync(http, HttpMethod.Put, b + "/mp?partNumber=1&uploadId=" + uploadId, sseC.Headers, Encoding.UTF8.GetBytes("part"), sseC, "UploadPart", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, b + "/mp?partNumber=1&uploadId=" + uploadId, With(sseC.Headers, "x-amz-copy-source", "/" + bucket + "/source"), null, sseC, "UploadPartCopy", ct).ConfigureAwait(false);
                    S3HeaderPolicyRow copySseC = new S3HeaderPolicyRow(501, "NotImplemented", Map("x-amz-copy-source-server-side-encryption-customer-algorithm", "AES256", "x-amz-copy-source", "/" + bucket + "/source"));
                    await ExpectAsync(http, HttpMethod.Put, b + "/mp?partNumber=1&uploadId=" + uploadId, copySseC.Headers, null, copySseC, "UploadPartCopy (copy source SSE-C)", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Put, b + "/copy", copySseC.Headers, null, copySseC, "CopyObject (copy source SSE-C)", ct).ConfigureAwait(false);
                    string parts = await SendOkAsync(http, HttpMethod.Get, b + "/mp?uploadId=" + uploadId, null, null, ct).ConfigureAwait(false);
                    Check.False(parts.Contains("<Part>", StringComparison.Ordinal), "the refused UploadParts staged nothing: " + parts);

                    string etag = await SendEtagAsync(http, b + "/mp?partNumber=1&uploadId=" + uploadId, Encoding.UTF8.GetBytes("part"), ct).ConfigureAwait(false);
                    byte[] complete = Encoding.UTF8.GetBytes("<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>" + etag + "</ETag></Part></CompleteMultipartUpload>");
                    await ExpectAsync(http, HttpMethod.Post, b + "/mp?uploadId=" + uploadId, sseC.Headers, complete, sseC, "CompleteMultipartUpload", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, HttpMethod.Head, b + "/mp", null, 404, "the refused CompleteMultipartUpload completed nothing", ct).ConfigureAwait(false);
                    await SendOkAsync(http, HttpMethod.Post, b + "/mp?uploadId=" + uploadId, null, complete, ct).ConfigureAwait(false);
                    Check.Equal("part", await SendOkAsync(http, HttpMethod.Get, b + "/mp", null, null, ct).ConfigureAwait(false), "the upload completes without the header");

                    // Expected bucket owner: the node's owner ID passes, anything else is 403, on bucket and object operations.
                    S3HeaderPolicyRow wrongOwner = new S3HeaderPolicyRow(403, "AccessDenied", Map("x-amz-expected-bucket-owner", "111122223333"));
                    await ExpectAsync(http, HttpMethod.Get, b + "/source", wrongOwner.Headers, null, wrongOwner, "GetObject", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Get, b, wrongOwner.Headers, null, wrongOwner, "ListObjects", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Delete, b + "/source", wrongOwner.Headers, null, wrongOwner, "DeleteObject", ct).ConfigureAwait(false);
                    await ExpectAsync(http, HttpMethod.Delete, b, wrongOwner.Headers, null, wrongOwner, "DeleteBucket", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, HttpMethod.Head, b, wrongOwner.Headers, 403, "HeadBucket with a wrong owner is 403", ct).ConfigureAwait(false);
                    S3HeaderPolicyRow wrongSource = new S3HeaderPolicyRow(403, "AccessDenied", Map("x-amz-source-expected-bucket-owner", "111122223333", "x-amz-copy-source", "/" + bucket + "/source"));
                    await ExpectAsync(http, HttpMethod.Put, b + "/copy", wrongSource.Headers, null, wrongSource, "CopyObject (source owner)", ct).ConfigureAwait(false);
                    Check.Equal("source", await SendOkAsync(http, HttpMethod.Get, b + "/source", Map("x-amz-expected-bucket-owner", Owner), null, ct).ConfigureAwait(false), "the right owner reads the object");
                    await SendOkAsync(http, HttpMethod.Put, b + "/copy", Map("x-amz-copy-source", "/" + bucket + "/source", "x-amz-expected-bucket-owner", Owner, "x-amz-source-expected-bucket-owner", Owner), null, ct).ConfigureAwait(false);

                    // Accepted: STANDARD, object lock disabled on CreateBucket, and the headers that ask for nothing.
                    await SendOkAsync(http, HttpMethod.Put, b + "/standard", Map("x-amz-storage-class", "STANDARD", "x-amz-request-payer", "requester", "x-amz-user-agent", "test", "x-amz-security-token", "token", "x-amz-server-side-encryption-bucket-key-enabled", "false"), Encoding.UTF8.GetBytes("s"), ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, HttpMethod.Head, b + "/standard", null, 200, "STANDARD is stored", ct).ConfigureAwait(false);

                    string locked = DbTest.NewContainerName();
                    await ExpectAsync(http, HttpMethod.Put, url + "/" + locked, Map("x-amz-bucket-object-lock-enabled", "true"), null, new S3HeaderPolicyRow(501, "NotImplemented", null), "CreateBucket", ct).ConfigureAwait(false);
                    await ExpectStatusAsync(http, HttpMethod.Head, url + "/" + locked, null, 404, "the refused CreateBucket created nothing", ct).ConfigureAwait(false);
                    string unlocked = DbTest.NewContainerName();
                    await SendOkAsync(http, HttpMethod.Put, url + "/" + unlocked, Map("x-amz-bucket-object-lock-enabled", "false"), null, ct).ConfigureAwait(false);
                    await DataTypeApi.DeleteContainerAsync(unlocked, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task AttestAsync(CancellationToken ct)
        {
            Check.False(new S3Settings().AttestEncryptionAtRest, "AttestEncryptionAtRest defaults to false");
            string? before = Environment.GetEnvironmentVariable("PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST");
            try
            {
                Environment.SetEnvironmentVariable("PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST", "true");
                PepperXSettings fromEnvironment = new PepperXSettings();
                SettingsManager.ApplyEnvironmentOverrides(fromEnvironment);
                Check.True(fromEnvironment.S3.AttestEncryptionAtRest, "PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST=true sets it");
                Environment.SetEnvironmentVariable("PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST", "false");
                fromEnvironment.S3.AttestEncryptionAtRest = true;
                SettingsManager.ApplyEnvironmentOverrides(fromEnvironment);
                Check.False(fromEnvironment.S3.AttestEncryptionAtRest, "PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST=false clears it");
            }
            finally
            {
                Environment.SetEnvironmentVariable("PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST", before);
            }

            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AttestEncryptionAtRest = true;
                s.S3.MultipartMinPartBytes = 0;
            }, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                string bucket = DbTest.NewContainerName();
                string b = server.S3ServiceUrl + "/" + bucket;
                await SendOkAsync(http, HttpMethod.Put, b, null, null, ct).ConfigureAwait(false);

                Dictionary<string, string> aes = Map("x-amz-server-side-encryption", "AES256");
                await ExpectReportedAsync(http, HttpMethod.Put, b + "/a", aes, Encoding.UTF8.GetBytes("a"), "PutObject with AES256", ct).ConfigureAwait(false);
                await ExpectReportedAsync(http, HttpMethod.Put, b + "/plain", null, Encoding.UTF8.GetBytes("p"), "PutObject without the header", ct).ConfigureAwait(false);
                await ExpectReportedAsync(http, HttpMethod.Get, b + "/a", null, null, "GetObject", ct).ConfigureAwait(false);
                await ExpectReportedAsync(http, HttpMethod.Head, b + "/plain", null, null, "HeadObject", ct).ConfigureAwait(false);
                await ExpectReportedAsync(http, HttpMethod.Put, b + "/c", With(aes, "x-amz-copy-source", "/" + bucket + "/a"), null, "CopyObject with AES256", ct).ConfigureAwait(false);
                string init = await ExpectReportedAsync(http, HttpMethod.Post, b + "/mp?uploads", aes, null, "CreateMultipartUpload with AES256", ct).ConfigureAwait(false);
                string uploadId = Between(init, "<UploadId>", "</UploadId>");
                await ExpectReportedAsync(http, HttpMethod.Put, b + "/mp?partNumber=1&uploadId=" + uploadId, null, Encoding.UTF8.GetBytes("part"), "UploadPart", ct).ConfigureAwait(false);
                string etag = await SendEtagAsync(http, b + "/mp?partNumber=1&uploadId=" + uploadId, Encoding.UTF8.GetBytes("part"), ct).ConfigureAwait(false);
                byte[] complete = Encoding.UTF8.GetBytes("<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>" + etag + "</ETag></Part></CompleteMultipartUpload>");
                await ExpectReportedAsync(http, HttpMethod.Post, b + "/mp?uploadId=" + uploadId, null, complete, "CompleteMultipartUpload", ct).ConfigureAwait(false);

                using (HttpResponseMessage list = await SendAsync(http, HttpMethod.Get, b, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(null, HeaderOf(list, "x-amz-server-side-encryption"), "ListObjects reports no encryption");
                }

                await ExpectAsync(http, HttpMethod.Put, b + "/kms", Map("x-amz-server-side-encryption", "aws:kms"), Encoding.UTF8.GetBytes("k"), new S3HeaderPolicyRow(501, "NotImplemented", null), "PutObject with aws:kms on an attesting node", ct).ConfigureAwait(false);
                await ExpectAsync(http, HttpMethod.Put, b + "/ssec", SseC(), Encoding.UTF8.GetBytes("k"), new S3HeaderPolicyRow(501, "NotImplemented", null), "PutObject with SSE-C on an attesting node", ct).ConfigureAwait(false);

                using (AmazonS3Client s3 = Client(server.S3ServiceUrl!, "pepperx", "pepperx"))
                {
                    PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "sdk", ContentBody = "sdk", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256 }, ct).ConfigureAwait(false);
                    Check.Equal(ServerSideEncryptionMethod.AES256, put.ServerSideEncryptionMethod, "AWSSDK.S3 PutObject sees AES256");
                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(bucket, "sdk", ct).ConfigureAwait(false);
                    Check.Equal(ServerSideEncryptionMethod.AES256, head.ServerSideEncryptionMethod, "AWSSDK.S3 HeadObject sees AES256");
                }

                foreach (string key in new string[] { "a", "plain", "c", "mp", "sdk" }) await SendAsync(http, HttpMethod.Delete, b + "/" + key, null, null, ct).ConfigureAwait(false);
                await SendAsync(http, HttpMethod.Delete, b, null, null, ct).ConfigureAwait(false);
            }

            // The default node: AES256 is refused and nothing reports encryption.
            RestTestServer shared = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string sharedBucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    string b = shared.S3ServiceUrl + "/" + sharedBucket;
                    await ExpectAsync(http, HttpMethod.Put, b + "/a", Map("x-amz-server-side-encryption", "AES256"), Encoding.UTF8.GetBytes("a"), new S3HeaderPolicyRow(501, "NotImplemented", null), "PutObject with AES256 on a default node", ct).ConfigureAwait(false);
                    using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, b + "/a", null, Encoding.UTF8.GetBytes("a"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)put.StatusCode, "PutObject without the header");
                        Check.Equal(null, HeaderOf(put, "x-amz-server-side-encryption"), "a default node reports no encryption on PutObject");
                    }
                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, b + "/a", null, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(null, HeaderOf(get, "x-amz-server-side-encryption"), "a default node reports no encryption on GetObject");
                    }
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(sharedBucket, CancellationToken.None).ConfigureAwait(false);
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
            }, ct).ConfigureAwait(false))
            {
                await SdkCasesAsync(server.S3ServiceUrl!, AccessKey, SecretKey, ct).ConfigureAwait(false);
            }
        }

        private static async Task SdkCasesAsync(string url, string accessKey, string secretKey, CancellationToken ct)
        {
            using (AmazonS3Client s3 = Client(url, accessKey, secretKey))
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "source", ContentBody = "source", StorageClass = S3StorageClass.Standard, ExpectedBucketOwner = Owner }, ct).ConfigureAwait(false);

                await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AWSKMS }, ct), 501, "NotImplemented", "PutObject aws:kms").ConfigureAwait(false);
                await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256 }, ct), 501, "NotImplemented", "PutObject AES256").ConfigureAwait(false);
                await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", StorageClass = S3StorageClass.Glacier }, ct), 400, "InvalidStorageClass", "PutObject GLACIER").ConfigureAwait(false);
                await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", ObjectLockMode = ObjectLockMode.Compliance, ObjectLockRetainUntilDate = DateTime.UtcNow.AddDays(1) }, ct), 501, "NotImplemented", "PutObject object lock").ConfigureAwait(false);
                await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", ObjectLockLegalHoldStatus = ObjectLockLegalHoldStatus.On }, ct), 501, "NotImplemented", "PutObject legal hold").ConfigureAwait(false);
                await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", WebsiteRedirectLocation = "/elsewhere" }, ct), 501, "NotImplemented", "PutObject website redirect").ConfigureAwait(false);
                await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", ExpectedBucketOwner = "111122223333" }, ct), 403, "AccessDenied", "PutObject expected bucket owner").ConfigureAwait(false);
                await ExpectSdkAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "source", ExpectedBucketOwner = "111122223333" }, ct), 403, "AccessDenied", "GetObject expected bucket owner").ConfigureAwait(false);
                await ExpectSdkAsync(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "source", DestinationBucket = bucket, DestinationKey = "copy", StorageClass = S3StorageClass.DeepArchive }, ct), 400, "InvalidStorageClass", "CopyObject DEEP_ARCHIVE").ConfigureAwait(false);
                await ExpectSdkAsync(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "source", DestinationBucket = bucket, DestinationKey = "copy", ExpectedSourceBucketOwner = "111122223333" }, ct), 403, "AccessDenied", "CopyObject expected source bucket owner").ConfigureAwait(false);
                await ExpectSdkAsync(() => s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AWSKMSDSSE }, ct), 501, "NotImplemented", "CreateMultipartUpload aws:kms:dsse").ConfigureAwait(false);
                string locked = DbTest.NewContainerName();
                await ExpectSdkAsync(() => s3.PutBucketAsync(new PutBucketRequest { BucketName = locked, ObjectLockEnabledForBucket = true }, ct), 501, "NotImplemented", "CreateBucket with object lock").ConfigureAwait(false);

                ListObjectsV2Response listed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, ExpectedBucketOwner = Owner }, ct).ConfigureAwait(false);
                Check.Equal(1, listed.S3Objects?.Count ?? 0, "only the accepted object was stored");
                Check.Equal(S3StorageClass.Standard, listed.S3Objects![0].StorageClass, "listed as STANDARD");
                await s3.DeleteObjectAsync(bucket, "source", ct).ConfigureAwait(false);
                await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
            }
        }

        private static List<S3HeaderPolicyRow> WriteRows()
        {
            return new List<S3HeaderPolicyRow>
            {
                new S3HeaderPolicyRow(501, "NotImplemented", Map("x-amz-server-side-encryption", "aws:kms")),
                new S3HeaderPolicyRow(501, "NotImplemented", Map("x-amz-server-side-encryption", "aws:kms:dsse")),
                new S3HeaderPolicyRow(501, "NotImplemented", Map("x-amz-server-side-encryption", "AES256")),
                new S3HeaderPolicyRow(400, "InvalidArgument", Map("x-amz-server-side-encryption", "rot13")),
                new S3HeaderPolicyRow(501, "NotImplemented", Map("x-amz-server-side-encryption-aws-kms-key-id", "arn:aws:kms:us-west-1:111122223333:key/x")),
                new S3HeaderPolicyRow(501, "NotImplemented", SseC()),
                new S3HeaderPolicyRow(400, "InvalidStorageClass", Map("x-amz-storage-class", "GLACIER")),
                new S3HeaderPolicyRow(400, "InvalidStorageClass", Map("x-amz-storage-class", "REDUCED_REDUNDANCY")),
                new S3HeaderPolicyRow(501, "NotImplemented", Map("x-amz-object-lock-mode", "GOVERNANCE", "x-amz-object-lock-retain-until-date", "2099-01-01T00:00:00Z")),
                new S3HeaderPolicyRow(501, "NotImplemented", Map("x-amz-object-lock-legal-hold", "ON")),
                new S3HeaderPolicyRow(501, "NotImplemented", Map("x-amz-website-redirect-location", "/elsewhere")),
                new S3HeaderPolicyRow(403, "AccessDenied", Map("x-amz-expected-bucket-owner", "111122223333"))
            };
        }

        private static void Expect(string operation, Func<string, string?> header, bool acceptAes256, int status, string code, string name)
        {
            S3HeaderRefusal? refusal = S3HeaderPolicy.Evaluate(operation, header, acceptAes256, Owner);
            Check.True(refusal != null, operation + ": " + name + " is refused");
            Check.Equal(status, refusal!.StatusCode, operation + ": " + name + " status");
            Check.Equal(code, refusal.Code, operation + ": " + name + " code");
            Check.Equal(name, refusal.Header, operation + ": the refusal names " + name);
            Check.True(refusal.Message.Length > 0, operation + ": " + name + " has a message");
        }

        private static Func<string, string?> Lookup(string name, string value)
        {
            return requested => String.Equals(requested, name, StringComparison.OrdinalIgnoreCase) ? value : null;
        }

        private static async Task ExpectAsync(HttpClient http, HttpMethod method, string url, Dictionary<string, string>? headers, byte[]? body, S3HeaderPolicyRow row, string operation, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, headers, body, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                string label = operation + " with " + Describe(headers);
                Check.Equal(row.Status, (int)response.StatusCode, label + ": status: " + text);
                Check.True(text.Contains("<Code>" + row.Code + "</Code>", StringComparison.Ordinal), label + ": code " + row.Code + ": " + text);
            }
        }

        private static async Task ExpectStatusAsync(HttpClient http, HttpMethod method, string url, Dictionary<string, string>? headers, int status, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, headers, null, ct).ConfigureAwait(false))
            {
                Check.Equal(status, (int)response.StatusCode, label);
            }
        }

        private static async Task<string> ExpectReportedAsync(HttpClient http, HttpMethod method, string url, Dictionary<string, string>? headers, byte[]? body, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, headers, body, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(200, (int)response.StatusCode, label + ": status: " + text);
                Check.Equal("AES256", HeaderOf(response, "x-amz-server-side-encryption"), label + " reports AES256");
                return text;
            }
        }

        private static async Task<string> SendOkAsync(HttpClient http, HttpMethod method, string url, Dictionary<string, string>? headers, byte[]? body, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, method, url, headers, body, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                int status = (int)response.StatusCode;
                if (status != 200 && status != 204) throw new InvalidOperationException(method + " " + url + " returned " + status + ": " + text);
                return text;
            }
        }

        private static async Task<string> SendEtagAsync(HttpClient http, string url, byte[] body, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, HttpMethod.Put, url, null, body, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)response.StatusCode, "PUT " + url);
                return response.Headers.ETag?.Tag ?? String.Empty;
            }
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, Dictionary<string, string>? headers, byte[]? body, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (body != null) request.Content = new ByteArrayContent(body);
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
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

        private static async Task ExpectSdkAsync(Func<Task> call, int status, string code, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, (int)ex.StatusCode, label + ": status (" + ex.ErrorCode + ": " + ex.Message + ")");
                Check.Equal(code, ex.ErrorCode, label + ": code");
                return;
            }

            throw new Exception("Assertion failed: " + label + " succeeded");
        }

        private static AmazonS3Client Client(string url, string accessKey, string secretKey)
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
            return new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config);
        }

        private static Dictionary<string, string> Map(params string[] pairs)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) headers[pairs[i]] = pairs[i + 1];
            return headers;
        }

        private static Dictionary<string, string> With(Dictionary<string, string>? headers, string name, string value)
        {
            Dictionary<string, string> copy = headers == null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
            copy[name] = value;
            return copy;
        }

        private static Dictionary<string, string> SseC()
        {
            byte[] key = new byte[32];
            return Map(
                "x-amz-server-side-encryption-customer-algorithm", "AES256",
                "x-amz-server-side-encryption-customer-key", Convert.ToBase64String(key),
                "x-amz-server-side-encryption-customer-key-MD5", Convert.ToBase64String(MD5.HashData(key)));
        }

        private static string Describe(Dictionary<string, string>? headers)
        {
            if (headers == null) return "no headers";
            List<string> parts = new List<string>();
            foreach (KeyValuePair<string, string> header in headers) parts.Add(header.Key + ": " + header.Value);
            return String.Join(", ", parts);
        }

        private static string Between(string text, string start, string end)
        {
            int a = text.IndexOf(start, StringComparison.Ordinal);
            int b = a < 0 ? -1 : text.IndexOf(end, a + start.Length, StringComparison.Ordinal);
            if (a < 0 || b < 0) throw new InvalidOperationException("'" + start + "' not found in " + text);
            return text.Substring(a + start.Length, b - a - start.Length);
        }

        #endregion
    }
}
