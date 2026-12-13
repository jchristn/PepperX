namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// S3 object versioning with the AWS SDK for .NET (S3_VERSIONING_PLAN.md V6 to V8): bucket versioning
    /// configuration, version IDs on object operations, delete markers, <c>ListObjectVersions</c>, and the lifecycle
    /// configuration subset. Cases on versioned buckets need the versioning engine (V1 to V5).
    /// </summary>
    public static class S3VersioningSuite
    {
        #region Private-Members

        private const string SuiteId = "S3Versioning";

        private const string Ns = "xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestSuiteDescriptor(SuiteId, "S3 versioning", new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(SuiteId, "Unavailable", "S3 versioning (database unavailable)", _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable")
                });
            }

            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            cases.AddRange(ConfigurationCases());
            cases.AddRange(LifecycleCases());
            cases.AddRange(UnversionedCases());
            cases.AddRange(VersionedCases());
            return new TestSuiteDescriptor(suiteId: SuiteId, displayName: "S3 versioning", cases: cases);
        }

        #endregion

        #region Cases-Configuration

        private static List<TestCaseDescriptor> ConfigurationCases()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(new TestCaseDescriptor(SuiteId, "VersioningConfiguration", "GetBucketVersioning is empty until enabled; PutBucketVersioning enables and suspends and never returns to unversioned", async ct =>
            {
                await WithBucketAsync(async (bucket, s3, http, url) =>
                {
                    using (HttpResponseMessage empty = await http.GetAsync(url + "/" + bucket + "?versioning", ct))
                    {
                        string body = await empty.Content.ReadAsStringAsync(ct);
                        Check.Equal(200, (int)empty.StatusCode, "GetBucketVersioning status");
                        Check.True(body.Contains("VersioningConfiguration", StringComparison.Ordinal) && !body.Contains("<Status>", StringComparison.Ordinal), "an unversioned bucket has an empty configuration: " + body);
                    }
                    Check.Equal(VersionStatus.Off, (await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket }, ct)).VersioningConfig.Status, "the SDK reads Off");
                    Check.Equal("Unversioned", await RestVersioningStateAsync(bucket, ct), "REST: Unversioned");

                    await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } }, ct);
                    Check.Equal(VersionStatus.Enabled, (await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket }, ct)).VersioningConfig.Status, "Enabled");
                    Check.Equal("Enabled", await RestVersioningStateAsync(bucket, ct), "REST: Enabled");

                    await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Suspended } }, ct);
                    Check.Equal(VersionStatus.Suspended, (await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket }, ct)).VersioningConfig.Status, "Suspended");

                    await ExpectRawAsync(http, HttpMethod.Put, url + "/" + bucket + "?versioning", "<VersioningConfiguration " + Ns + "><Status>Unversioned</Status></VersioningConfiguration>", 400, "MalformedXML", "back to unversioned (an unknown Status is MalformedXML on Amazon S3, probe VER-1)", ct);
                    await ExpectRawAsync(http, HttpMethod.Put, url + "/" + bucket + "?versioning", "<VersioningConfiguration " + Ns + "></VersioningConfiguration>", 400, "IllegalVersioningConfigurationException", "no Status (probe VER-2)", ct);
                    await ExpectRawAsync(http, HttpMethod.Put, url + "/" + bucket + "?versioning", "<VersioningConfiguration " + Ns + "><Status>Enabled</Status><MfaDelete>Enabled</MfaDelete></VersioningConfiguration>", 501, "NotImplemented", "MfaDelete", ct);
                    await ExpectRawAsync(http, HttpMethod.Put, url + "/" + bucket + "?versioning", "<VersioningConfiguration", 400, "MalformedXML", "malformed", ct);
                    Check.Equal("Suspended", await RestVersioningStateAsync(bucket, ct), "refused configurations change nothing");

                    // MfaDelete Disabled states what is already so.
                    await ExpectRawAsync(http, HttpMethod.Put, url + "/" + bucket + "?versioning", "<VersioningConfiguration " + Ns + "><Status>Enabled</Status><MfaDelete>Disabled</MfaDelete></VersioningConfiguration>", 200, null, "MfaDelete Disabled", ct);
                    Check.Equal("Enabled", await RestVersioningStateAsync(bucket, ct), "enabled again");

                    string missing = DbTest.NewContainerName();
                    await ExpectRawAsync(http, HttpMethod.Get, url + "/" + missing + "?versioning", null, 404, "NoSuchBucket", "GetBucketVersioning of a missing bucket", ct);
                    await ExpectRawAsync(http, HttpMethod.Put, url + "/" + missing + "?versioning", "<VersioningConfiguration " + Ns + "><Status>Enabled</Status></VersioningConfiguration>", 404, "NoSuchBucket", "PutBucketVersioning of a missing bucket", ct);
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "AllowlistOnNode", "The node answers the versioning subresources the allowlist refuses with 501 and changes nothing", async ct =>
            {
                await WithBucketAsync(async (bucket, s3, http, url) =>
                {
                    await ExpectRawAsync(http, HttpMethod.Delete, url + "/" + bucket + "?versions", null, 501, "NotImplemented", "DELETE ?versions", ct);
                    await ExpectRawAsync(http, HttpMethod.Delete, url + "/" + bucket + "?versioning", null, 501, "NotImplemented", "DELETE ?versioning", ct);
                    await ExpectRawAsync(http, HttpMethod.Post, url + "/" + bucket + "?lifecycle", "<x/>", 501, "NotImplemented", "POST ?lifecycle", ct);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "kept" }, ct);
                    await ExpectRawAsync(http, HttpMethod.Put, url + "/" + bucket + "/k?versionId=null", "changed", 501, "NotImplemented", "PutObject with a versionId", ct);
                    Check.Equal("kept", await ReadAsync(s3, bucket, "k", null, ct), "the object is unchanged");
                    await ExpectRawAsync(http, HttpMethod.Get, url + "/" + bucket + "/k?versionId=", null, 400, "InvalidArgument", "an empty versionId", ct);
                }, ct);
            }));

            return cases;
        }

        #endregion

        #region Cases-Lifecycle

        private static List<TestCaseDescriptor> LifecycleCases()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(new TestCaseDescriptor(SuiteId, "LifecycleRoundTrip", "PutBucketLifecycleConfiguration maps onto the retention settings and multipart expiry; Get renders them; Delete clears them", async ct =>
            {
                await WithBucketAsync(async (bucket, s3, http, url) =>
                {
                    await ExpectRawAsync(http, HttpMethod.Get, url + "/" + bucket + "?lifecycle", null, 404, "NoSuchLifecycleConfiguration", "no configuration yet", ct);

                    LifecycleRule rule = new LifecycleRule
                    {
                        Id = "retention",
                        Status = LifecycleRuleStatus.Enabled,
                        Filter = new LifecycleFilter { Prefix = "" },
                        NoncurrentVersionExpiration = new LifecycleRuleNoncurrentVersionExpiration { NoncurrentDays = 30, NewerNoncurrentVersions = 5 },
                        Expiration = new LifecycleRuleExpiration { ExpiredObjectDeleteMarker = true },
                        AbortIncompleteMultipartUpload = new LifecycleRuleAbortIncompleteMultipartUpload { DaysAfterInitiation = 7 }
                    };
                    await s3.PutLifecycleConfigurationAsync(new PutLifecycleConfigurationRequest { BucketName = bucket, Configuration = new LifecycleConfiguration { Rules = new List<LifecycleRule> { rule } } }, ct);

                    GetLifecycleConfigurationResponse read = await s3.GetLifecycleConfigurationAsync(new GetLifecycleConfigurationRequest { BucketName = bucket }, ct);
                    Check.Equal(1, read.Configuration.Rules.Count, "one rule");
                    LifecycleRule back = read.Configuration.Rules[0];
                    Check.Equal(LifecycleRuleStatus.Enabled, back.Status, "Enabled");
                    Check.Equal(30, back.NoncurrentVersionExpiration.NoncurrentDays, "NoncurrentDays");
                    Check.Equal(5, back.NoncurrentVersionExpiration.NewerNoncurrentVersions, "NewerNoncurrentVersions");
                    Check.Equal(true, back.Expiration.ExpiredObjectDeleteMarker, "ExpiredObjectDeleteMarker");
                    Check.Equal(7, back.AbortIncompleteMultipartUpload.DaysAfterInitiation, "DaysAfterInitiation");

                    JsonElement container = await RestContainerAsync(bucket, ct);
                    Check.Equal(30, IntOrNull(container, "NoncurrentVersionExpirationDays"), "REST NoncurrentVersionExpirationDays");
                    Check.Equal(5, IntOrNull(container, "NewerNoncurrentVersions"), "REST NewerNoncurrentVersions");
                    Check.True(BoolOf(container, "ExpiredObjectDeleteMarkerCleanup"), "REST ExpiredObjectDeleteMarkerCleanup");
                    Check.Equal(7, IntOrNull(container, "MultipartUploadExpiryDays"), "REST MultipartUploadExpiryDays");

                    // A second configuration replaces the first: what it leaves out is cleared.
                    await ExpectRawAsync(http, HttpMethod.Put, url + "/" + bucket + "?lifecycle",
                        "<LifecycleConfiguration " + Ns + "><Rule><ID>a</ID><Prefix></Prefix><Status>Enabled</Status><NoncurrentVersionExpiration><NoncurrentDays>10</NoncurrentDays></NoncurrentVersionExpiration></Rule></LifecycleConfiguration>",
                        200, null, "legacy empty prefix", ct);
                    container = await RestContainerAsync(bucket, ct);
                    Check.Equal(10, IntOrNull(container, "NoncurrentVersionExpirationDays"), "replaced NoncurrentVersionExpirationDays");
                    Check.Equal((int?)null, IntOrNull(container, "NewerNoncurrentVersions"), "NewerNoncurrentVersions cleared");
                    Check.False(BoolOf(container, "ExpiredObjectDeleteMarkerCleanup"), "marker cleanup cleared");
                    Check.Equal((int?)null, IntOrNull(container, "MultipartUploadExpiryDays"), "multipart expiry cleared");

                    string xml = await RawBodyAsync(http, HttpMethod.Get, url + "/" + bucket + "?lifecycle", ct);
                    Check.True(xml.Contains("<NoncurrentDays>10</NoncurrentDays>", StringComparison.Ordinal) && !xml.Contains("AbortIncompleteMultipartUpload", StringComparison.Ordinal), "rendered: " + xml);

                    await s3.DeleteLifecycleConfigurationAsync(new DeleteLifecycleConfigurationRequest { BucketName = bucket }, ct);
                    await ExpectRawAsync(http, HttpMethod.Get, url + "/" + bucket + "?lifecycle", null, 404, "NoSuchLifecycleConfiguration", "deleted", ct);
                    container = await RestContainerAsync(bucket, ct);
                    Check.Equal((int?)null, IntOrNull(container, "NoncurrentVersionExpirationDays"), "retention cleared");

                    // Several rules may carry the actions between them.
                    await ExpectRawAsync(http, HttpMethod.Put, url + "/" + bucket + "?lifecycle",
                        "<LifecycleConfiguration " + Ns + "><Rule><ID>a</ID><Filter/><Status>Enabled</Status><Expiration><ExpiredObjectDeleteMarker>true</ExpiredObjectDeleteMarker></Expiration></Rule>"
                        + "<Rule><ID>b</ID><Filter><Prefix></Prefix></Filter><Status>Enabled</Status><AbortIncompleteMultipartUpload><DaysAfterInitiation>3</DaysAfterInitiation></AbortIncompleteMultipartUpload></Rule></LifecycleConfiguration>",
                        200, null, "two rules", ct);
                    container = await RestContainerAsync(bucket, ct);
                    Check.True(BoolOf(container, "ExpiredObjectDeleteMarkerCleanup"), "rule a");
                    Check.Equal(3, IntOrNull(container, "MultipartUploadExpiryDays"), "rule b");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "LifecycleRefusals", "Lifecycle rules PepperX cannot express are 501 naming the element; invalid ones are 400; neither changes the configuration", async ct =>
            {
                await WithBucketAsync(async (bucket, s3, http, url) =>
                {
                    string lifecycle = url + "/" + bucket + "?lifecycle";
                    await ExpectRawAsync(http, HttpMethod.Put, lifecycle, Rule("<Filter></Filter><Status>Enabled</Status><NoncurrentVersionExpiration><NoncurrentDays>9</NoncurrentDays></NoncurrentVersionExpiration>"), 200, null, "baseline", ct);

                    await ExpectNamedAsync(http, lifecycle, Rule("<Filter><Prefix>logs/</Prefix></Filter><Status>Enabled</Status><NoncurrentVersionExpiration><NoncurrentDays>1</NoncurrentDays></NoncurrentVersionExpiration>"), "Filter/Prefix", ct);
                    await ExpectNamedAsync(http, lifecycle, Rule("<Filter><Tag><Key>a</Key><Value>b</Value></Tag></Filter><Status>Enabled</Status><NoncurrentVersionExpiration><NoncurrentDays>1</NoncurrentDays></NoncurrentVersionExpiration>"), "Filter/Tag", ct);
                    await ExpectNamedAsync(http, lifecycle, Rule("<Prefix>logs/</Prefix><Status>Enabled</Status><NoncurrentVersionExpiration><NoncurrentDays>1</NoncurrentDays></NoncurrentVersionExpiration>"), "Prefix", ct);
                    await ExpectNamedAsync(http, lifecycle, Rule("<Filter></Filter><Status>Enabled</Status><Transition><Days>30</Days><StorageClass>GLACIER</StorageClass></Transition>"), "Transition", ct);
                    await ExpectNamedAsync(http, lifecycle, Rule("<Filter></Filter><Status>Enabled</Status><NoncurrentVersionTransition><NoncurrentDays>30</NoncurrentDays><StorageClass>GLACIER</StorageClass></NoncurrentVersionTransition>"), "NoncurrentVersionTransition", ct);
                    await ExpectNamedAsync(http, lifecycle, Rule("<Filter></Filter><Status>Enabled</Status><Expiration><Days>30</Days></Expiration>"), "Expiration/Days", ct);
                    await ExpectNamedAsync(http, lifecycle, Rule("<Filter></Filter><Status>Enabled</Status><Expiration><Date>2030-01-01T00:00:00Z</Date></Expiration>"), "Expiration/Date", ct);
                    await ExpectNamedAsync(http, lifecycle, Rule("<Filter></Filter><Status>Disabled</Status><NoncurrentVersionExpiration><NoncurrentDays>1</NoncurrentDays></NoncurrentVersionExpiration>"), "Status", ct);

                    await ExpectRawAsync(http, HttpMethod.Put, lifecycle, Rule("<Filter></Filter><Status>Enabled</Status><NoncurrentVersionExpiration><NoncurrentDays>0</NoncurrentDays></NoncurrentVersionExpiration>"), 400, "InvalidArgument", "NoncurrentDays 0", ct);
                    await ExpectRawAsync(http, HttpMethod.Put, lifecycle, Rule("<Filter></Filter><Status>Enabled</Status><NoncurrentVersionExpiration><NoncurrentDays>1</NoncurrentDays><NewerNoncurrentVersions>101</NewerNoncurrentVersions></NoncurrentVersionExpiration>"), 400, "InvalidArgument", "NewerNoncurrentVersions 101", ct);
                    await ExpectRawAsync(http, HttpMethod.Put, lifecycle, Rule("<Filter></Filter><Status>Enabled</Status><AbortIncompleteMultipartUpload><DaysAfterInitiation>0</DaysAfterInitiation></AbortIncompleteMultipartUpload>"), 400, "InvalidArgument", "DaysAfterInitiation 0", ct);
                    await ExpectRawAsync(http, HttpMethod.Put, lifecycle, Rule("<Filter></Filter><Status>Enabled</Status>"), 400, "InvalidRequest", "a rule without an action", ct);
                    await ExpectRawAsync(http, HttpMethod.Put, lifecycle, "<LifecycleConfiguration " + Ns + "></LifecycleConfiguration>", 400, "MalformedXML", "no rules", ct);
                    await ExpectRawAsync(http, HttpMethod.Put, lifecycle, "<LifecycleConfiguration><Rule>", 400, "MalformedXML", "malformed", ct);

                    JsonElement container = await RestContainerAsync(bucket, ct);
                    Check.Equal(9, IntOrNull(container, "NoncurrentVersionExpirationDays"), "refusals change nothing");
                    await ExpectRawAsync(http, HttpMethod.Get, url + "/" + DbTest.NewContainerName() + "?lifecycle", null, 404, "NoSuchBucket", "missing bucket", ct);
                }, ct);
            }));

            return cases;
        }

        #endregion

        #region Cases-Unversioned

        private static List<TestCaseDescriptor> UnversionedCases()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(new TestCaseDescriptor(SuiteId, "UnversionedNullVersion", "In an unversioned bucket versionId=null names the current object on every operation that takes a version ID", async ct =>
            {
                await WithBucketAsync(async (bucket, s3, http, url) =>
                {
                    PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "v" }, ct);
                    Check.True(String.IsNullOrEmpty(put.VersionId), "an unversioned bucket reports no version ID on PutObject: " + put.VersionId);

                    Check.Equal("v", await ReadAsync(s3, bucket, "k", "null", ct), "GetObject versionId=null");
                    using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "k", VersionId = "null" }, ct))
                    {
                        Check.Equal("null", get.VersionId, "x-amz-version-id: null when the request named it");
                    }
                    Check.Equal("null", (await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "k", VersionId = "null" }, ct)).VersionId, "HeadObject versionId=null");

                    await s3.PutObjectTaggingAsync(new PutObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = "null", Tagging = new Tagging { TagSet = new List<Tag> { new Tag { Key = "a", Value = "1" } } } }, ct);
                    GetObjectTaggingResponse tags = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = "null" }, ct);
                    Check.Equal("a=1", String.Join(",", tags.Tagging.Select(t => t.Key + "=" + t.Value)), "tagging by versionId=null");
                    await s3.DeleteObjectTaggingAsync(new DeleteObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = "null" }, ct);
                    Check.Equal(0, (await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "k" }, ct)).Tagging?.Count ?? 0, "tags deleted");
                    await ExpectSdkErrorAsync(() => s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = "0000000000zzzzzzzzzzzzzzzzzzzzzz" }, ct), 404, "NoSuchVersion", "tagging of an unknown version");

                    CopyObjectResponse copy = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "k", SourceVersionId = "null", DestinationBucket = bucket, DestinationKey = "c" }, ct);
                    Check.Equal("null", copy.SourceVersionId, "x-amz-copy-source-version-id");
                    Check.Equal("v", await ReadAsync(s3, bucket, "c", null, ct), "copied from versionId=null");

                    DeleteObjectsRequest batch = new DeleteObjectsRequest { BucketName = bucket };
                    batch.AddKey("c", "null");
                    DeleteObjectsResponse deleted = await s3.DeleteObjectsAsync(batch, ct);
                    Check.Equal("null", deleted.DeletedObjects[0].VersionId, "DeleteObjects names the version");
                    Check.False(await ExistsAsync(s3, bucket, "c", ct), "deleted by versionId=null");

                    DeleteObjectResponse single = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "k", VersionId = "null" }, ct);
                    Check.Equal("null", single.VersionId, "DeleteObject names the version");
                    Check.False(await ExistsAsync(s3, bucket, "k", ct), "deleted");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "ListObjectVersionsUnversioned", "ListObjectVersions lists an unversioned bucket's objects as version null, with prefixes, delimiter, paging, and URL encoding", async ct =>
            {
                await WithBucketAsync(async (bucket, s3, http, url) =>
                {
                    foreach (string key in new string[] { "a", "b/1", "b/2", "c d" }) await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = key }, ct);

                    ListVersionsResponse all = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket }, ct);
                    Check.Equal("a,b/1,b/2,c d", String.Join(",", all.Versions.Select(v => v.Key)), "every key in order");
                    Check.True(all.Versions.All(v => v.VersionId == "null" && v.IsLatest == true && v.IsDeleteMarker != true), "null versions, latest, not markers");
                    Check.Equal("\"" + Md5Hex("a") + "\"", all.Versions[0].ETag, "ETag");
                    Check.Equal(1L, all.Versions[0].Size, "Size");
                    Check.False(all.IsTruncated == true, "not truncated");

                    ListVersionsResponse grouped = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, Delimiter = "/" }, ct);
                    Check.Equal("a,c d", String.Join(",", grouped.Versions.Select(v => v.Key)), "keys outside the group");
                    Check.Equal("b/", String.Join(",", grouped.CommonPrefixes ?? new List<string>()), "the common prefix");

                    ListVersionsResponse prefixed = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, Prefix = "b/" }, ct);
                    Check.Equal("b/1,b/2", String.Join(",", prefixed.Versions.Select(v => v.Key)), "prefix");

                    List<string> paged = new List<string>();
                    string? keyMarker = null;
                    string? versionMarker = null;
                    for (int i = 0; i < 10; i++)
                    {
                        ListVersionsResponse page = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, MaxKeys = 1, KeyMarker = keyMarker, VersionIdMarker = versionMarker }, ct);
                        paged.AddRange(page.Versions.Select(v => v.Key));
                        if (page.IsTruncated != true) break;
                        keyMarker = page.NextKeyMarker;
                        versionMarker = page.NextVersionIdMarker;
                    }
                    Check.Equal("a,b/1,b/2,c d", String.Join(",", paged), "pages of one");

                    string encoded = await RawBodyAsync(http, HttpMethod.Get, url + "/" + bucket + "?versions&encoding-type=url&prefix=c", ct);
                    Check.True((encoded.Contains("<Key>c%20d</Key>", StringComparison.Ordinal) || encoded.Contains("<Key>c+d</Key>", StringComparison.Ordinal)) && encoded.Contains("<EncodingType>url</EncodingType>", StringComparison.Ordinal), "encoding-type=url: " + encoded);
                    Check.True(encoded.Contains("<VersionId>null</VersionId>", StringComparison.Ordinal) && encoded.Contains("<IsLatest>true</IsLatest>", StringComparison.Ordinal) && encoded.Contains("<Owner>", StringComparison.Ordinal), "Version element: " + encoded);

                    await ExpectRawAsync(http, HttpMethod.Get, url + "/" + bucket + "?versions&version-id-marker=x", null, 400, "InvalidArgument", "version-id-marker without key-marker", ct);
                    await ExpectRawAsync(http, HttpMethod.Get, url + "/" + bucket + "?versions&max-keys=-1", null, 400, "InvalidArgument", "negative max-keys", ct);
                    await ExpectRawAsync(http, HttpMethod.Get, url + "/" + DbTest.NewContainerName() + "?versions", null, 404, "NoSuchBucket", "missing bucket", ct);
                    ListVersionsResponse none = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, MaxKeys = 0 }, ct);
                    Check.Equal(0, none.Versions?.Count ?? 0, "max-keys 0 lists nothing");
                }, ct);
            }));

            return cases;
        }

        #endregion

        #region Cases-Versioned

        private static List<TestCaseDescriptor> VersionedCases()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(new TestCaseDescriptor(SuiteId, "PutTwiceReadByVersion", "Two PutObjects make two versions: each has its x-amz-version-id, GetObject and HeadObject read either by versionId, and the newest is current", async ct =>
            {
                await WithVersionedBucketAsync(async (bucket, s3, http, url) =>
                {
                    PutObjectResponse first = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "one" }, ct);
                    PutObjectResponse second = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "two" }, ct);
                    Check.True(!String.IsNullOrEmpty(first.VersionId) && first.VersionId != "null", "PutObject reports a version ID: " + first.VersionId);
                    Check.True(!String.Equals(first.VersionId, second.VersionId, StringComparison.Ordinal), "each write is a new version");

                    Check.Equal("one", await ReadAsync(s3, bucket, "k", first.VersionId, ct), "GetObject by the first version");
                    Check.Equal("two", await ReadAsync(s3, bucket, "k", second.VersionId, ct), "GetObject by the second version");
                    using (GetObjectResponse current = await s3.GetObjectAsync(bucket, "k", ct))
                    {
                        Check.Equal(second.VersionId, current.VersionId, "the current version is the newest");
                    }

                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "k", VersionId = first.VersionId }, ct);
                    Check.Equal(first.VersionId, head.VersionId, "HeadObject by version");
                    Check.Equal(3L, head.ContentLength, "HeadObject length of the first version");

                    using (GetObjectResponse range = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "k", VersionId = first.VersionId, ByteRange = new ByteRange(1, 2) }, ct))
                    using (StreamReader reader = new StreamReader(range.ResponseStream))
                    {
                        Check.Equal("ne", await reader.ReadToEndAsync(ct), "a range of a version");
                    }

                    await ExpectSdkErrorAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "k", VersionId = "0000000000zzzzzzzzzzzzzzzzzzzzzz" }, ct), 404, "NoSuchVersion", "unknown version");

                    ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct);
                    Check.Equal(1, list.S3Objects?.Count ?? 0, "ListObjectsV2 lists the key once");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "DeleteMarkerAndUndelete", "DeleteObject leaves a delete marker; reads answer 404 or 405 with x-amz-delete-marker; deleting the marker undeletes; deleting a version removes it", async ct =>
            {
                await WithVersionedBucketAsync(async (bucket, s3, http, url) =>
                {
                    PutObjectResponse first = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "one" }, ct);
                    PutObjectResponse second = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "two" }, ct);

                    DeleteObjectResponse deleted = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "k" }, ct);
                    Check.Equal("true", deleted.DeleteMarker, "x-amz-delete-marker on the delete");
                    string marker = deleted.VersionId;
                    Check.True(!String.IsNullOrEmpty(marker) && marker != "null", "the marker's version ID: " + marker);

                    using (HttpResponseMessage get = await http.GetAsync(url + "/" + bucket + "/k", ct))
                    {
                        Check.Equal(404, (int)get.StatusCode, "GetObject of a deleted key");
                        Check.Equal("true", Header(get, "x-amz-delete-marker"), "404 carries x-amz-delete-marker");
                        Check.Equal(marker, Header(get, "x-amz-version-id"), "404 carries the marker's version ID");
                        Check.True((await get.Content.ReadAsStringAsync(ct)).Contains("<Code>NoSuchKey</Code>", StringComparison.Ordinal), "NoSuchKey");
                    }
                    using (HttpRequestMessage headRequest = new HttpRequestMessage(HttpMethod.Head, url + "/" + bucket + "/k"))
                    using (HttpResponseMessage head = await http.SendAsync(headRequest, ct))
                    {
                        Check.Equal(404, (int)head.StatusCode, "HeadObject of a deleted key");
                        Check.Equal("true", Header(head, "x-amz-delete-marker"), "HEAD 404 carries x-amz-delete-marker");
                    }
                    using (HttpResponseMessage byMarker = await http.GetAsync(url + "/" + bucket + "/k?versionId=" + marker, ct))
                    {
                        Check.Equal(405, (int)byMarker.StatusCode, "GetObject by the marker's version ID");
                        Check.Equal("true", Header(byMarker, "x-amz-delete-marker"), "405 carries x-amz-delete-marker");
                        Check.Equal(marker, Header(byMarker, "x-amz-version-id"), "405 carries the version ID");
                        Check.True((await byMarker.Content.ReadAsStringAsync(ct)).Contains("<Code>MethodNotAllowed</Code>", StringComparison.Ordinal), "MethodNotAllowed");
                    }
                    using (HttpRequestMessage headMarkerRequest = new HttpRequestMessage(HttpMethod.Head, url + "/" + bucket + "/k?versionId=" + marker))
                    using (HttpResponseMessage headMarker = await http.SendAsync(headMarkerRequest, ct))
                    {
                        Check.Equal(405, (int)headMarker.StatusCode, "HeadObject by the marker's version ID");
                    }

                    ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct);
                    Check.Equal(0, list.S3Objects?.Count ?? 0, "ListObjectsV2 leaves out a key whose latest version is a marker");
                    ListObjectsResponse listV1 = await s3.ListObjectsAsync(new ListObjectsRequest { BucketName = bucket }, ct);
                    Check.Equal(0, listV1.S3Objects?.Count ?? 0, "ListObjects too");

                    ListVersionsResponse versions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket }, ct);
                    Check.Equal(marker + "," + second.VersionId + "," + first.VersionId, String.Join(",", versions.Versions.Select(v => v.VersionId)), "newest first within the key");
                    Check.True(versions.Versions[0].IsDeleteMarker == true && versions.Versions[0].IsLatest == true, "the marker is the latest");
                    Check.True(versions.Versions[1].IsLatest != true && versions.Versions[2].IsLatest != true, "older versions are not latest");

                    // Deleting the marker by its version ID undeletes the key.
                    DeleteObjectResponse undelete = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "k", VersionId = marker }, ct);
                    Check.Equal("true", undelete.DeleteMarker, "removing a marker answers x-amz-delete-marker");
                    Check.Equal(marker, undelete.VersionId, "and its version ID");
                    Check.Equal("two", await ReadAsync(s3, bucket, "k", null, ct), "undeleted: the second version is current again");

                    // Deleting the current version permanently makes the previous one current.
                    DeleteObjectResponse permanent = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "k", VersionId = second.VersionId }, ct);
                    Check.Equal(second.VersionId, permanent.VersionId, "the version removed");
                    Check.Equal("one", await ReadAsync(s3, bucket, "k", null, ct), "the first version is current");
                    await ExpectSdkErrorAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "k", VersionId = second.VersionId }, ct), 404, "NoSuchVersion", "a removed version is gone");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "DeleteObjectsVersioned", "DeleteObjects reports DeleteMarker and DeleteMarkerVersionId for markers it creates and removes versions named by VersionId", async ct =>
            {
                await WithVersionedBucketAsync(async (bucket, s3, http, url) =>
                {
                    PutObjectResponse a = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "a", ContentBody = "a" }, ct);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "b", ContentBody = "b" }, ct);

                    DeleteObjectsRequest first = new DeleteObjectsRequest { BucketName = bucket };
                    first.AddKey("b");
                    DeleteObjectsResponse markers = await s3.DeleteObjectsAsync(first, ct);
                    DeletedObject b = markers.DeletedObjects.Single(d => d.Key == "b");
                    Check.True(b.DeleteMarker == true, "a delete without a version ID creates a marker");
                    Check.True(!String.IsNullOrEmpty(b.DeleteMarkerVersionId), "DeleteMarkerVersionId");

                    DeleteObjectsRequest second = new DeleteObjectsRequest { BucketName = bucket };
                    second.AddKey("a", a.VersionId);
                    second.AddKey("b", b.DeleteMarkerVersionId);
                    DeleteObjectsResponse removed = await s3.DeleteObjectsAsync(second, ct);
                    DeletedObject removedA = removed.DeletedObjects.Single(d => d.Key == "a");
                    DeletedObject removedB = removed.DeletedObjects.Single(d => d.Key == "b");
                    Check.Equal(a.VersionId, removedA.VersionId, "the version removed");
                    Check.True(removedA.DeleteMarker != true, "a was not a marker");
                    Check.True(removedB.DeleteMarker == true, "b's entry removed a marker");
                    Check.Equal(b.DeleteMarkerVersionId, removedB.DeleteMarkerVersionId, "and names it");

                    Check.False(await ExistsAsync(s3, bucket, "a", ct), "a's only version is gone");
                    Check.Equal("b", await ReadAsync(s3, bucket, "b", null, ct), "b is undeleted");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "CopyFromVersion", "CopyObject and UploadPartCopy copy a named source version; copying an older version onto its key restores it; a marker cannot be a copy source", async ct =>
            {
                await WithVersionedBucketAsync(async (bucket, s3, http, url) =>
                {
                    PutObjectResponse first = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "one" }, ct);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "two" }, ct);

                    CopyObjectResponse restore = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "k", SourceVersionId = first.VersionId, DestinationBucket = bucket, DestinationKey = "k" }, ct);
                    Check.Equal(first.VersionId, restore.SourceVersionId, "x-amz-copy-source-version-id");
                    Check.True(!String.IsNullOrEmpty(restore.VersionId) && restore.VersionId != first.VersionId, "the copy is a new version: " + restore.VersionId);
                    Check.Equal("one", await ReadAsync(s3, bucket, "k", null, ct), "the first version restored as current");
                    Check.Equal(3, (await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket }, ct)).Versions.Count, "three versions");

                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp" }, ct);
                    CopyPartResponse part = await s3.CopyPartAsync(new CopyPartRequest { SourceBucket = bucket, SourceKey = "k", SourceVersionId = first.VersionId, DestinationBucket = bucket, DestinationKey = "mp", UploadId = init.UploadId, PartNumber = 1 }, ct);
                    Check.Equal(first.VersionId, part.CopySourceVersionId, "UploadPartCopy names the source version");
                    CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId };
                    complete.AddPartETags(new PartETag(1, part.ETag));
                    CompleteMultipartUploadResponse done = await s3.CompleteMultipartUploadAsync(complete, ct);
                    Check.True(!String.IsNullOrEmpty(done.VersionId) && done.VersionId != "null", "CompleteMultipartUpload reports the version: " + done.VersionId);
                    Check.Equal("one", await ReadAsync(s3, bucket, "mp", null, ct), "the part came from the first version");

                    DeleteObjectResponse marker = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "k" }, ct);
                    await ExpectSdkErrorAsync(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "k", SourceVersionId = marker.VersionId, DestinationBucket = bucket, DestinationKey = "x" }, ct), 400, "InvalidRequest", "a marker as copy source");
                    await ExpectSdkErrorAsync(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "k", DestinationBucket = bucket, DestinationKey = "x" }, ct), 404, "NoSuchKey", "a deleted key as copy source");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "TaggingByVersion", "Object tagging takes versionId: each version has its own tags; the current and a noncurrent version's tags change in place; a marker is 405", async ct =>
            {
                await WithVersionedBucketAsync(async (bucket, s3, http, url) =>
                {
                    PutObjectResponse first = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "one", TagSet = new List<Tag> { new Tag { Key = "gen", Value = "1" } } }, ct);
                    PutObjectResponse second = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "two", TagSet = new List<Tag> { new Tag { Key = "gen", Value = "2" } } }, ct);

                    GetObjectTaggingResponse old = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = first.VersionId }, ct);
                    Check.Equal("gen=1", String.Join(",", old.Tagging.Select(t => t.Key + "=" + t.Value)), "the first version's tags");
                    Check.Equal(first.VersionId, old.VersionId, "GetObjectTagging names the version");

                    await s3.PutObjectTaggingAsync(new PutObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = second.VersionId, Tagging = new Tagging { TagSet = new List<Tag> { new Tag { Key = "gen", Value = "two" } } } }, ct);
                    GetObjectTaggingResponse current = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "k" }, ct);
                    Check.Equal("gen=two", String.Join(",", current.Tagging.Select(t => t.Key + "=" + t.Value)), "the current version's tags changed");

                    PutObjectTaggingResponse tagged = await s3.PutObjectTaggingAsync(new PutObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = first.VersionId, Tagging = new Tagging { TagSet = new List<Tag> { new Tag { Key = "gen", Value = "one" } } } }, ct);
                    Check.Equal(first.VersionId, tagged.VersionId, "PutObjectTagging names the noncurrent version");
                    old = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = first.VersionId }, ct);
                    Check.Equal("gen=one", String.Join(",", old.Tagging.Select(t => t.Key + "=" + t.Value)), "the noncurrent version's tags changed in place");
                    current = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "k" }, ct);
                    Check.Equal("gen=two", String.Join(",", current.Tagging.Select(t => t.Key + "=" + t.Value)), "the current version's tags are untouched");
                    await s3.DeleteObjectTaggingAsync(new DeleteObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = first.VersionId }, ct);
                    old = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = first.VersionId }, ct);
                    Check.Equal(0, (old.Tagging ?? new List<Tag>()).Count, "DeleteObjectTagging cleared the noncurrent version's tags");
                    ListVersionsResponse listed = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket }, ct);
                    Check.Equal(2, listed.Versions.Count, "tagging created no version");

                    DeleteObjectResponse marker = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "k" }, ct);
                    await ExpectSdkErrorAsync(() => s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = marker.VersionId }, ct), 405, "MethodNotAllowed", "tagging of a marker");
                    await ExpectSdkErrorAsync(() => s3.PutObjectTaggingAsync(new PutObjectTaggingRequest { BucketName = bucket, Key = "k", VersionId = marker.VersionId, Tagging = new Tagging { TagSet = new List<Tag>() } }, ct), 405, "MethodNotAllowed", "tagging a marker");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "SuspendedNullVersion", "In a suspended bucket a write is the null version, replacing the previous null version and keeping the others", async ct =>
            {
                await WithVersionedBucketAsync(async (bucket, s3, http, url) =>
                {
                    PutObjectResponse enabled = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "enabled" }, ct);
                    await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Suspended } }, ct);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "suspended-1" }, ct);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "suspended-2" }, ct);

                    ListVersionsResponse versions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket }, ct);
                    Check.Equal("null," + enabled.VersionId, String.Join(",", versions.Versions.Select(v => v.VersionId)), "the null version replaced, the enabled version kept");
                    Check.Equal("suspended-2", await ReadAsync(s3, bucket, "k", "null", ct), "the null version");
                    Check.Equal("enabled", await ReadAsync(s3, bucket, "k", enabled.VersionId, ct), "the enabled version");
                }, ct);
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "ListObjectVersionsPaging", "ListObjectVersions pages through versions and markers by key and version ID markers, in key order and newest first within a key", async ct =>
            {
                await WithVersionedBucketAsync(async (bucket, s3, http, url) =>
                {
                    List<string> expected = new List<string>();
                    foreach (string key in new string[] { "a", "b", "d/x" })
                    {
                        List<string> written = new List<string>();
                        for (int i = 0; i < 2; i++) written.Add((await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = key + i }, ct)).VersionId);
                        written.Reverse();
                        foreach (string v in written) expected.Add(key + "@" + v);
                    }
                    string bMarker = (await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "b" }, ct)).VersionId;
                    expected.Insert(2, "b@" + bMarker);

                    List<string> seen = new List<string>();
                    string? keyMarker = null;
                    string? versionMarker = null;
                    for (int i = 0; i < 20; i++)
                    {
                        ListVersionsResponse page = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, MaxKeys = 2, KeyMarker = keyMarker, VersionIdMarker = versionMarker }, ct);
                        seen.AddRange((page.Versions ?? new List<S3ObjectVersion>()).Select(v => v.Key + "@" + v.VersionId));
                        if (page.IsTruncated != true) break;
                        keyMarker = page.NextKeyMarker;
                        versionMarker = page.NextVersionIdMarker;
                    }
                    Check.Equal(String.Join(",", expected), String.Join(",", seen), "every version and marker once, in order");

                    ListVersionsResponse grouped = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, Delimiter = "/" }, ct);
                    Check.Equal("d/", String.Join(",", grouped.CommonPrefixes ?? new List<string>()), "d/ rolls up");
                    Check.Equal(5, grouped.Versions.Count, "a's and b's versions and b's marker");
                }, ct);
            }));

            return cases;
        }

        #endregion

        #region Private-Methods

        private static string Rule(string body)
        {
            return "<LifecycleConfiguration " + Ns + "><Rule><ID>r</ID>" + body + "</Rule></LifecycleConfiguration>";
        }

        private static async Task WithBucketAsync(Func<string, AmazonS3Client, HttpClient, string, Task> body, CancellationToken ct)
        {
            string bucket = await DataTypeApi.NewContainerAsync(ct);
            try
            {
                RestTestServer server = await SharedServer.GetAsync(ct);
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                using (HttpClient http = new HttpClient())
                {
                    await body(bucket, s3, http, server.S3ServiceUrl!);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(bucket, CancellationToken.None);
            }
        }

        private static Task WithVersionedBucketAsync(Func<string, AmazonS3Client, HttpClient, string, Task> body, CancellationToken ct)
        {
            return WithBucketAsync(async (bucket, s3, http, url) =>
            {
                await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } }, ct);
                await body(bucket, s3, http, url);
            }, ct);
        }

        private static async Task<JsonElement> RestContainerAsync(string bucket, CancellationToken ct)
        {
            HttpClient client = await DataTypeApi.ClientAsync(ct);
            using (HttpResponseMessage response = await client.GetAsync("/v1.0/containers/" + bucket, ct))
            {
                string text = await response.Content.ReadAsStringAsync(ct);
                Check.Equal(200, (int)response.StatusCode, "REST container read: " + text);
                using (JsonDocument doc = JsonDocument.Parse(text))
                {
                    return doc.RootElement.Clone();
                }
            }
        }

        private static int? IntOrNull(JsonElement container, string name)
        {
            if (!container.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null) return null;
            return value.GetInt32();
        }

        private static bool BoolOf(JsonElement container, string name)
        {
            return container.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;
        }

        private static async Task<string> RestVersioningStateAsync(string bucket, CancellationToken ct)
        {
            JsonElement state = (await RestContainerAsync(bucket, ct)).GetProperty("VersioningState");
            return state.ValueKind == JsonValueKind.String ? state.GetString()! : ((ContainerVersioningStateEnum)state.GetInt32()).ToString();
        }

        private static async Task ExpectRawAsync(HttpClient http, HttpMethod method, string url, string? body, int status, string? code, string label, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/xml");
                using (HttpResponseMessage response = await http.SendAsync(request, ct))
                {
                    string text = await response.Content.ReadAsStringAsync(ct);
                    Check.Equal(status, (int)response.StatusCode, label + ": status (" + text + ")");
                    if (code != null) Check.True(text.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": " + code + ", got " + text);
                }
            }
        }

        private static async Task ExpectNamedAsync(HttpClient http, string url, string body, string element, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url))
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/xml");
                using (HttpResponseMessage response = await http.SendAsync(request, ct))
                {
                    string text = await response.Content.ReadAsStringAsync(ct);
                    Check.Equal(501, (int)response.StatusCode, element + ": status (" + text + ")");
                    Check.True(text.Contains("<Code>NotImplemented</Code>", StringComparison.Ordinal) && text.Contains("'" + element + "'", StringComparison.Ordinal), element + ": NotImplemented naming it, got " + text);
                }
            }
        }

        private static async Task<string> RawBodyAsync(HttpClient http, HttpMethod method, string url, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            using (HttpResponseMessage response = await http.SendAsync(request, ct))
            {
                string text = await response.Content.ReadAsStringAsync(ct);
                Check.Equal(200, (int)response.StatusCode, method + " " + url + ": " + text);
                return text;
            }
        }

        private static string? Header(HttpResponseMessage response, string name)
        {
            if (response.Headers.TryGetValues(name, out IEnumerable<string>? values)) return values.FirstOrDefault();
            if (response.Content.Headers.TryGetValues(name, out IEnumerable<string>? content)) return content.FirstOrDefault();
            return null;
        }

        private static async Task<string> ReadAsync(AmazonS3Client s3, string bucket, string key, string? versionId, CancellationToken ct)
        {
            using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key, VersionId = versionId }, ct))
            using (StreamReader reader = new StreamReader(get.ResponseStream))
            {
                return await reader.ReadToEndAsync(ct);
            }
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

        private static string Md5Hex(string text)
        {
            return Convert.ToHexString(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        }

        #endregion
    }
}
