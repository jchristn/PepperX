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
    using PepperX.Core.Events;
    using Touchstone.Core;

    /// <summary>
    /// Idempotent <c>DeleteObject</c> on a node (S03 in <c>S3_IMPROVEMENTS_PLAN.md</c>): deleting a key that does not
    /// exist or has expired answers <c>204</c>, as Amazon S3 does, in an unversioned bucket and in one whose versioning is
    /// <c>Enabled</c> or <c>Suspended</c> (where it adds a delete marker); a missing bucket stays
    /// <c>404 NoSuchBucket</c>; and a key that did not exist publishes no <c>Deleted</c> notification. Part of
    /// <see cref="S3ProtocolSuite"/>, so it runs in Durable and Memory mode.
    /// </summary>
    public static class S3DeleteObjectCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";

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
                new TestCaseDescriptor(SuiteId, "DeleteObjectIdempotent", "S03: DeleteObject of a never-written, already deleted, or expired key is 204 with no version or marker header, twice in a row; a missing bucket is 404 NoSuchBucket; only the key that existed publishes Deleted", ct => UnversionedAsync(ct)),
                new TestCaseDescriptor(SuiteId, "DeleteObjectIdempotentVersioned", "S03: DeleteObject of a missing key in a versioned bucket is 204 and adds a delete marker, as in Amazon S3: a new marker each time when Enabled, the one null marker when Suspended", ct => VersionedAsync(ct)),
                new TestCaseDescriptor(SuiteId, "DeleteObjectUnknownVersion", "S01.4: DeleteObject with a well-formed versionId the key does not have (another key's version, a missing key, null with no null version, unversioned or versioned) is 204 echoing the version ID and changes nothing; a malformed versionId is 400 InvalidArgument on DeleteObject, GetObject, and HeadObject, as observed on Amazon S3; GetObject of an unknown well-formed version stays 404 NoSuchVersion", ct => UnknownVersionAsync(ct))
            };
        }

        #endregion

        #region Private-Methods

        private static async Task UnversionedAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string url = server.S3ServiceUrl!;
            string bucket = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (ObjectEventSubscription sub = server.Server.Events!.Subscribe(new ObjectEventFilter { Containers = new List<string> { bucket } }))
                using (HttpClient http = new HttpClient())
                {
                    // A key that was never written.
                    for (int i = 1; i <= 2; i++) await ExpectNoContentAsync(http, url + "/" + bucket + "/never", "never-written key, attempt " + i, ct).ConfigureAwait(false);

                    // An expired key (still unswept or already swept: either way it reads as missing).
                    using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/" + bucket + "/ttl", "short-lived", "x-amz-meta-pepperx-ttl-seconds", "1", ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)put.StatusCode, "PutObject with a 1 second TTL");
                    }
                    await WaitMissingAsync(http, url + "/" + bucket + "/ttl", ct).ConfigureAwait(false);
                    for (int i = 1; i <= 2; i++) await ExpectNoContentAsync(http, url + "/" + bucket + "/ttl", "expired key, attempt " + i, ct).ConfigureAwait(false);

                    // A key that exists: deleted once, then missing.
                    using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/" + bucket + "/real", "here", null, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)put.StatusCode, "PutObject");
                    }
                    for (int i = 1; i <= 2; i++) await ExpectNoContentAsync(http, url + "/" + bucket + "/real", "existing key, attempt " + i, ct).ConfigureAwait(false);

                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/" + bucket + "/real", null, null, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(404, (int)get.StatusCode, "the deleted key reads as missing");
                    }

                    // A missing bucket is still an error.
                    using (HttpResponseMessage noBucket = await SendAsync(http, HttpMethod.Delete, url + "/" + DbTest.NewContainerName() + "/never", null, null, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(404, (int)noBucket.StatusCode, "DeleteObject in a missing bucket: status");
                        string text = await noBucket.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.True(text.Contains("<Code>NoSuchBucket</Code>", StringComparison.Ordinal), "DeleteObject in a missing bucket is NoSuchBucket: " + text);
                    }

                    // Keyspace notifications: only the key that existed was deleted. Read until its Deleted event.
                    List<ObjectEvent> seen = new List<ObjectEvent>();
                    while (true)
                    {
                        ObjectEvent? next = await ExpiryTestHelper.NextAsync(sub, 10000).ConfigureAwait(false);
                        Check.NotNull(next, "events up to the Deleted event of the existing key; saw " + Describe(seen));
                        seen.Add(next!);
                        if (next!.EventType == ObjectEventTypeEnum.Deleted && next.Key == "real") break;
                    }
                    Check.Equal(1, seen.Count(e => e.EventType == ObjectEventTypeEnum.Deleted), "one Deleted event, for the key that existed: " + Describe(seen));
                    Check.False(seen.Any(e => e.Key == "never"), "nothing published for the never-written key: " + Describe(seen));
                    Check.False(seen.Any(e => e.Key == "ttl" && e.EventType == ObjectEventTypeEnum.Deleted), "no Deleted for the expired key: " + Describe(seen));
                }

                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
                {
                    for (int i = 1; i <= 2; i++)
                    {
                        DeleteObjectResponse deleted = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "sdk-missing" }, ct).ConfigureAwait(false);
                        Check.Equal(204, (int)deleted.HttpStatusCode, "AWSSDK.S3 DeleteObject of a missing key, attempt " + i);
                        Check.True(String.IsNullOrEmpty(deleted.DeleteMarker), "AWSSDK.S3: no delete marker in an unversioned bucket");
                        Check.True(String.IsNullOrEmpty(deleted.VersionId), "AWSSDK.S3: no version ID in an unversioned bucket");
                    }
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
            string url = server.S3ServiceUrl!;
            string enabled = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            string suspended = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
                using (HttpClient http = new HttpClient())
                {
                    await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = enabled, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } }, ct).ConfigureAwait(false);
                    await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = suspended, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } }, ct).ConfigureAwait(false);
                    await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = suspended, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Suspended } }, ct).ConfigureAwait(false);

                    // Enabled: every delete of the missing key adds a new marker.
                    List<string> markers = new List<string>();
                    for (int i = 1; i <= 2; i++)
                    {
                        DeleteObjectResponse deleted = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = enabled, Key = "missing" }, ct).ConfigureAwait(false);
                        Check.Equal(204, (int)deleted.HttpStatusCode, "Enabled: DeleteObject of a missing key, attempt " + i);
                        Check.Equal("true", deleted.DeleteMarker, "Enabled: x-amz-delete-marker, attempt " + i);
                        Check.True(!String.IsNullOrEmpty(deleted.VersionId) && deleted.VersionId != "null", "Enabled: the marker's version ID, attempt " + i + ": " + deleted.VersionId);
                        markers.Add(deleted.VersionId);
                    }
                    Check.True(markers[0] != markers[1], "Enabled: two different markers");
                    using (HttpResponseMessage raw = await SendAsync(http, HttpMethod.Delete, url + "/" + enabled + "/raw-missing", null, null, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(204, (int)raw.StatusCode, "Enabled: raw DeleteObject of a missing key");
                        Check.Equal("true", Header(raw, "x-amz-delete-marker"), "Enabled: raw x-amz-delete-marker");
                        Check.True(!String.IsNullOrEmpty(Header(raw, "x-amz-version-id")), "Enabled: raw x-amz-version-id");
                    }
                    ListVersionsResponse enabledVersions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = enabled, Prefix = "missing" }, ct).ConfigureAwait(false);
                    Check.Equal(String.Join(",", markers[1], markers[0]), String.Join(",", enabledVersions.Versions.Select(v => v.VersionId)), "Enabled: both markers listed, newest first");
                    Check.True(enabledVersions.Versions.All(v => v.IsDeleteMarker == true), "Enabled: only delete markers");

                    // Suspended: the delete adds the null marker, and a second one replaces it.
                    for (int i = 1; i <= 2; i++)
                    {
                        DeleteObjectResponse deleted = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = suspended, Key = "missing" }, ct).ConfigureAwait(false);
                        Check.Equal(204, (int)deleted.HttpStatusCode, "Suspended: DeleteObject of a missing key, attempt " + i);
                        Check.Equal("true", deleted.DeleteMarker, "Suspended: x-amz-delete-marker, attempt " + i);
                        Check.Equal("null", deleted.VersionId, "Suspended: the null marker, attempt " + i);
                    }
                    ListVersionsResponse suspendedVersions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = suspended, Prefix = "missing" }, ct).ConfigureAwait(false);
                    Check.Equal(1, suspendedVersions.Versions.Count, "Suspended: one null marker");
                    Check.True(suspendedVersions.Versions[0].IsDeleteMarker == true && suspendedVersions.Versions[0].VersionId == "null", "Suspended: it is the null delete marker");

                    // A missing bucket is still an error.
                    using (HttpResponseMessage noBucket = await SendAsync(http, HttpMethod.Delete, url + "/" + DbTest.NewContainerName() + "/missing?versionId=null", null, null, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(404, (int)noBucket.StatusCode, "DeleteObject with a version ID in a missing bucket is 404");
                        Check.True((await noBucket.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Contains("<Code>NoSuchBucket</Code>", StringComparison.Ordinal), "NoSuchBucket");
                    }
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(enabled, CancellationToken.None).ConfigureAwait(false);
                await DataTypeApi.DeleteContainerAsync(suspended, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task UnknownVersionAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string url = server.S3ServiceUrl!;
            string plain = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            string versioned = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
                using (HttpClient http = new HttpClient())
                {
                    await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = versioned, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } }, ct).ConfigureAwait(false);
                    PutObjectResponse foreign = await s3.PutObjectAsync(new PutObjectRequest { BucketName = versioned, Key = "foreign", ContentBody = "f" }, ct).ConfigureAwait(false);
                    string other = foreign.VersionId;
                    Check.True(PepperX.Core.Helpers.VersionIdGenerator.IsValid(other), "a generated version ID: " + other);
                    PutObjectResponse kept = await s3.PutObjectAsync(new PutObjectRequest { BucketName = versioned, Key = "kept", ContentBody = "k" }, ct).ConfigureAwait(false);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = plain, Key = "kept", ContentBody = "k" }, ct).ConfigureAwait(false);

                    // Unversioned: null of a missing key, and another key's version of an existing one.
                    for (int i = 1; i <= 2; i++)
                    {
                        await ExpectVersionEchoAsync(http, url + "/" + plain + "/missing?versionId=null", "null", "unversioned, missing key, null, attempt " + i, ct).ConfigureAwait(false);
                        await ExpectVersionEchoAsync(http, url + "/" + plain + "/kept?versionId=" + other, other, "unversioned, another key's version, attempt " + i, ct).ConfigureAwait(false);
                    }
                    GetObjectResponse stillThere = await s3.GetObjectAsync(new GetObjectRequest { BucketName = plain, Key = "kept" }, ct).ConfigureAwait(false);
                    Check.Equal(200, (int)stillThere.HttpStatusCode, "unversioned: the object is untouched");
                    stillThere.Dispose();

                    // Versioned: another key's version of an existing key and of a missing one, and null with no null version.
                    for (int i = 1; i <= 2; i++)
                    {
                        await ExpectVersionEchoAsync(http, url + "/" + versioned + "/kept?versionId=" + other, other, "versioned, another key's version, attempt " + i, ct).ConfigureAwait(false);
                        await ExpectVersionEchoAsync(http, url + "/" + versioned + "/missing?versionId=" + other, other, "versioned, missing key, attempt " + i, ct).ConfigureAwait(false);
                        await ExpectVersionEchoAsync(http, url + "/" + versioned + "/kept?versionId=null", "null", "versioned, no null version, attempt " + i, ct).ConfigureAwait(false);
                    }
                    ListVersionsResponse listed = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = versioned }, ct).ConfigureAwait(false);
                    Check.Equal("foreign=" + other + ",kept=" + kept.VersionId, String.Join(",", listed.Versions.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => v.Key + "=" + v.VersionId)), "versioned: every version kept, no delete marker");

                    // AWSSDK.S3 sees a success.
                    DeleteObjectResponse sdk = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = versioned, Key = "kept", VersionId = other }, ct).ConfigureAwait(false);
                    Check.Equal(204, (int)sdk.HttpStatusCode, "AWSSDK.S3 DeleteObject of an unknown version");
                    Check.Equal(other, sdk.VersionId, "AWSSDK.S3 VersionId echoed");

                    // A malformed version ID is refused before anything happens, on every operation that takes one.
                    foreach (string bucket in new[] { plain, versioned })
                    {
                        foreach (HttpMethod method in new[] { HttpMethod.Delete, HttpMethod.Get })
                        {
                            using (HttpResponseMessage bad = await SendAsync(http, method, url + "/" + bucket + "/kept?versionId=not-a-version-id", null, null, null, ct).ConfigureAwait(false))
                            {
                                string text = await bad.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                                Check.Equal(400, (int)bad.StatusCode, bucket + " " + method + " malformed versionId: " + text);
                                Check.True(text.Contains("<Code>InvalidArgument</Code>", StringComparison.Ordinal) && text.Contains("Invalid version id specified", StringComparison.Ordinal) && text.Contains("<ArgumentName>versionId</ArgumentName>", StringComparison.Ordinal), "InvalidArgument naming versionId: " + text);
                            }
                        }
                        using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url + "/" + bucket + "/kept?versionId=3HL4kqtJlcpXroDTDmJ", null, null, null, ct).ConfigureAwait(false))
                        {
                            Check.Equal(400, (int)head.StatusCode, bucket + " HEAD with an AWS-shaped version ID");
                        }
                    }
                    GetObjectResponse survived = await s3.GetObjectAsync(new GetObjectRequest { BucketName = versioned, Key = "kept" }, ct).ConfigureAwait(false);
                    Check.Equal(kept.VersionId, survived.VersionId, "versioned: the current version is untouched");
                    survived.Dispose();

                    // A read of a well-formed version the key does not have is still 404 NoSuchVersion.
                    using (HttpResponseMessage unknown = await SendAsync(http, HttpMethod.Get, url + "/" + versioned + "/kept?versionId=" + other, null, null, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(404, (int)unknown.StatusCode, "GetObject of another key's version");
                        Check.True((await unknown.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Contains("<Code>NoSuchVersion</Code>", StringComparison.Ordinal), "NoSuchVersion");
                    }
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(plain, CancellationToken.None).ConfigureAwait(false);
                await DataTypeApi.DeleteContainerAsync(versioned, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task ExpectVersionEchoAsync(HttpClient http, string url, string versionId, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, HttpMethod.Delete, url, null, null, null, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(204, (int)response.StatusCode, label + ": status (" + text + ")");
                Check.Equal(String.Empty, text, label + ": no body");
                Check.Equal(versionId, Header(response, "x-amz-version-id"), label + ": x-amz-version-id echoed");
                Check.True(Header(response, "x-amz-delete-marker") == null, label + ": no x-amz-delete-marker");
            }
        }

        private static async Task ExpectNoContentAsync(HttpClient http, string url, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendAsync(http, HttpMethod.Delete, url, null, null, null, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(204, (int)response.StatusCode, label + ": status (" + text + ")");
                Check.Equal(String.Empty, text, label + ": no body");
                Check.True(Header(response, "x-amz-version-id") == null, label + ": no x-amz-version-id");
                Check.True(Header(response, "x-amz-delete-marker") == null, label + ": no x-amz-delete-marker");
            }
        }

        private static async Task WaitMissingAsync(HttpClient http, string url, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < deadline)
            {
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, null, null, null, ct).ConfigureAwait(false))
                {
                    if ((int)get.StatusCode == 404) return;
                }
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            throw new InvalidOperationException("the key with a 1 second TTL did not expire: " + url);
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, string? body, string? headerName, string? headerValue, CancellationToken ct)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, url);
            try
            {
                if (body != null) request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
                if (headerName != null && headerValue != null) request.Headers.TryAddWithoutValidation(headerName, headerValue);
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
            finally
            {
                request.Dispose();
            }
        }

        private static string? Header(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            return null;
        }

        private static string Describe(List<ObjectEvent> events)
        {
            return String.Join(", ", events.Select(e => e.EventType + " " + e.Key));
        }

        #endregion
    }
}
