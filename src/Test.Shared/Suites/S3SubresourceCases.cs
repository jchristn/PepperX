namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Enums;
    using PepperX.Core.S3;
    using Touchstone.Core;

    /// <summary>
    /// A node answers every S3 subresource PepperX does not implement with <c>501 NotImplemented</c> and changes
    /// nothing, on every method and level, from the allowlist Warden shares (<see cref="S3Operations"/>); a
    /// <c>versionId</c> is accepted on the operations that take one and refused the same way on the others.
    /// </summary>
    internal static class S3SubresourceCases
    {
        #region Private-Members

        private static readonly string[] _Methods = new string[] { "GET", "HEAD", "PUT", "POST", "DELETE" };

        private const string Body = "keep-this-body";

        // The bucket subresources Amazon S3 defines (as S3Server 8.2.0 lists them); a POST to the bucket naming none of
        // them is a browser form upload.
        private static readonly HashSet<string> _AmazonBucketSubresources = new HashSet<string>(StringComparer.Ordinal)
        {
            "accelerate", "acl", "analytics", "cors", "delete", "encryption", "intelligent-tiering", "inventory", "lifecycle",
            "location", "logging", "metadataConfiguration", "metadataTable", "metrics", "notification", "object-lock",
            "ownershipControls", "policy", "policyStatus", "publicAccessBlock", "replication", "requestPayment", "session",
            "tagging", "torrent", "uploads", "versioning", "versions", "website"
        };

        // A well-formed PepperX version ID no object has (S01.4: a malformed one is 400 InvalidArgument).
        private const string UnknownVersion = "0000000000zzzzzzzzzzzzzzzzzzzzzz";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(new TestCaseDescriptor("S3Protocol", "SubresourceAllowlist", "The shared allowlist: supported subresources select their operation, every other one is unsupported", _ =>
            {
                Check.Equal("DeleteBucket", Match("DELETE", S3RequestLevelEnum.Bucket, "").Operation, "plain bucket delete");
                Check.Equal("DeleteBucketTagging", Match("DELETE", S3RequestLevelEnum.Bucket, "tagging").Operation, "bucket tagging delete");
                Check.Equal("ListObjectsV2", Match("GET", S3RequestLevelEnum.Bucket, "list-type=2&prefix=a&x-id=ListObjectsV2").Operation, "ordinary parameters select nothing");
                Check.Equal("UploadPart", Match("PUT", S3RequestLevelEnum.Object, "partNumber=1&uploadId=u").Operation, "upload part");
                Check.Equal("GetObject", Match("GET", S3RequestLevelEnum.Object, "versionId=null").Operation, "versionId=null is the current object");
                Check.Equal("DeleteObject", Match("DELETE", S3RequestLevelEnum.Object, "versionId=null").Operation, "versionId=null delete");
                Check.Equal("GetObject", Match("GET", S3RequestLevelEnum.Object, "versionId=3HL4kqtJlcpXroDTDmJ").Operation, "GetObject takes a version ID");
                Check.Equal("HeadObject", Match("HEAD", S3RequestLevelEnum.Object, "versionId=").Operation, "an empty version ID is the node's to refuse (400)");
                Check.Equal("DeleteObject", Match("DELETE", S3RequestLevelEnum.Object, "versionId=3HL4kqtJlcpXroDTDmJ").Operation, "DeleteObject takes a version ID");
                Check.Equal("GetObjectTagging", Match("GET", S3RequestLevelEnum.Object, "tagging&versionId=v").Operation, "GetObjectTagging takes a version ID");
                Check.Equal("PutObjectTagging", Match("PUT", S3RequestLevelEnum.Object, "tagging&versionId=v").Operation, "PutObjectTagging takes a version ID");
                Check.Equal("DeleteObjectTagging", Match("DELETE", S3RequestLevelEnum.Object, "tagging&VersionId=v").Operation, "DeleteObjectTagging takes a version ID");
                Check.Equal("versionId", Match("PUT", S3RequestLevelEnum.Object, "versionId=v").UnsupportedParameter, "PutObject takes no version ID");
                Check.Equal("versionId", Match("POST", S3RequestLevelEnum.Object, "uploads&versionId=v").UnsupportedParameter, "CreateMultipartUpload takes no version ID");
                Check.Equal("versionId", Match("GET", S3RequestLevelEnum.Object, "uploadId=u&versionId=v").UnsupportedParameter, "ListParts takes no version ID");
                Check.True(S3Operations.TakesVersionId("GetObject") && !S3Operations.TakesVersionId("PutObject") && !S3Operations.TakesVersionId(null), "TakesVersionId");
                Check.Equal("GetBucketVersioning", Match("GET", S3RequestLevelEnum.Bucket, "versioning").Operation, "GetBucketVersioning");
                Check.Equal("PutBucketVersioning", Match("PUT", S3RequestLevelEnum.Bucket, "versioning").Operation, "PutBucketVersioning");
                Check.Equal("ListObjectVersions", Match("GET", S3RequestLevelEnum.Bucket, "versions&prefix=a&key-marker=k&version-id-marker=v").Operation, "ListObjectVersions");
                Check.Equal("GetBucketLifecycleConfiguration", Match("GET", S3RequestLevelEnum.Bucket, "lifecycle").Operation, "GetBucketLifecycleConfiguration");
                Check.Equal("PutBucketLifecycleConfiguration", Match("PUT", S3RequestLevelEnum.Bucket, "lifecycle").Operation, "PutBucketLifecycleConfiguration");
                Check.Equal("DeleteBucketLifecycle", Match("DELETE", S3RequestLevelEnum.Bucket, "lifecycle").Operation, "DeleteBucketLifecycle");
                Check.Equal("versions", Match("DELETE", S3RequestLevelEnum.Bucket, "versions").UnsupportedParameter, "DELETE ?versions is unsupported");
                Check.Equal("versioning", Match("DELETE", S3RequestLevelEnum.Bucket, "versioning").UnsupportedParameter, "DELETE ?versioning is unsupported");
                Check.Equal("lifecycle", Match("POST", S3RequestLevelEnum.Bucket, "lifecycle").UnsupportedParameter, "POST ?lifecycle is unsupported");
                Check.Equal("cors", Match("DELETE", S3RequestLevelEnum.Bucket, "cors").UnsupportedParameter, "bucket cors delete");
                Check.Equal("cors", Match("PUT", S3RequestLevelEnum.Bucket, "cors").UnsupportedParameter, "bucket cors put");
                Check.Equal("retention", Match("DELETE", S3RequestLevelEnum.Object, "retention").UnsupportedParameter, "object retention delete");
                Check.Equal("CORS", Match("DELETE", S3RequestLevelEnum.Bucket, "CORS").UnsupportedParameter, "subresources match regardless of case");
                Check.Equal("Tagging", Match("PUT", S3RequestLevelEnum.Object, "Tagging").UnsupportedParameter, "only the exact spelling selects a supported one");
                Check.Equal("uploads", Match("PUT", S3RequestLevelEnum.Object, "tagging&uploads").UnsupportedParameter, "the subresource unsupported on the method is named");
                Check.Equal("tagging", Match("GET", S3RequestLevelEnum.Object, "uploadId=u&tagging").UnsupportedParameter, "two supported subresources together are unsupported");
                Check.Equal("uploadId", Match("PUT", S3RequestLevelEnum.Object, "uploadId=u").UnsupportedParameter, "UploadPart without partNumber");
                Check.Equal("list-type", Match("GET", S3RequestLevelEnum.Bucket, "list-type=3").UnsupportedParameter, "list-type other than 2");
                Check.Equal("cors", Match("GET", S3RequestLevelEnum.Service, "cors").UnsupportedParameter, "service subresource");
                S3OperationMatch none = Match("PATCH", S3RequestLevelEnum.Object, "");
                Check.True(none.Operation == null && !none.IsUnsupportedSubresource, "a method with no operation is not a subresource refusal");

                foreach (string name in new string[] { "cors", "policy", "lifecycle", "encryption", "object-lock", "replication", "acl", "versioning", "versions", "website", "logging", "retention", "legal-hold", "select", "restore" })
                {
                    Check.True(S3Operations.OperationParameters.Contains(name), name + " is an operation parameter");
                }

                foreach (S3RequestLevelEnum level in new S3RequestLevelEnum[] { S3RequestLevelEnum.Service, S3RequestLevelEnum.Bucket, S3RequestLevelEnum.Object })
                {
                    foreach (string method in _Methods)
                    {
                        foreach (string name in S3Operations.OperationParameters)
                        {
                            S3OperationMatch match = Match(method, level, name);
                            if (S3Operations.IsSupported(method, level, name)) continue;
                            Check.True(match.IsUnsupportedSubresource, method + " " + level + " ?" + name + " is unsupported");
                            Check.Equal(name, match.UnsupportedParameter, method + " " + level + " ?" + name + " names the parameter");
                        }
                    }
                }

                return Task.CompletedTask;
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "SubresourceBucketNotImplemented", "Every unsupported bucket subresource on every method answers 501 NotImplemented and changes nothing", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct);
                string empty = await DataTypeApi.NewContainerAsync(ct);
                try
                {
                    using (HttpClient http = new HttpClient())
                    {
                        // The service.
                        foreach (string name in S3Operations.OperationParameters)
                        {
                            await ExpectNotImplementedAsync(http, "GET", server.S3ServiceUrl + "/?" + name, null, "GET /?" + name, ct);
                        }

                        foreach (string method in _Methods)
                        {
                            foreach (string name in S3Operations.OperationParameters)
                            {
                                if (S3Operations.IsSupported(method, S3RequestLevelEnum.Bucket, name)) continue;
                                string label = method + " /{bucket}?" + name;

                                if (method == "PUT")
                                {
                                    // CreateBucket must not run: the bucket stays absent.
                                    string absent = DbTest.NewContainerName();
                                    await ExpectNotImplementedAsync(http, method, server.S3ServiceUrl + "/" + absent + "?" + name, "<x/>", label, ct);
                                    Check.Equal(404, await StatusAsync(http, "HEAD", server.S3ServiceUrl + "/" + absent, ct), label + ": no bucket created");
                                    continue;
                                }

                                if (method == "POST" && !_AmazonBucketSubresources.Contains(name))
                                {
                                    // Not a bucket subresource, so (as on Amazon S3, and in S3Server since 8.2.0) a browser form
                                    // upload, and a body that is not a form is 412 PreconditionFailed before anything runs.
                                    Check.Equal(412, await SendAsync(http, method, server.S3ServiceUrl + "/" + empty + "?" + name, "<x/>", ct), label + ": 412");
                                }
                                else
                                {
                                    await ExpectNotImplementedAsync(http, method, server.S3ServiceUrl + "/" + empty + "?" + name, method == "POST" ? "<x/>" : null, label, ct);
                                }

                                // DeleteBucket must not run on the empty bucket.
                                Check.Equal(200, await StatusAsync(http, "HEAD", server.S3ServiceUrl + "/" + empty, ct), label + ": the bucket still exists");
                            }
                        }

                        await ExpectNotImplementedAsync(http, "GET", server.S3ServiceUrl + "/" + empty + "?list-type=3", null, "list-type=3", ct);
                        await ExpectNotImplementedAsync(http, "DELETE", server.S3ServiceUrl + "/" + empty + "?CORS", null, "DELETE ?CORS", ct);
                        Check.Equal(200, await StatusAsync(http, "HEAD", server.S3ServiceUrl + "/" + empty, ct), "the bucket survives ?CORS");
                    }
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(empty, CancellationToken.None);
                }
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "SubresourceObjectNotImplemented", "Every unsupported object subresource on every method, and a versionId on an operation that takes none, answers 501 and changes nothing; an unknown version is 404 NoSuchVersion", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct);
                string bucket = await DataTypeApi.NewContainerAsync(ct);
                try
                {
                    using (HttpClient http = new HttpClient())
                    {
                        string url = server.S3ServiceUrl + "/" + bucket + "/k";
                        Check.Equal(200, await SendAsync(http, "PUT", url, Body, ct), "object written");

                        foreach (string method in _Methods)
                        {
                            foreach (string name in S3Operations.OperationParameters)
                            {
                                if (S3Operations.IsSupported(method, S3RequestLevelEnum.Object, name)) continue;
                                string label = method + " /{bucket}/{key}?" + name;
                                await ExpectNotImplementedAsync(http, method, url + "?" + name, method == "PUT" || method == "POST" ? "changed" : null, label, ct);
                                await ExpectUnchangedAsync(http, url, label, ct);
                            }

                            string versioned = method + " ?versionId=v1";
                            if (method == "PUT" || method == "POST")
                            {
                                await ExpectNotImplementedAsync(http, method, url + "?versionId=" + UnknownVersion, "changed", versioned, ct);
                            }
                            else if (method == "DELETE")
                            {
                                // DeleteObject of a version the key does not have changes nothing and is 204 (S01.4).
                                Check.Equal(204, await StatusAsync(http, method, url + "?versionId=" + UnknownVersion, ct), versioned + ": 204");
                            }
                            else
                            {
                                // GetObject and HeadObject take a version ID; this bucket has no such version.
                                Check.Equal(404, await StatusAsync(http, method, url + "?versionId=" + UnknownVersion, ct), versioned + ": 404 NoSuchVersion");
                            }
                            await ExpectUnchangedAsync(http, url, versioned, ct);
                        }

                        // A bucket subresource on an object URL is the bucket request, as on Amazon S3 (S3Server 8.2.0 routes
                        // it with a null key): GET /{bucket}/{key}?versioning is GetBucketVersioning, and the object stays.
                        using (HttpResponseMessage versioning = await http.GetAsync(url + "?versioning", ct))
                        {
                            Check.Equal(200, (int)versioning.StatusCode, "GET /{bucket}/{key}?versioning");
                            Check.True((await versioning.Content.ReadAsStringAsync(ct)).Contains("VersioningConfiguration", StringComparison.Ordinal), "GET /{bucket}/{key}?versioning is GetBucketVersioning");
                        }
                        Check.Equal(200, await StatusAsync(http, "GET", url + "?location", ct), "GET /{bucket}/{key}?location is GetBucketLocation");
                        Check.Equal(204, await StatusAsync(http, "DELETE", url + "?lifecycle", ct), "DELETE /{bucket}/{key}?lifecycle is DeleteBucketLifecycle");
                        await ExpectUnchangedAsync(http, url, "bucket subresources on the object URL", ct);
                        Check.Equal("GetBucketVersioning", Match("GET", S3RequestLevelEnum.Object, "versioning").Operation, "the allowlist matches a bucket subresource on an object as the bucket request");
                        Check.Equal("cors", Match("DELETE", S3RequestLevelEnum.Object, "cors").UnsupportedParameter, "an unsupported bucket subresource on an object is still refused");

                        await ExpectNotImplementedAsync(http, "PUT", url + "?uploadId=u", "changed", "UploadPart without partNumber", ct);
                        await ExpectUnchangedAsync(http, url, "UploadPart without partNumber", ct);
                        await ExpectNotImplementedAsync(http, "DELETE", url + "?Retention", null, "DELETE ?Retention", ct);
                        await ExpectUnchangedAsync(http, url, "DELETE ?Retention", ct);

                        // versionId=null names the current object, as in an Amazon S3 bucket that never had versioning.
                        using (HttpResponseMessage get = await http.GetAsync(url + "?versionId=null", ct))
                        {
                            Check.Equal(200, (int)get.StatusCode, "GET versionId=null");
                            Check.Equal(Body, await get.Content.ReadAsStringAsync(ct), "GET versionId=null body");
                        }
                        Check.Equal(200, await StatusAsync(http, "HEAD", url + "?versionId=null", ct), "HEAD versionId=null");
                        Check.Equal(400, await StatusAsync(http, "GET", url + "?versionId=", ct), "an empty versionId is 400 InvalidArgument");
                        using (HttpResponseMessage get = await http.GetAsync(url + "?versionId=" + UnknownVersion, ct))
                        {
                            Check.True((await get.Content.ReadAsStringAsync(ct)).Contains("<Code>NoSuchVersion</Code>", StringComparison.Ordinal), "an unknown version is NoSuchVersion");
                        }
                        using (HttpResponseMessage get = await http.GetAsync(url + "?versionId=3HL4kqtJlcpXroDTDmJ", ct))
                        {
                            Check.Equal(400, (int)get.StatusCode, "a malformed versionId is 400");
                            Check.True((await get.Content.ReadAsStringAsync(ct)).Contains("Invalid version id specified", StringComparison.Ordinal), "a malformed versionId is InvalidArgument");
                        }
                        Check.Equal(204, await StatusAsync(http, "DELETE", url + "?versionId=null", ct), "DELETE versionId=null");
                        Check.Equal(404, await StatusAsync(http, "HEAD", url, ct), "deleted by versionId=null");
                    }
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None);
                }
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "SubresourceSdkRequests", "The AWS SDK's bucket CORS and policy deletes and object retention get NotImplemented; an unknown version is NoSuchVersion on GetObject, a malformed one InvalidArgument, and DeleteObject and DeleteObjects with an unknown one keep the object", async ct =>
            {
                string bucket = await DataTypeApi.NewContainerAsync(ct);
                try
                {
                    using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                    {
                        await ExpectSdkNotImplementedAsync(() => s3.DeleteCORSConfigurationAsync(new DeleteCORSConfigurationRequest { BucketName = bucket }, ct), "DeleteBucketCors");
                        await ExpectSdkNotImplementedAsync(() => s3.DeleteBucketPolicyAsync(new DeleteBucketPolicyRequest { BucketName = bucket }, ct), "DeleteBucketPolicy");
                        await ExpectSdkNotImplementedAsync(() => s3.GetBucketPolicyAsync(new GetBucketPolicyRequest { BucketName = bucket }, ct), "GetBucketPolicy");
                        await ExpectSdkNotImplementedAsync(() => s3.GetBucketEncryptionAsync(new GetBucketEncryptionRequest { BucketName = bucket }, ct), "GetBucketEncryption");
                        await ExpectSdkNotImplementedAsync(() => s3.GetObjectLockConfigurationAsync(new GetObjectLockConfigurationRequest { BucketName = bucket }, ct), "GetObjectLockConfiguration");
                        await ExpectSdkNotImplementedAsync(() => s3.GetBucketReplicationAsync(new GetBucketReplicationRequest { BucketName = bucket }, ct), "GetBucketReplication");
                        Check.True((await s3.ListBucketsAsync(ct)).Buckets.Exists(b => b.BucketName == bucket), "the empty bucket survives");

                        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = Body }, ct);
                        await ExpectSdkErrorAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "k", VersionId = UnknownVersion }, ct), 404, "NoSuchVersion", "GetObject with an unknown version");
                        await ExpectSdkErrorAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "k", VersionId = "3HL4kqtJlcpXroDTDmJ" }, ct), 400, "InvalidArgument", "GetObject with a malformed version");
                        DeleteObjectResponse unknownDelete = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "k", VersionId = UnknownVersion }, ct);
                        Check.Equal(204, (int)unknownDelete.HttpStatusCode, "DeleteObject with an unknown version is 204 (S01.4)");

                        // A version the key does not have is reported deleted, as a missing key is, and removes nothing.
                        DeleteObjectsRequest batch = new DeleteObjectsRequest { BucketName = bucket };
                        batch.AddKey("k", "3HL4kqtJlcpXroDTDmJ");
                        DeleteObjectsResponse batchResult = await s3.DeleteObjectsAsync(batch, ct);
                        Check.Equal(1, batchResult.DeletedObjects.Count, "one entry reported");
                        Check.Equal("3HL4kqtJlcpXroDTDmJ", batchResult.DeletedObjects[0].VersionId, "the entry names the version");

                        using (GetObjectResponse get = await s3.GetObjectAsync(bucket, "k", ct))
                        using (System.IO.StreamReader reader = new System.IO.StreamReader(get.ResponseStream))
                        {
                            Check.Equal(Body, await reader.ReadToEndAsync(ct), "the object survives");
                        }
                    }
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None);
                }
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "GetBucketLocationMissingBucket", "GetBucketLocation answers an existing bucket with the node's region, and a bucket that does not exist with 404 NoSuchBucket naming it, as Amazon S3 does (it answered 200 with the region for any name)", async ct =>
            {
                string bucket = await DataTypeApi.NewContainerAsync(ct);
                try
                {
                    using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                    using (HttpClient http = new HttpClient())
                    {
                        GetBucketLocationResponse location = await s3.GetBucketLocationAsync(new GetBucketLocationRequest { BucketName = bucket }, ct);
                        Check.Equal(200, (int)location.HttpStatusCode, "an existing bucket");
                        string missing = bucket + "-missing";
                        await ExpectSdkErrorAsync(() => s3.GetBucketLocationAsync(new GetBucketLocationRequest { BucketName = missing }, ct), 404, "NoSuchBucket", "GetBucketLocation of a missing bucket");

                        string url = (await SharedServer.GetAsync(ct)).S3ServiceUrl!.TrimEnd('/') + "/" + missing + "?location";
                        using (HttpResponseMessage raw = await http.GetAsync(url, ct))
                        {
                            string xml = await raw.Content.ReadAsStringAsync(ct);
                            Check.Equal(404, (int)raw.StatusCode, "a missing bucket: " + xml);
                            Check.True(xml.Contains("<Code>NoSuchBucket</Code>", StringComparison.Ordinal), "NoSuchBucket: " + xml);
                            Check.True(xml.Contains(missing, StringComparison.Ordinal), "the error names the bucket: " + xml);
                            Check.False(xml.Contains("LocationConstraint", StringComparison.Ordinal), "no LocationConstraint: " + xml);
                        }
                    }
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None);
                }
            }));

            return cases;
        }

        #endregion

        #region Private-Methods

        private static S3OperationMatch Match(string method, S3RequestLevelEnum level, string query)
        {
            return S3Operations.Match(method, level, S3Operations.ParseQuery(query), false);
        }

        private static async Task ExpectNotImplementedAsync(HttpClient http, string method, string url, string? body, string label, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), url))
            {
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/xml");
                using (HttpResponseMessage response = await http.SendAsync(request, ct))
                {
                    Check.Equal(501, (int)response.StatusCode, label + ": status");
                    if (method == "HEAD") return;
                    string text = await response.Content.ReadAsStringAsync(ct);
                    Check.True(text.Contains("<Code>NotImplemented</Code>", StringComparison.Ordinal), label + ": S3 XML NotImplemented body, got " + text);
                }
            }
        }

        private static async Task ExpectUnchangedAsync(HttpClient http, string url, string label, CancellationToken ct)
        {
            using (HttpResponseMessage get = await http.GetAsync(url, ct))
            {
                Check.Equal(200, (int)get.StatusCode, label + ": the object still exists");
                Check.Equal(Body, await get.Content.ReadAsStringAsync(ct), label + ": the object is unchanged");
            }
        }

        private static async Task<int> StatusAsync(HttpClient http, string method, string url, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), url))
            using (HttpResponseMessage response = await http.SendAsync(request, ct))
            {
                return (int)response.StatusCode;
            }
        }

        private static async Task<int> SendAsync(HttpClient http, string method, string url, string body, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), url))
            {
                request.Content = new StringContent(body, Encoding.UTF8, "text/plain");
                using (HttpResponseMessage response = await http.SendAsync(request, ct))
                {
                    return (int)response.StatusCode;
                }
            }
        }

        private static async Task ExpectSdkErrorAsync(Func<Task> call, int status, string code, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, (int)ex.StatusCode, label + ": status");
                Check.Equal(code, ex.ErrorCode, label + ": error code");
                return;
            }

            throw new InvalidOperationException(label + ": expected " + code + " but the request succeeded");
        }

        private static async Task ExpectSdkNotImplementedAsync(Func<Task> call, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(501, (int)ex.StatusCode, label + ": status");
                Check.Equal("NotImplemented", ex.ErrorCode, label + ": error code");
                return;
            }

            throw new InvalidOperationException(label + ": expected NotImplemented but the request succeeded");
        }

        #endregion
    }
}
