namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Helpers;
    using Touchstone.Core;

    /// <summary>
    /// Object versioning on REST, WebSockets, and MCP (S3_VERSIONING_PLAN.md V9, V10, and the Appendix REST contract):
    /// routes, operations, and tools, their JSON shapes and validation, versioning state transitions, retention, and
    /// the null version of an unversioned container. The cases named <c>Versioned...</c> exercise a versioned
    /// container and need the engine (V1 to V3); before it they fail with 501 NotImplemented.
    /// </summary>
    public static class VersioningProtocolSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that do not apply to the Memory target, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>
        {
            { "VersionedBackupIncludeVersions", "Backups are a Durable-mode feature" }
        };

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
                return new TestSuiteDescriptor("VersioningProtocol", "Versioning on REST, WebSockets, and MCP", new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("VersioningProtocol", "Unavailable", "Versioning protocols (database unavailable)", _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable")
                });
            }

            return new TestSuiteDescriptor(
                suiteId: "VersioningProtocol",
                displayName: "Versioning on REST, WebSockets, and MCP",
                cases: new List<TestCaseDescriptor>
                {
                    Case("RestContainerRecord", "Container records carry the versioning fields", RestContainerRecordAsync),
                    Case("RestVersioningState", "GET and PUT versioning: transitions, validation, and InvalidVersioningTransition", RestVersioningStateAsync),
                    Case("RestRetention", "GET and PUT retention: stored values, clearing with null, and range checks", RestRetentionAsync),
                    Case("RestNullVersionReads", "An unversioned container's objects are version null on writes, reads, HEAD, and metadata", RestNullVersionReadsAsync),
                    Case("RestUnknownVersion", "Unknown and malformed version IDs: 404 NoSuchVersion and 400", RestUnknownVersionAsync),
                    Case("RestVersionListing", "GET versions and POST versions/enumerate: shape, prefix, delimiter, paging, validation", RestVersionListingAsync),
                    Case("RestNullVersionDelete", "DELETE with and without versionId in an unversioned container", RestNullVersionDeleteAsync),
                    Case("RestRestoreValidation", "Restore requires a version that exists", RestRestoreValidationAsync),
                    Case("RestAdminStats", "Admin statistics carry the per-container version counters", RestAdminStatsAsync),
                    Case("RestOpenApi", "OpenAPI documents the versioning routes and schemas", RestOpenApiAsync),
                    Case("WsVersioningAndRetention", "WebSocket versioning and retention operations", WsVersioningAndRetentionAsync),
                    Case("WsNullVersion", "WebSocket object operations with VersionId in an unversioned container", WsNullVersionAsync),
                    Case("WsVersionList", "WebSocket ObjectVersionList and ObjectVersionRestore validation", WsVersionListAsync),
                    Case("McpVersioningAndRetention", "MCP set_versioning, set_retention, and container_read", McpVersioningAndRetentionAsync),
                    Case("McpNullVersion", "MCP read, read_metadata, delete, and versions with versionId in an unversioned container", McpNullVersionAsync),
                    Case("McpSchemas", "MCP tools declare the versioning arguments", McpSchemasAsync),
                    Case("VersionedRestLifecycle", "REST: versions, version reads, delete markers (405), restore, permanent delete, undelete (needs V1 to V3)", VersionedRestLifecycleAsync),
                    Case("VersionedWsLifecycle", "WebSockets: list a key's versions, read one, restore it (needs V1 to V3)", VersionedWsLifecycleAsync),
                    Case("VersionedMcpLifecycle", "MCP: list a key's versions and restore one (needs V1 to V3)", VersionedMcpLifecycleAsync),
                    Case("VersionedBackupIncludeVersions", "REST, WebSockets, and MCP backups pass IncludeVersions to the backup service, which keeps every version only when asked (Durable)", VersionedBackupIncludeVersionsAsync),
                    Case("VersionedMetadataUpdate", "REST, WebSockets, and MCP metadata updates with versionId: a noncurrent version takes labels and tags in place, not a metadata object; a marker is 405", VersionedMetadataUpdateAsync)
                });
        }

        #endregion

        #region REST

        private static async Task RestContainerRecordAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                JsonElement c = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name, ct), ct);
                Check.Equal("Unversioned", c.GetProperty("VersioningState").GetString(), "VersioningState");
                Check.Equal(JsonValueKind.Null, c.GetProperty("NoncurrentVersionExpirationDays").ValueKind, "NoncurrentVersionExpirationDays null");
                Check.Equal(JsonValueKind.Null, c.GetProperty("NewerNoncurrentVersions").ValueKind, "NewerNoncurrentVersions null");
                Check.False(c.GetProperty("ExpiredObjectDeleteMarkerCleanup").GetBoolean(), "ExpiredObjectDeleteMarkerCleanup false");
                Check.Equal(0L, c.GetProperty("NoncurrentVersionCount").GetInt64(), "NoncurrentVersionCount");
                Check.Equal(0L, c.GetProperty("NoncurrentBytes").GetInt64(), "NoncurrentBytes");
                Check.Equal(0L, c.GetProperty("DeleteMarkerCount").GetInt64(), "DeleteMarkerCount");

                JsonElement list = await JsonAsync(await http.GetAsync("/v1.0/containers?prefix=" + name, ct), ct);
                Check.True(list.GetRawText().Contains("\"VersioningState\":\"Unversioned\"", StringComparison.Ordinal), "listed containers carry VersioningState");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestVersioningStateAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string path = "/v1.0/containers/" + name + "/versioning";
                Check.Equal("Unversioned", (await JsonAsync(await http.GetAsync(path, ct), ct)).GetProperty("State").GetString(), "starts unversioned");

                // Unversioned stays allowed until the container is versioned.
                HttpResponseMessage same = await http.PutAsync(path, Json("{\"State\":\"Unversioned\"}"), ct);
                Check.Equal(HttpStatusCode.OK, same.StatusCode, "Unversioned on an unversioned container is a no-op");

                await ExpectErrorAsync(await http.PutAsync(path, Json("{}"), ct), 400, "BadRequest", "State missing", ct);
                await ExpectErrorAsync(await http.PutAsync(path, Json("{\"State\":\"Sometimes\"}"), ct), 400, "BadRequest", "unknown state", ct);
                await ExpectErrorAsync(await http.PutAsync(path, Json("{\"State\":\"1\"}"), ct), 400, "BadRequest", "numeric state", ct);

                HttpResponseMessage enable = await http.PutAsync(path, Json("{\"State\":\"Enabled\"}"), ct);
                Check.Equal(HttpStatusCode.OK, enable.StatusCode, "enable");
                Check.Equal("Enabled", (await JsonAsync(enable, ct)).GetProperty("State").GetString(), "answers the new state");
                Check.Equal("Enabled", (await JsonAsync(await http.GetAsync(path, ct), ct)).GetProperty("State").GetString(), "reads Enabled");
                Check.Equal("Enabled", (await JsonAsync(await http.GetAsync("/v1.0/containers/" + name, ct), ct)).GetProperty("VersioningState").GetString(), "container record follows");

                Check.Equal("Enabled", (await JsonAsync(await http.PutAsync(path, Json("{\"State\":\"enabled\"}"), ct), ct)).GetProperty("State").GetString(), "case-insensitive, idempotent");

                HttpResponseMessage suspend = await http.PutAsync(path, Json("{\"State\":\"Suspended\"}"), ct);
                Check.Equal("Suspended", (await JsonAsync(suspend, ct)).GetProperty("State").GetString(), "suspend");

                await ExpectErrorAsync(await http.PutAsync(path, Json("{\"State\":\"Unversioned\"}"), ct), 400, "InvalidVersioningTransition", "no return to Unversioned", ct);
                Check.Equal("Suspended", (await JsonAsync(await http.GetAsync(path, ct), ct)).GetProperty("State").GetString(), "state unchanged after the refusal");

                Check.Equal("Enabled", (await JsonAsync(await http.PutAsync(path, Json("{\"State\":\"Enabled\"}"), ct), ct)).GetProperty("State").GetString(), "re-enable");

                await ExpectErrorAsync(await http.GetAsync("/v1.0/containers/no-such-container-vv/versioning", ct), 404, "NotFound", "missing container GET", ct);
                await ExpectErrorAsync(await http.PutAsync("/v1.0/containers/no-such-container-vv/versioning", Json("{\"State\":\"Enabled\"}"), ct), 404, "NotFound", "missing container PUT", ct);
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestRetentionAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string path = "/v1.0/containers/" + name + "/retention";
                JsonElement initial = await JsonAsync(await http.GetAsync(path, ct), ct);
                Check.Equal(JsonValueKind.Null, initial.GetProperty("NoncurrentVersionExpirationDays").ValueKind, "days null");
                Check.Equal(JsonValueKind.Null, initial.GetProperty("NewerNoncurrentVersions").ValueKind, "newer null");
                Check.False(initial.GetProperty("ExpiredObjectDeleteMarkerCleanup").GetBoolean(), "cleanup false");

                JsonElement set = await JsonAsync(await http.PutAsync(path, Json("{\"NoncurrentVersionExpirationDays\":30,\"NewerNoncurrentVersions\":5,\"ExpiredObjectDeleteMarkerCleanup\":true}"), ct), ct);
                Check.Equal(30, set.GetProperty("NoncurrentVersionExpirationDays").GetInt32(), "days stored");
                Check.Equal(5, set.GetProperty("NewerNoncurrentVersions").GetInt32(), "newer stored");
                Check.True(set.GetProperty("ExpiredObjectDeleteMarkerCleanup").GetBoolean(), "cleanup stored");

                JsonElement read = await JsonAsync(await http.GetAsync(path, ct), ct);
                Check.Equal(30, read.GetProperty("NoncurrentVersionExpirationDays").GetInt32(), "days read back");
                JsonElement record = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name, ct), ct);
                Check.Equal(5, record.GetProperty("NewerNoncurrentVersions").GetInt32(), "container record follows");

                // Bounds are inclusive.
                JsonElement bounds = await JsonAsync(await http.PutAsync(path, Json("{\"NoncurrentVersionExpirationDays\":36500,\"NewerNoncurrentVersions\":1}"), ct), ct);
                Check.Equal(36500, bounds.GetProperty("NoncurrentVersionExpirationDays").GetInt32(), "36500 accepted");
                Check.False(bounds.GetProperty("ExpiredObjectDeleteMarkerCleanup").GetBoolean(), "an absent boolean is false (PUT replaces)");

                JsonElement cleared = await JsonAsync(await http.PutAsync(path, Json("{\"NoncurrentVersionExpirationDays\":null,\"NewerNoncurrentVersions\":null,\"ExpiredObjectDeleteMarkerCleanup\":false}"), ct), ct);
                Check.Equal(JsonValueKind.Null, cleared.GetProperty("NoncurrentVersionExpirationDays").ValueKind, "null clears days");
                Check.Equal(JsonValueKind.Null, cleared.GetProperty("NewerNoncurrentVersions").ValueKind, "null clears newer");

                await ExpectErrorAsync(await http.PutAsync(path, Json("{\"NoncurrentVersionExpirationDays\":0}"), ct), 400, "BadRequest", "days 0", ct);
                await ExpectErrorAsync(await http.PutAsync(path, Json("{\"NoncurrentVersionExpirationDays\":36501}"), ct), 400, "BadRequest", "days 36501", ct);
                await ExpectErrorAsync(await http.PutAsync(path, Json("{\"NewerNoncurrentVersions\":0}"), ct), 400, "BadRequest", "newer 0", ct);
                await ExpectErrorAsync(await http.PutAsync(path, Json("{\"NewerNoncurrentVersions\":101}"), ct), 400, "BadRequest", "newer 101", ct);
                Check.Equal(JsonValueKind.Null, (await JsonAsync(await http.GetAsync(path, ct), ct)).GetProperty("NewerNoncurrentVersions").ValueKind, "a refused PUT changes nothing");

                await ExpectErrorAsync(await http.GetAsync("/v1.0/containers/no-such-container-vr/retention", ct), 404, "NotFound", "missing container", ct);
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestNullVersionReadsAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string obj = "/v1.0/containers/" + name + "/object?key=doc.txt";
                HttpResponseMessage write = await http.PutAsync(obj, new ByteArrayContent(Encoding.UTF8.GetBytes("hello")), ct);
                Check.Equal(HttpStatusCode.Created, write.StatusCode, "written");
                Check.Equal("null", Header(write, "x-pepperx-version-id"), "write header names the null version");
                Check.Equal("null", (await JsonAsync(write, ct)).GetProperty("VersionId").GetString(), "write body VersionId");

                HttpResponseMessage json = await http.PostAsync("/v1.0/containers/" + name + "/object?key=env.txt", Json("{\"DataBase64\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("x")) + "\"}"), ct);
                Check.Equal("null", Header(json, "x-pepperx-version-id"), "JSON write header");

                HttpResponseMessage current = await http.GetAsync(obj, ct);
                Check.Equal("null", Header(current, "x-pepperx-version-id"), "read header");

                HttpResponseMessage byVersion = await http.GetAsync(obj + "&versionId=null", ct);
                Check.Equal(HttpStatusCode.OK, byVersion.StatusCode, "read the null version");
                Check.Equal("hello", await byVersion.Content.ReadAsStringAsync(ct), "its bytes");
                Check.Equal("null", Header(byVersion, "x-pepperx-version-id"), "version header");

                using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, obj + "&versionId=null"))
                using (HttpResponseMessage response = await http.SendAsync(head, ct))
                {
                    Check.Equal(HttpStatusCode.OK, response.StatusCode, "HEAD the null version");
                    Check.Equal("null", Header(response, "x-pepperx-version-id"), "HEAD version header");
                    Check.Equal(5L, response.Content.Headers.ContentLength ?? -1, "HEAD length");
                }

                HttpResponseMessage metaResponse = await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=doc.txt&versionId=null", ct);
                Check.Equal("null", Header(metaResponse, "x-pepperx-version-id"), "metadata header");
                JsonElement meta = await JsonAsync(metaResponse, ct);
                Check.Equal("null", meta.GetProperty("VersionId").GetString(), "metadata VersionId");
                Check.True(meta.GetProperty("IsLatest").GetBoolean(), "metadata IsLatest");
                Check.False(meta.GetProperty("IsDeleteMarker").GetBoolean(), "metadata IsDeleteMarker");

                JsonElement currentMeta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=doc.txt", ct), ct);
                Check.Equal("null", currentMeta.GetProperty("VersionId").GetString(), "current metadata VersionId");

                // Tags and metadata change on the current version, which versionId may name.
                HttpResponseMessage update = await http.PutAsync("/v1.0/containers/" + name + "/object/metadata?key=doc.txt&versionId=null", Json("{\"Tags\":{\"a\":\"1\"}}"), ct);
                Check.Equal(HttpStatusCode.OK, update.StatusCode, "metadata update on the null version");
                Check.Equal("null", Header(update, "x-pepperx-version-id"), "metadata update header");
                JsonElement tagged = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=doc.txt", ct), ct);
                Check.Equal("1", tagged.GetProperty("Tags").GetProperty("a").GetString(), "tag applied");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestUnknownVersionAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string unknown = VersionIdGenerator.Generate();
                string obj = "/v1.0/containers/" + name + "/object?key=doc.txt";
                await http.PutAsync(obj, new ByteArrayContent(Encoding.UTF8.GetBytes("hello")), ct);

                await ExpectErrorAsync(await http.GetAsync(obj + "&versionId=" + unknown, ct), 404, "NoSuchVersion", "GET unknown version", ct);
                await ExpectErrorAsync(await http.GetAsync("/v1.0/containers/" + name + "/object?key=absent&versionId=null", ct), 404, "NoSuchVersion", "GET a missing key's null version", ct);
                await ExpectErrorAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=doc.txt&versionId=" + unknown, ct), 404, "NoSuchVersion", "metadata unknown version", ct);
                await ExpectErrorAsync(await http.PutAsync("/v1.0/containers/" + name + "/object/metadata?key=doc.txt&versionId=" + unknown, Json("{}"), ct), 404, "NoSuchVersion", "metadata update unknown version", ct);
                using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, obj + "&versionId=" + unknown))
                using (HttpResponseMessage response = await http.SendAsync(head, ct))
                {
                    Check.Equal(HttpStatusCode.NotFound, response.StatusCode, "HEAD unknown version");
                }

                foreach (string bad in new[] { "latest", "ABCDEFGHIJKLMNOPQRSTUVWXYZ012345", "0123" })
                {
                    await ExpectErrorAsync(await http.GetAsync(obj + "&versionId=" + bad, ct), 400, "BadRequest", "malformed version ID " + bad, ct);
                }

                // The object is untouched.
                Check.Equal("hello", await (await http.GetAsync(obj, ct)).Content.ReadAsStringAsync(ct), "still readable");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestVersionListingAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                foreach (string key in new[] { "logs/a.txt", "logs/b.txt", "logs/2026/c.txt", "top.txt" })
                {
                    await http.PutAsync("/v1.0/containers/" + name + "/object?key=" + Uri.EscapeDataString(key), new ByteArrayContent(Encoding.UTF8.GetBytes("v-" + key)), ct);
                }

                string versions = "/v1.0/containers/" + name + "/versions";
                HttpResponseMessage all = await http.GetAsync(versions, ct);
                string raw = await all.Content.ReadAsStringAsync(ct);
                JsonElement page = JsonDocument.Parse(raw).RootElement.Clone();
                foreach (string member in new[] { "Prefix", "Delimiter", "KeyMarker", "VersionIdMarker", "NextKeyMarker", "NextVersionIdMarker", "MaxResults", "IsTruncated", "CommonPrefixes", "Versions" })
                {
                    Check.True(page.TryGetProperty(member, out _), "page has " + member);
                }
                Check.Equal("Versions", page.EnumerateObject().Last().Name, "Versions is the last member");
                Check.Equal(1000, page.GetProperty("MaxResults").GetInt32(), "default MaxResults");
                Check.False(page.GetProperty("IsTruncated").GetBoolean(), "one page");
                List<string> keys = page.GetProperty("Versions").EnumerateArray().Select(v => v.GetProperty("Key").GetString()!).ToList();
                Check.Equal("logs/2026/c.txt,logs/a.txt,logs/b.txt,top.txt", String.Join(",", keys), "key order");

                JsonElement first = page.GetProperty("Versions")[1];
                Check.Equal("null", first.GetProperty("VersionId").GetString(), "null version");
                Check.True(first.GetProperty("IsLatest").GetBoolean(), "latest");
                Check.False(first.GetProperty("IsDeleteMarker").GetBoolean(), "not a marker");
                Check.Equal(("v-logs/a.txt").Length, first.GetProperty("SizeBytes").GetInt32(), "SizeBytes");
                Check.Equal(32, first.GetProperty("Etag").GetString()!.Length, "Etag is the MD5");
                Check.Equal("String", first.GetProperty("ValueType").GetString(), "ValueType");
                Check.Equal(JsonValueKind.String, first.GetProperty("CreatedUtc").ValueKind, "CreatedUtc");
                Check.Equal(JsonValueKind.Null, first.GetProperty("NoncurrentSinceUtc").ValueKind, "NoncurrentSinceUtc null");

                JsonElement folder = await JsonAsync(await http.GetAsync(versions + "?prefix=logs/&delimiter=/", ct), ct);
                Check.Equal("logs/", folder.GetProperty("Prefix").GetString(), "Prefix echoed");
                Check.Equal("/", folder.GetProperty("Delimiter").GetString(), "Delimiter echoed");
                Check.Equal("logs/2026/", String.Join(",", folder.GetProperty("CommonPrefixes").EnumerateArray().Select(p => p.GetString())), "common prefix");
                Check.Equal(2, folder.GetProperty("Versions").GetArrayLength(), "two keys directly under logs/");

                // Paging by markers.
                JsonElement p1 = await JsonAsync(await http.GetAsync(versions + "?maxResults=2", ct), ct);
                Check.True(p1.GetProperty("IsTruncated").GetBoolean(), "page 1 truncated");
                Check.Equal(2, p1.GetProperty("Versions").GetArrayLength(), "page 1 size");
                string nextKey = p1.GetProperty("NextKeyMarker").GetString()!;
                string nextVersion = p1.GetProperty("NextVersionIdMarker").GetString()!;
                Check.Equal("logs/a.txt", nextKey, "NextKeyMarker");
                JsonElement p2 = await JsonAsync(await http.GetAsync(versions + "?maxResults=2&keyMarker=" + Uri.EscapeDataString(nextKey) + "&versionIdMarker=" + nextVersion, ct), ct);
                Check.Equal("logs/b.txt,top.txt", String.Join(",", p2.GetProperty("Versions").EnumerateArray().Select(v => v.GetProperty("Key").GetString())), "page 2");
                Check.Equal(nextKey, p2.GetProperty("KeyMarker").GetString(), "KeyMarker echoed");

                // The POST form.
                JsonElement posted = await JsonAsync(await http.PostAsync(versions + "/enumerate", Json("{\"Prefix\":\"logs/\",\"MaxResults\":2}"), ct), ct);
                Check.Equal(2, posted.GetProperty("Versions").GetArrayLength(), "enumerate page");
                Check.Equal(2, posted.GetProperty("MaxResults").GetInt32(), "enumerate MaxResults");
                Check.True(posted.GetProperty("IsTruncated").GetBoolean(), "enumerate truncated");
                JsonElement emptyBody = await JsonAsync(await http.PostAsync(versions + "/enumerate", Json("{}"), ct), ct);
                Check.Equal(4, emptyBody.GetProperty("Versions").GetArrayLength(), "enumerate with an empty query");

                await ExpectErrorAsync(await http.GetAsync(versions + "?maxResults=0", ct), 400, "BadRequest", "maxResults 0", ct);
                await ExpectErrorAsync(await http.GetAsync(versions + "?maxResults=1001", ct), 400, "BadRequest", "maxResults 1001", ct);
                await ExpectErrorAsync(await http.GetAsync(versions + "?maxResults=ten", ct), 400, "BadRequest", "maxResults not a number", ct);
                await ExpectErrorAsync(await http.GetAsync(versions + "?versionIdMarker=null", ct), 400, "BadRequest", "versionIdMarker without keyMarker", ct);
                await ExpectErrorAsync(await http.PostAsync(versions + "/enumerate", Json("{\"MaxResults\":5000}"), ct), 400, "BadRequest", "enumerate MaxResults 5000", ct);
                await ExpectErrorAsync(await http.GetAsync("/v1.0/containers/no-such-container-vl/versions", ct), 404, "NotFound", "missing container", ct);
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestNullVersionDeleteAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string obj = "/v1.0/containers/" + name + "/object?key=";
                await http.PutAsync(obj + "a", new ByteArrayContent(Encoding.UTF8.GetBytes("a")), ct);
                await http.PutAsync(obj + "b", new ByteArrayContent(Encoding.UTF8.GetBytes("b")), ct);

                await ExpectErrorAsync(await http.DeleteAsync(obj + "a&versionId=" + VersionIdGenerator.Generate(), ct), 404, "NoSuchVersion", "unknown version", ct);
                Check.Equal(HttpStatusCode.OK, (await http.GetAsync(obj + "a", ct)).StatusCode, "nothing deleted");

                HttpResponseMessage byVersion = await http.DeleteAsync(obj + "a&versionId=null", ct);
                Check.Equal(HttpStatusCode.NoContent, byVersion.StatusCode, "delete the null version");
                Check.Equal("null", Header(byVersion, "x-pepperx-version-id"), "names the null version");
                Check.Equal(null, Header(byVersion, "x-pepperx-delete-marker"), "no delete marker in an unversioned container");
                Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(obj + "a", ct)).StatusCode, "gone");

                HttpResponseMessage plain = await http.DeleteAsync(obj + "b", ct);
                Check.Equal(HttpStatusCode.NoContent, plain.StatusCode, "plain delete");
                Check.Equal("null", Header(plain, "x-pepperx-version-id"), "plain delete names the null version");
                Check.Equal(null, Header(plain, "x-pepperx-delete-marker"), "no marker");

                await ExpectErrorAsync(await http.DeleteAsync(obj + "b", ct), 404, "NotFound", "second delete", ct);
                await ExpectErrorAsync(await http.DeleteAsync(obj + "b&versionId=null", ct), 404, "NoSuchVersion", "second delete by version", ct);
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestRestoreValidationAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                await http.PutAsync("/v1.0/containers/" + name + "/object?key=k", new ByteArrayContent(Encoding.UTF8.GetBytes("k")), ct);
                string restore = "/v1.0/containers/" + name + "/object/restore?key=k";
                await ExpectErrorAsync(await http.PostAsync(restore, null, ct), 400, "BadRequest", "versionId required", ct);
                await ExpectErrorAsync(await http.PostAsync(restore + "&versionId=bogus", null, ct), 400, "BadRequest", "malformed versionId", ct);
                await ExpectErrorAsync(await http.PostAsync(restore + "&versionId=" + VersionIdGenerator.Generate(), null, ct), 404, "NoSuchVersion", "unknown version", ct);
                await ExpectErrorAsync(await http.PostAsync("/v1.0/containers/" + name + "/object/restore?key=absent&versionId=null", null, ct), 404, "NoSuchVersion", "missing key", ct);
                await ExpectErrorAsync(await http.PostAsync("/v1.0/containers/" + name + "/object/restore?versionId=null", null, ct), 400, "BadRequest", "key required", ct);
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestAdminStatsAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                JsonElement stats = await JsonAsync(await http.GetAsync("/v1.0/admin/stats", ct), ct);
                JsonElement? mine = null;
                foreach (JsonElement c in stats.GetProperty("Containers").EnumerateArray())
                {
                    if (c.GetProperty("Name").GetString() == name) mine = c;
                }
                Check.True(mine.HasValue, "container listed");
                Check.Equal(0L, mine!.Value.GetProperty("NoncurrentVersionCount").GetInt64(), "NoncurrentVersionCount");
                Check.Equal(0L, mine.Value.GetProperty("NoncurrentBytes").GetInt64(), "NoncurrentBytes");
                Check.Equal(0L, mine.Value.GetProperty("DeleteMarkerCount").GetInt64(), "DeleteMarkerCount");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestOpenApiAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string doc = await (await http.GetAsync("/openapi.json", ct)).Content.ReadAsStringAsync(ct);
            foreach (string expected in new[]
            {
                "/v1.0/containers/{container}/versioning", "/v1.0/containers/{container}/retention", "/v1.0/containers/{container}/versions",
                "/v1.0/containers/{container}/versions/enumerate", "/v1.0/containers/{container}/object/restore",
                "\"VersionPage\"", "\"VersioningState\"", "\"Retention\"", "\"RestoreVersionResult\"", "\"VersionListRequest\"",
                "versionId", "x-pepperx-version-id", "x-pepperx-delete-marker", "InvalidVersioningTransition", "NoSuchVersion", "IncludeVersions"
            })
            {
                Check.True(doc.Contains(expected, StringComparison.Ordinal), "OpenAPI mentions " + expected);
            }
        }

        #endregion

        #region WebSockets

        private static async Task WsVersioningAndRetentionAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    JsonElement read = await WsAsync(ws, new { RequestId = "1", Operation = "ContainerVersioningRead", Container = name }, ct);
                    Check.Equal("Unversioned", read.GetProperty("Result").GetProperty("State").GetString(), "ContainerVersioningRead");

                    JsonElement enable = await WsAsync(ws, new { RequestId = "2", Operation = "ContainerVersioningUpdate", Container = name, Body = new { State = "Enabled" } }, ct);
                    Check.Equal(200, enable.GetProperty("StatusCode").GetInt32(), "update status");
                    Check.Equal("Enabled", enable.GetProperty("Result").GetProperty("State").GetString(), "Enabled");

                    JsonElement refused = await WsAsync(ws, new { RequestId = "3", Operation = "ContainerVersioningUpdate", Container = name, Body = new { State = "Unversioned" } }, ct);
                    Check.Equal(400, refused.GetProperty("StatusCode").GetInt32(), "refused status");
                    Check.Equal("InvalidVersioningTransition", refused.GetProperty("Error").GetProperty("Error").GetString(), "error code");

                    JsonElement bad = await WsAsync(ws, new { RequestId = "4", Operation = "ContainerVersioningUpdate", Container = name, Body = new { State = "Nope" } }, ct);
                    Check.Equal(400, bad.GetProperty("StatusCode").GetInt32(), "unknown state");

                    JsonElement retention = await WsAsync(ws, new { RequestId = "5", Operation = "ContainerRetentionRead", Container = name }, ct);
                    Check.Equal(JsonValueKind.Null, retention.GetProperty("Result").GetProperty("NoncurrentVersionExpirationDays").ValueKind, "retention read");

                    JsonElement set = await WsAsync(ws, new { RequestId = "6", Operation = "ContainerRetentionUpdate", Container = name, Body = new { NoncurrentVersionExpirationDays = 7, NewerNoncurrentVersions = 3, ExpiredObjectDeleteMarkerCleanup = true } }, ct);
                    Check.Equal(7, set.GetProperty("Result").GetProperty("NoncurrentVersionExpirationDays").GetInt32(), "days stored");
                    Check.Equal(3, set.GetProperty("Result").GetProperty("NewerNoncurrentVersions").GetInt32(), "newer stored");
                    Check.True(set.GetProperty("Result").GetProperty("ExpiredObjectDeleteMarkerCleanup").GetBoolean(), "cleanup stored");

                    JsonElement range = await WsAsync(ws, new { RequestId = "7", Operation = "ContainerRetentionUpdate", Container = name, Body = new { NewerNoncurrentVersions = 500 } }, ct);
                    Check.Equal(400, range.GetProperty("StatusCode").GetInt32(), "out of range");

                    JsonElement missing = await WsAsync(ws, new { RequestId = "8", Operation = "ContainerVersioningRead", Container = "no-such-container-wv" }, ct);
                    Check.Equal(404, missing.GetProperty("StatusCode").GetInt32(), "missing container");
                }

                JsonElement record = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name, ct), ct);
                Check.Equal("Enabled", record.GetProperty("VersioningState").GetString(), "visible over REST");
                Check.Equal(7, record.GetProperty("NoncurrentVersionExpirationDays").GetInt32(), "retention visible over REST");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task WsNullVersionAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("ws-v"));
                    JsonElement write = await WsAsync(ws, new { RequestId = "w", Operation = "ObjectWrite", Container = name, Key = "k", Body = new { DataBase64 = payload } }, ct);
                    Check.Equal("null", write.GetProperty("Result").GetProperty("VersionId").GetString(), "write VersionId");

                    JsonElement read = await WsAsync(ws, new { RequestId = "r", Operation = "ObjectRead", Container = name, Key = "k", VersionId = "null" }, ct);
                    Check.Equal(200, read.GetProperty("StatusCode").GetInt32(), "read the null version");
                    Check.Equal("null", read.GetProperty("Result").GetProperty("VersionId").GetString(), "read VersionId");
                    Check.Equal(payload, read.GetProperty("DataBase64").GetString(), "read bytes");

                    JsonElement current = await WsAsync(ws, new { RequestId = "r2", Operation = "ObjectRead", Container = name, Key = "k" }, ct);
                    Check.Equal("null", current.GetProperty("Result").GetProperty("VersionId").GetString(), "current read VersionId");

                    JsonElement unknown = await WsAsync(ws, new { RequestId = "r3", Operation = "ObjectRead", Container = name, Key = "k", VersionId = VersionIdGenerator.Generate() }, ct);
                    Check.Equal(404, unknown.GetProperty("StatusCode").GetInt32(), "unknown version");
                    Check.Equal("NoSuchVersion", unknown.GetProperty("Error").GetProperty("Error").GetString(), "NoSuchVersion");

                    JsonElement malformed = await WsAsync(ws, new { RequestId = "r4", Operation = "ObjectRead", Container = name, Key = "k", VersionId = "nope" }, ct);
                    Check.Equal(400, malformed.GetProperty("StatusCode").GetInt32(), "malformed version");

                    JsonElement meta = await WsAsync(ws, new { RequestId = "m", Operation = "ObjectReadMetadata", Container = name, Key = "k", VersionId = "null" }, ct);
                    Check.Equal("null", meta.GetProperty("Result").GetProperty("VersionId").GetString(), "metadata VersionId");
                    Check.True(meta.GetProperty("Result").GetProperty("IsLatest").GetBoolean(), "metadata IsLatest");

                    JsonElement metaUnknown = await WsAsync(ws, new { RequestId = "m2", Operation = "ObjectReadMetadata", Container = name, Key = "k", VersionId = VersionIdGenerator.Generate() }, ct);
                    Check.Equal(404, metaUnknown.GetProperty("StatusCode").GetInt32(), "metadata unknown version");

                    JsonElement delUnknown = await WsAsync(ws, new { RequestId = "d1", Operation = "ObjectDelete", Container = name, Key = "k", VersionId = VersionIdGenerator.Generate() }, ct);
                    Check.Equal(404, delUnknown.GetProperty("StatusCode").GetInt32(), "delete unknown version");
                    Check.Equal("NoSuchVersion", delUnknown.GetProperty("Error").GetProperty("Error").GetString(), "delete NoSuchVersion");

                    JsonElement del = await WsAsync(ws, new { RequestId = "d2", Operation = "ObjectDelete", Container = name, Key = "k", VersionId = "null" }, ct);
                    Check.Equal(204, del.GetProperty("StatusCode").GetInt32(), "delete the null version");
                    Check.True(del.GetProperty("Result").GetProperty("Deleted").GetBoolean(), "Deleted");
                    Check.Equal("null", del.GetProperty("Result").GetProperty("VersionId").GetString(), "delete VersionId");
                    Check.False(del.GetProperty("Result").GetProperty("DeleteMarkerCreated").GetBoolean(), "no marker");

                    await WsAsync(ws, new { RequestId = "w2", Operation = "ObjectWrite", Container = name, Key = "k2", Body = new { DataBase64 = payload } }, ct);
                    JsonElement plain = await WsAsync(ws, new { RequestId = "d3", Operation = "ObjectDelete", Container = name, Key = "k2" }, ct);
                    Check.Equal(204, plain.GetProperty("StatusCode").GetInt32(), "plain delete");
                    Check.Equal("null", plain.GetProperty("Result").GetProperty("VersionId").GetString(), "plain delete VersionId");
                }
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task WsVersionListAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                foreach (string key in new[] { "a", "ab", "b/c" })
                {
                    await http.PutAsync("/v1.0/containers/" + name + "/object?key=" + Uri.EscapeDataString(key), new ByteArrayContent(Encoding.UTF8.GetBytes(key)), ct);
                }

                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    JsonElement all = await WsAsync(ws, new { RequestId = "l1", Operation = "ObjectVersionList", Container = name }, ct);
                    Check.Equal(3, all.GetProperty("Result").GetProperty("Versions").GetArrayLength(), "every version");

                    JsonElement folder = await WsAsync(ws, new { RequestId = "l2", Operation = "ObjectVersionList", Container = name, Body = new { Delimiter = "/", MaxResults = 10 } }, ct);
                    Check.Equal("b/", folder.GetProperty("Result").GetProperty("CommonPrefixes")[0].GetString(), "common prefix");
                    Check.Equal(10, folder.GetProperty("Result").GetProperty("MaxResults").GetInt32(), "MaxResults echoed");

                    // One key's history: "a" and not "ab".
                    JsonElement one = await WsAsync(ws, new { RequestId = "l3", Operation = "ObjectVersionList", Container = name, Key = "a" }, ct);
                    JsonElement versions = one.GetProperty("Result").GetProperty("Versions");
                    Check.Equal(1, versions.GetArrayLength(), "only the key");
                    Check.Equal("a", versions[0].GetProperty("Key").GetString(), "the key");
                    Check.False(one.GetProperty("Result").GetProperty("IsTruncated").GetBoolean(), "complete");

                    JsonElement bad = await WsAsync(ws, new { RequestId = "l4", Operation = "ObjectVersionList", Container = name, Body = new { MaxResults = 0 } }, ct);
                    Check.Equal(400, bad.GetProperty("StatusCode").GetInt32(), "MaxResults 0");

                    JsonElement noVersion = await WsAsync(ws, new { RequestId = "r1", Operation = "ObjectVersionRestore", Container = name, Key = "a" }, ct);
                    Check.Equal(400, noVersion.GetProperty("StatusCode").GetInt32(), "restore needs VersionId");

                    JsonElement unknown = await WsAsync(ws, new { RequestId = "r2", Operation = "ObjectVersionRestore", Container = name, Key = "a", VersionId = VersionIdGenerator.Generate() }, ct);
                    Check.Equal(404, unknown.GetProperty("StatusCode").GetInt32(), "restore unknown version");
                    Check.Equal("NoSuchVersion", unknown.GetProperty("Error").GetProperty("Error").GetString(), "NoSuchVersion");
                }
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        #endregion

        #region MCP

        private static async Task McpVersioningAndRetentionAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                JsonElement read = await ToolAsync("pepperx_container_read", "{\"container\":\"" + name + "\"}", ct);
                Check.Equal("Unversioned", read.GetProperty("VersioningState").GetString(), "container_read VersioningState");
                Check.True(read.TryGetProperty("NoncurrentVersionExpirationDays", out _), "container_read carries retention");
                Check.True(read.TryGetProperty("DeleteMarkerCount", out _), "container_read carries counters");

                JsonElement enabled = await ToolAsync("pepperx_container_set_versioning", "{\"container\":\"" + name + "\",\"state\":\"Enabled\"}", ct);
                Check.Equal("Enabled", enabled.GetProperty("State").GetString(), "set_versioning");

                string refused = await McpProtocolSuite.CallToolAsync("pepperx_container_set_versioning", "{\"container\":\"" + name + "\",\"state\":\"Unversioned\"}", ct);
                Check.True(IsToolError(refused), "Unversioned refused by schema or service: " + refused);

                string missingState = await McpProtocolSuite.CallToolAsync("pepperx_container_set_versioning", "{\"container\":\"" + name + "\"}", ct);
                Check.True(IsToolError(missingState), "state required");

                JsonElement suspended = await ToolAsync("pepperx_container_set_versioning", "{\"container\":\"" + name + "\",\"state\":\"Suspended\"}", ct);
                Check.Equal("Suspended", suspended.GetProperty("State").GetString(), "suspend");

                JsonElement retention = await ToolAsync("pepperx_container_set_retention", "{\"container\":\"" + name + "\",\"noncurrentVersionExpirationDays\":30,\"newerNoncurrentVersions\":2,\"expiredObjectDeleteMarkerCleanup\":true}", ct);
                Check.Equal(30, retention.GetProperty("NoncurrentVersionExpirationDays").GetInt32(), "days");
                Check.Equal(2, retention.GetProperty("NewerNoncurrentVersions").GetInt32(), "newer");
                Check.True(retention.GetProperty("ExpiredObjectDeleteMarkerCleanup").GetBoolean(), "cleanup");

                JsonElement cleared = await ToolAsync("pepperx_container_set_retention", "{\"container\":\"" + name + "\",\"noncurrentVersionExpirationDays\":null}", ct);
                Check.Equal(JsonValueKind.Null, cleared.GetProperty("NoncurrentVersionExpirationDays").ValueKind, "null clears");
                Check.Equal(JsonValueKind.Null, cleared.GetProperty("NewerNoncurrentVersions").ValueKind, "omitted clears (replace)");

                string range = await McpProtocolSuite.CallToolAsync("pepperx_container_set_retention", "{\"container\":\"" + name + "\",\"newerNoncurrentVersions\":101}", ct);
                Check.True(IsToolError(range), "out of range refused");

                JsonElement after = await ToolAsync("pepperx_container_read", "{\"container\":\"" + name + "\"}", ct);
                Check.Equal("Suspended", after.GetProperty("VersioningState").GetString(), "container_read follows");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task McpNullVersionAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("mcp-v"));
                JsonElement write = await ToolAsync("pepperx_object_write", "{\"container\":\"" + name + "\",\"key\":\"k\",\"dataBase64\":\"" + payload + "\"}", ct);
                Check.Equal("null", write.GetProperty("VersionId").GetString(), "write VersionId");

                JsonElement read = await ToolAsync("pepperx_object_read", "{\"container\":\"" + name + "\",\"key\":\"k\",\"versionId\":\"null\"}", ct);
                Check.Equal(payload, read.GetProperty("DataBase64").GetString(), "read the null version");
                Check.Equal("null", read.GetProperty("VersionId").GetString(), "read VersionId");

                string unknown = await McpProtocolSuite.CallToolAsync("pepperx_object_read", "{\"container\":\"" + name + "\",\"key\":\"k\",\"versionId\":\"" + VersionIdGenerator.Generate() + "\"}", ct);
                Check.True(IsToolError(unknown) && unknown.Contains("NoSuchVersion", StringComparison.Ordinal), "unknown version: " + unknown);

                JsonElement meta = await ToolAsync("pepperx_object_read_metadata", "{\"container\":\"" + name + "\",\"key\":\"k\",\"versionId\":\"null\"}", ct);
                Check.Equal("null", meta.GetProperty("VersionId").GetString(), "metadata VersionId");
                Check.False(meta.GetProperty("IsDeleteMarker").GetBoolean(), "metadata IsDeleteMarker");

                JsonElement page = await ToolAsync("pepperx_object_versions", "{\"container\":\"" + name + "\",\"key\":\"k\"}", ct);
                Check.Equal(1, page.GetProperty("Versions").GetArrayLength(), "one version");
                Check.Equal("null", page.GetProperty("Versions")[0].GetProperty("VersionId").GetString(), "the null version");
                Check.True(page.GetProperty("Versions")[0].GetProperty("IsLatest").GetBoolean(), "latest");

                JsonElement paged = await ToolAsync("pepperx_object_versions", "{\"container\":\"" + name + "\",\"prefix\":\"\",\"maxResults\":1}", ct);
                Check.Equal(1, paged.GetProperty("MaxResults").GetInt32(), "maxResults");

                string restoreUnknown = await McpProtocolSuite.CallToolAsync("pepperx_object_restore_version", "{\"container\":\"" + name + "\",\"key\":\"k\",\"versionId\":\"" + VersionIdGenerator.Generate() + "\"}", ct);
                Check.True(IsToolError(restoreUnknown) && restoreUnknown.Contains("NoSuchVersion", StringComparison.Ordinal), "restore unknown version: " + restoreUnknown);
                Check.True(IsToolError(await McpProtocolSuite.CallToolAsync("pepperx_object_restore_version", "{\"container\":\"" + name + "\",\"key\":\"k\"}", ct)), "restore needs versionId");

                string delUnknown = await McpProtocolSuite.CallToolAsync("pepperx_object_delete", "{\"container\":\"" + name + "\",\"key\":\"k\",\"versionId\":\"" + VersionIdGenerator.Generate() + "\"}", ct);
                Check.True(IsToolError(delUnknown) && delUnknown.Contains("NoSuchVersion", StringComparison.Ordinal), "delete unknown version: " + delUnknown);

                JsonElement del = await ToolAsync("pepperx_object_delete", "{\"container\":\"" + name + "\",\"key\":\"k\",\"versionId\":\"null\"}", ct);
                Check.True(del.GetProperty("Deleted").GetBoolean(), "deleted");
                Check.Equal("null", del.GetProperty("VersionId").GetString(), "delete VersionId");
                Check.False(del.GetProperty("DeleteMarkerCreated").GetBoolean(), "no marker");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task McpSchemasAsync(CancellationToken ct)
        {
            string list = await McpProtocolSuite.ToolsListAsync(ct);
            JsonElement root = ParseRpc(list);
            Dictionary<string, JsonElement> tools = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonElement tool in root.GetProperty("result").GetProperty("tools").EnumerateArray()) tools[tool.GetProperty("name").GetString()!] = tool;

            Dictionary<string, string[]> expected = new Dictionary<string, string[]>
            {
                { "pepperx_container_set_versioning", new[] { "container", "state" } },
                { "pepperx_container_set_retention", new[] { "container", "noncurrentVersionExpirationDays", "newerNoncurrentVersions", "expiredObjectDeleteMarkerCleanup" } },
                { "pepperx_object_versions", new[] { "container", "key", "keyBase64", "prefix", "delimiter", "keyMarker", "versionIdMarker", "maxResults" } },
                { "pepperx_object_restore_version", new[] { "container", "key", "keyBase64", "versionId" } },
                { "pepperx_object_read", new[] { "versionId" } },
                { "pepperx_object_read_metadata", new[] { "versionId" } },
                { "pepperx_object_delete", new[] { "versionId" } },
                { "pepperx_object_update_metadata", new[] { "versionId" } },
                { "pepperx_backup_create", new[] { "includeVersions" } }
            };
            foreach (KeyValuePair<string, string[]> tool in expected)
            {
                Check.True(tools.ContainsKey(tool.Key), "tool listed: " + tool.Key);
                JsonElement properties = tools[tool.Key].GetProperty("inputSchema").GetProperty("properties");
                foreach (string argument in tool.Value) Check.True(properties.TryGetProperty(argument, out _), tool.Key + " declares " + argument);
            }

            string required = tools["pepperx_object_restore_version"].GetProperty("inputSchema").GetProperty("required").GetRawText();
            Check.True(required.Contains("versionId", StringComparison.Ordinal), "restore requires versionId");
            string state = tools["pepperx_container_set_versioning"].GetProperty("inputSchema").GetProperty("properties").GetProperty("state").GetRawText();
            Check.True(state.Contains("Enabled", StringComparison.Ordinal) && state.Contains("Suspended", StringComparison.Ordinal), "state enumerates Enabled and Suspended");
        }

        #endregion

        #region Versioned (needs the engine, V1 to V3)

        private static async Task VersionedRestLifecycleAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                await http.PutAsync("/v1.0/containers/" + name + "/versioning", Json("{\"State\":\"Enabled\"}"), ct);
                string obj = "/v1.0/containers/" + name + "/object?key=doc.txt";

                HttpResponseMessage w1 = await http.PutAsync(obj, new ByteArrayContent(Encoding.UTF8.GetBytes("one")), ct);
                Check.Equal(HttpStatusCode.Created, w1.StatusCode, "first write");
                string v1 = Header(w1, "x-pepperx-version-id")!;
                Check.True(VersionIdGenerator.IsValid(v1), "first write has a generated version ID: " + v1);
                Check.Equal(v1, (await JsonAsync(w1, ct)).GetProperty("VersionId").GetString(), "body VersionId matches the header");

                HttpResponseMessage w2 = await http.PutAsync(obj, new ByteArrayContent(Encoding.UTF8.GetBytes("two")), ct);
                string v2 = Header(w2, "x-pepperx-version-id")!;
                Check.True(VersionIdGenerator.IsValid(v2) && String.CompareOrdinal(v2, v1) > 0, "second version is newer");

                JsonElement page = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/versions?prefix=doc.txt", ct), ct);
                JsonElement versions = page.GetProperty("Versions");
                Check.Equal(2, versions.GetArrayLength(), "two versions");
                Check.Equal(v2, versions[0].GetProperty("VersionId").GetString(), "newest first");
                Check.True(versions[0].GetProperty("IsLatest").GetBoolean(), "newest is latest");
                Check.False(versions[1].GetProperty("IsLatest").GetBoolean(), "older is not latest");
                Check.Equal(JsonValueKind.String, versions[1].GetProperty("NoncurrentSinceUtc").ValueKind, "older has NoncurrentSinceUtc");

                HttpResponseMessage old = await http.GetAsync(obj + "&versionId=" + v1, ct);
                Check.Equal("one", await old.Content.ReadAsStringAsync(ct), "read the noncurrent version");
                Check.Equal(v1, Header(old, "x-pepperx-version-id"), "its version header");
                Check.Equal("two", await (await http.GetAsync(obj, ct)).Content.ReadAsStringAsync(ct), "current is the second");
                JsonElement oldMeta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=doc.txt&versionId=" + v1, ct), ct);
                Check.False(oldMeta.GetProperty("IsLatest").GetBoolean(), "noncurrent metadata IsLatest false");

                // A delete leaves a marker.
                HttpResponseMessage del = await http.DeleteAsync(obj, ct);
                Check.Equal(HttpStatusCode.NoContent, del.StatusCode, "delete");
                Check.Equal("true", Header(del, "x-pepperx-delete-marker"), "delete marker header");
                string marker = Header(del, "x-pepperx-version-id")!;
                Check.True(VersionIdGenerator.IsValid(marker), "marker version ID");
                Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(obj, ct)).StatusCode, "current read 404");

                HttpResponseMessage markerRead = await http.GetAsync(obj + "&versionId=" + marker, ct);
                Check.Equal(405, (int)markerRead.StatusCode, "a marker read is 405");
                Check.Equal("true", Header(markerRead, "x-pepperx-delete-marker"), "405 carries the marker header");
                Check.Equal("MethodNotAllowed", (await JsonAsync(markerRead, ct)).GetProperty("Error").GetString(), "MethodNotAllowed");
                using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, obj + "&versionId=" + marker))
                using (HttpResponseMessage response = await http.SendAsync(head, ct))
                {
                    Check.Equal(405, (int)response.StatusCode, "HEAD of a marker is 405");
                    Check.Equal("true", Header(response, "x-pepperx-delete-marker"), "HEAD marker header");
                }
                JsonElement markerMeta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=doc.txt&versionId=" + marker, ct), ct);
                Check.True(markerMeta.GetProperty("IsDeleteMarker").GetBoolean(), "marker metadata");
                await ExpectErrorAsync(await http.PostAsync("/v1.0/containers/" + name + "/object/restore?key=doc.txt&versionId=" + marker, null, ct), 405, "MethodNotAllowed", "a marker cannot be restored", ct);

                JsonElement container = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name, ct), ct);
                Check.Equal(1L, container.GetProperty("DeleteMarkerCount").GetInt64(), "DeleteMarkerCount");
                Check.Equal(2L, container.GetProperty("NoncurrentVersionCount").GetInt64(), "NoncurrentVersionCount");

                // Restore the first version.
                HttpResponseMessage restore = await http.PostAsync("/v1.0/containers/" + name + "/object/restore?key=doc.txt&versionId=" + v1, null, ct);
                Check.Equal(HttpStatusCode.OK, restore.StatusCode, "restore");
                JsonElement restored = await JsonAsync(restore, ct);
                Check.Equal("doc.txt", restored.GetProperty("Key").GetString(), "Key");
                Check.Equal(v1, restored.GetProperty("SourceVersionId").GetString(), "SourceVersionId");
                string v3 = restored.GetProperty("VersionId").GetString()!;
                Check.True(VersionIdGenerator.IsValid(v3) && String.CompareOrdinal(v3, marker) > 0, "a new current version");
                Check.Equal("one", await (await http.GetAsync(obj, ct)).Content.ReadAsStringAsync(ct), "current is the restored content");

                // Permanent delete of a noncurrent version.
                HttpResponseMessage permanent = await http.DeleteAsync(obj + "&versionId=" + v2, ct);
                Check.Equal(HttpStatusCode.NoContent, permanent.StatusCode, "permanent delete");
                Check.Equal(v2, Header(permanent, "x-pepperx-version-id"), "names the removed version");
                Check.Equal(null, Header(permanent, "x-pepperx-delete-marker"), "not a marker");
                await ExpectErrorAsync(await http.GetAsync(obj + "&versionId=" + v2, ct), 404, "NoSuchVersion", "the removed version is gone", ct);

                // Undelete: delete again, then remove the marker by its version ID.
                HttpResponseMessage del2 = await http.DeleteAsync(obj, ct);
                string marker2 = Header(del2, "x-pepperx-version-id")!;
                HttpResponseMessage undelete = await http.DeleteAsync(obj + "&versionId=" + marker2, ct);
                Check.Equal(HttpStatusCode.NoContent, undelete.StatusCode, "remove the latest marker");
                Check.Equal("true", Header(undelete, "x-pepperx-delete-marker"), "the removed version was a marker");
                Check.Equal("one", await (await http.GetAsync(obj, ct)).Content.ReadAsStringAsync(ct), "the key is back");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task VersionedWsLifecycleAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    await WsAsync(ws, new { RequestId = "e", Operation = "ContainerVersioningUpdate", Container = name, Body = new { State = "Enabled" } }, ct);
                    JsonElement w1 = await WsAsync(ws, new { RequestId = "w1", Operation = "ObjectWrite", Container = name, Key = "k", Body = new { DataBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("one")) } }, ct);
                    string v1 = w1.GetProperty("Result").GetProperty("VersionId").GetString()!;
                    await WsAsync(ws, new { RequestId = "w2", Operation = "ObjectWrite", Container = name, Key = "k", Body = new { DataBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("two")) } }, ct);

                    JsonElement list = await WsAsync(ws, new { RequestId = "l", Operation = "ObjectVersionList", Container = name, Key = "k" }, ct);
                    Check.Equal(2, list.GetProperty("Result").GetProperty("Versions").GetArrayLength(), "two versions");

                    JsonElement old = await WsAsync(ws, new { RequestId = "r", Operation = "ObjectRead", Container = name, Key = "k", VersionId = v1 }, ct);
                    Check.Equal("one", Encoding.UTF8.GetString(Convert.FromBase64String(old.GetProperty("DataBase64").GetString()!)), "read the old version");

                    JsonElement del = await WsAsync(ws, new { RequestId = "d", Operation = "ObjectDelete", Container = name, Key = "k" }, ct);
                    Check.True(del.GetProperty("Result").GetProperty("DeleteMarkerCreated").GetBoolean(), "a marker");
                    string marker = del.GetProperty("Result").GetProperty("DeleteMarkerVersionId").GetString()!;
                    JsonElement markerRead = await WsAsync(ws, new { RequestId = "rm", Operation = "ObjectRead", Container = name, Key = "k", VersionId = marker }, ct);
                    Check.Equal(405, markerRead.GetProperty("StatusCode").GetInt32(), "a marker read is 405");

                    JsonElement restore = await WsAsync(ws, new { RequestId = "rs", Operation = "ObjectVersionRestore", Container = name, Key = "k", VersionId = v1 }, ct);
                    Check.Equal(v1, restore.GetProperty("Result").GetProperty("SourceVersionId").GetString(), "SourceVersionId");
                    JsonElement current = await WsAsync(ws, new { RequestId = "rc", Operation = "ObjectRead", Container = name, Key = "k" }, ct);
                    Check.Equal("one", Encoding.UTF8.GetString(Convert.FromBase64String(current.GetProperty("DataBase64").GetString()!)), "restored");
                }
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task VersionedMcpLifecycleAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                await ToolAsync("pepperx_container_set_versioning", "{\"container\":\"" + name + "\",\"state\":\"Enabled\"}", ct);
                JsonElement w1 = await ToolAsync("pepperx_object_write", "{\"container\":\"" + name + "\",\"key\":\"k\",\"dataBase64\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("one")) + "\"}", ct);
                string v1 = w1.GetProperty("VersionId").GetString()!;
                await ToolAsync("pepperx_object_write", "{\"container\":\"" + name + "\",\"key\":\"k\",\"dataBase64\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("two")) + "\"}", ct);

                JsonElement page = await ToolAsync("pepperx_object_versions", "{\"container\":\"" + name + "\",\"key\":\"k\"}", ct);
                Check.Equal(2, page.GetProperty("Versions").GetArrayLength(), "two versions");
                Check.Equal(v1, page.GetProperty("Versions")[1].GetProperty("VersionId").GetString(), "older second");

                JsonElement restored = await ToolAsync("pepperx_object_restore_version", "{\"container\":\"" + name + "\",\"key\":\"k\",\"versionId\":\"" + v1 + "\"}", ct);
                Check.Equal(v1, restored.GetProperty("SourceVersionId").GetString(), "SourceVersionId");
                JsonElement read = await ToolAsync("pepperx_object_read", "{\"container\":\"" + name + "\",\"key\":\"k\"}", ct);
                Check.Equal("one", Encoding.UTF8.GetString(Convert.FromBase64String(read.GetProperty("DataBase64").GetString()!)), "restored content");
                Check.Equal(restored.GetProperty("VersionId").GetString(), read.GetProperty("VersionId").GetString(), "current is the restored version");

                JsonElement del = await ToolAsync("pepperx_object_delete", "{\"container\":\"" + name + "\",\"key\":\"k\"}", ct);
                Check.True(del.GetProperty("DeleteMarkerCreated").GetBoolean(), "a delete leaves a marker");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task VersionedBackupIncludeVersionsAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            List<string> cleanup = new List<string> { name };
            try
            {
                await http.PutAsync("/v1.0/containers/" + name + "/versioning", Json("{\"State\":\"Enabled\"}"), ct);
                string obj = "/v1.0/containers/" + name + "/object?key=doc.txt";
                await http.PutAsync(obj, new ByteArrayContent(Encoding.UTF8.GetBytes("one")), ct);
                await http.PutAsync(obj, new ByteArrayContent(Encoding.UTF8.GetBytes("two")), ct);

                // One backup with versions and one without on each protocol.
                List<string> withVersions = new List<string>();
                List<string> currentOnly = new List<string>();
                foreach (bool include in new[] { true, false })
                {
                    HttpResponseMessage rest = await http.PostAsync("/v1.0/backups", Json("{\"Container\":\"" + name + "\",\"IncludeVersions\":" + (include ? "true" : "false") + "}"), ct);
                    Check.Equal(HttpStatusCode.Created, rest.StatusCode, "REST backup");
                    JsonElement restBackup = await JsonAsync(rest, ct);
                    Check.Equal(include, restBackup.GetProperty("IncludeVersions").GetBoolean(), "REST backup IncludeVersions");
                    (include ? withVersions : currentOnly).Add(restBackup.GetProperty("Id").GetString()!);

                    using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                    {
                        JsonElement wsBackup = await WsAsync(ws, new { RequestId = "b", Operation = "BackupCreate", Container = name, Body = new { IncludeVersions = include } }, ct);
                        Check.Equal(201, wsBackup.GetProperty("StatusCode").GetInt32(), "WebSocket backup");
                        Check.Equal(include, wsBackup.GetProperty("Result").GetProperty("IncludeVersions").GetBoolean(), "WebSocket backup IncludeVersions");
                        (include ? withVersions : currentOnly).Add(wsBackup.GetProperty("Result").GetProperty("Id").GetString()!);
                    }

                    JsonElement mcpBackup = await ToolAsync("pepperx_backup_create", "{\"container\":\"" + name + "\",\"includeVersions\":" + (include ? "true" : "false") + "}", ct);
                    Check.Equal(include, mcpBackup.GetProperty("IncludeVersions").GetBoolean(), "MCP backup IncludeVersions");
                    (include ? withVersions : currentOnly).Add(mcpBackup.GetProperty("Id").GetString()!);
                }

                // Restored into a versioned container, a backup with versions recreates both versions; one without
                // restores the current object only.
                foreach (string id in withVersions.Concat(currentOnly))
                {
                    bool include = withVersions.Contains(id);
                    string target = await CreateContainerAsync(http, ct);
                    cleanup.Add(target);
                    await http.PutAsync("/v1.0/containers/" + target + "/versioning", Json("{\"State\":\"Enabled\"}"), ct);
                    HttpResponseMessage restore = await http.PostAsync("/v1.0/backups/" + id + "/restore", Json("{\"TargetContainer\":\"" + target + "\"}"), ct);
                    Check.True(restore.IsSuccessStatusCode, "restore " + id + ": " + (int)restore.StatusCode + " " + await restore.Content.ReadAsStringAsync(ct));
                    JsonElement page = await JsonAsync(await http.GetAsync("/v1.0/containers/" + target + "/versions?prefix=doc.txt", ct), ct);
                    Check.Equal(include ? 2 : 1, page.GetProperty("Versions").GetArrayLength(), "versions restored from backup " + id + " (IncludeVersions " + include + ")");
                    Check.Equal("two", await (await http.GetAsync("/v1.0/containers/" + target + "/object?key=doc.txt", ct)).Content.ReadAsStringAsync(ct), "current content restored");
                }

                foreach (string id in withVersions.Concat(currentOnly))
                {
                    try { await http.DeleteAsync("/v1.0/backups/" + id, ct); } catch (Exception) { }
                }
            }
            finally
            {
                foreach (string container in cleanup) await DeleteContainerAsync(http, container, ct);
            }
        }

        private static async Task VersionedMetadataUpdateAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                await http.PutAsync("/v1.0/containers/" + name + "/versioning", Json("{\"State\":\"Enabled\"}"), ct);
                string obj = "/v1.0/containers/" + name + "/object?key=doc.txt";
                string meta = "/v1.0/containers/" + name + "/object/metadata?key=doc.txt";
                string v1 = Header(await http.PutAsync(obj, new ByteArrayContent(Encoding.UTF8.GetBytes("one")), ct), "x-pepperx-version-id")!;
                string v2 = Header(await http.PutAsync(obj, new ByteArrayContent(Encoding.UTF8.GetBytes("two")), ct), "x-pepperx-version-id")!;

                // REST: the noncurrent version's tags and labels change in place; the current version is untouched.
                HttpResponseMessage update = await http.PutAsync(meta + "&versionId=" + v1, Json("{\"Tags\":{\"gen\":\"1\"},\"Labels\":[\"old\"]}"), ct);
                Check.Equal(HttpStatusCode.OK, update.StatusCode, "REST update of a noncurrent version");
                Check.Equal(v1, Header(update, "x-pepperx-version-id"), "names the noncurrent version");
                JsonElement oldMeta = await JsonAsync(await http.GetAsync(meta + "&versionId=" + v1, ct), ct);
                Check.Equal("1", oldMeta.GetProperty("Tags").GetProperty("gen").GetString(), "noncurrent tags changed");
                Check.Equal("old", oldMeta.GetProperty("Labels")[0].GetString(), "noncurrent labels changed");
                Check.False(oldMeta.GetProperty("IsLatest").GetBoolean(), "still noncurrent");
                JsonElement currentMeta = await JsonAsync(await http.GetAsync(meta, ct), ct);
                Check.Equal(v2, currentMeta.GetProperty("VersionId").GetString(), "current version unchanged");
                Check.False(currentMeta.GetProperty("Tags").TryGetProperty("gen", out _), "current tags untouched");
                await ExpectErrorAsync(await http.PutAsync(meta + "&versionId=" + v1, Json("{\"Object\":{\"a\":1}}"), ct), 400, "BadRequest", "a noncurrent version's metadata object", ct);

                // The current version, named by its ID, takes every change and keeps its ID.
                HttpResponseMessage currentUpdate = await http.PutAsync(meta + "&versionId=" + v2, Json("{\"Object\":{\"a\":1}}"), ct);
                Check.Equal(HttpStatusCode.OK, currentUpdate.StatusCode, "REST update of the current version by ID");
                Check.Equal(v2, Header(currentUpdate, "x-pepperx-version-id"), "the current version keeps its ID");

                JsonElement page = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/versions?prefix=doc.txt", ct), ct);
                Check.Equal(2, page.GetProperty("Versions").GetArrayLength(), "metadata updates create no version");

                string marker = Header(await http.DeleteAsync(obj, ct), "x-pepperx-version-id")!;
                await ExpectErrorAsync(await http.PutAsync(meta + "&versionId=" + marker, Json("{\"Tags\":{}}"), ct), 405, "MethodNotAllowed", "a marker has no metadata to update", ct);

                // WebSockets.
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    JsonElement wsUpdate = await WsAsync(ws, new { RequestId = "u", Operation = "ObjectUpdateMetadata", Container = name, Key = "doc.txt", VersionId = v1, Body = new { Tags = new Dictionary<string, string> { { "gen", "ws" } } } }, ct);
                    Check.Equal(v1, wsUpdate.GetProperty("Result").GetProperty("VersionId").GetString(), "WebSocket update names the version");
                    JsonElement wsMeta = await WsAsync(ws, new { RequestId = "m", Operation = "ObjectReadMetadata", Container = name, Key = "doc.txt", VersionId = v1 }, ct);
                    Check.Equal("ws", wsMeta.GetProperty("Result").GetProperty("Tags").GetProperty("gen").GetString(), "WebSocket update applied");
                    JsonElement wsMarker = await WsAsync(ws, new { RequestId = "x", Operation = "ObjectUpdateMetadata", Container = name, Key = "doc.txt", VersionId = marker, Body = new { Tags = new Dictionary<string, string>() } }, ct);
                    Check.Equal(405, wsMarker.GetProperty("StatusCode").GetInt32(), "WebSocket update of a marker is 405");
                    JsonElement wsObject = await WsAsync(ws, new { RequestId = "o", Operation = "ObjectUpdateMetadata", Container = name, Key = "doc.txt", VersionId = v1, Body = new { Object = new { a = 1 } } }, ct);
                    Check.Equal(400, wsObject.GetProperty("StatusCode").GetInt32(), "WebSocket metadata object on a noncurrent version is 400");
                }

                // MCP.
                JsonElement mcpUpdate = await ToolAsync("pepperx_object_update_metadata", "{\"container\":\"" + name + "\",\"key\":\"doc.txt\",\"versionId\":\"" + v1 + "\",\"tags\":{\"gen\":\"mcp\"}}", ct);
                Check.Equal(v1, mcpUpdate.GetProperty("VersionId").GetString(), "MCP update names the version");
                JsonElement mcpMeta = await ToolAsync("pepperx_object_read_metadata", "{\"container\":\"" + name + "\",\"key\":\"doc.txt\",\"versionId\":\"" + v1 + "\"}", ct);
                Check.Equal("mcp", mcpMeta.GetProperty("Tags").GetProperty("gen").GetString(), "MCP update applied");
                string mcpMarker = await McpProtocolSuite.CallToolAsync("pepperx_object_update_metadata", "{\"container\":\"" + name + "\",\"key\":\"doc.txt\",\"versionId\":\"" + marker + "\",\"tags\":{}}", ct);
                Check.True(IsToolError(mcpMarker), "MCP update of a marker is an error");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor("VersioningProtocol", id, name, body);
        }

        private static async Task<HttpClient> HttpAsync(CancellationToken ct)
        {
            return (await SharedServer.GetAsync(ct).ConfigureAwait(false)).Client;
        }

        private static async Task<string> CreateContainerAsync(HttpClient http, CancellationToken ct)
        {
            string name = DbTest.NewContainerName();
            HttpResponseMessage create = await http.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct).ConfigureAwait(false);
            Check.Equal(HttpStatusCode.Created, create.StatusCode, "container created");
            return name;
        }

        private static async Task DeleteContainerAsync(HttpClient http, string name, CancellationToken ct)
        {
            try { await http.DeleteAsync("/v1.0/containers/" + name + "?force=true", ct).ConfigureAwait(false); } catch (Exception) { }
        }

        private static StringContent Json(string json)
        {
            return new StringContent(json, Encoding.UTF8, "application/json");
        }

        private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, CancellationToken ct)
        {
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            try
            {
                return JsonDocument.Parse(body).RootElement.Clone();
            }
            catch (JsonException)
            {
                throw new InvalidOperationException("Not JSON (HTTP " + (int)response.StatusCode + "): " + body);
            }
        }

        private static async Task ExpectErrorAsync(HttpResponseMessage response, int status, string error, string what, CancellationToken ct)
        {
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Check.Equal(status, (int)response.StatusCode, what + ": status (" + body + ")");
            using (JsonDocument doc = JsonDocument.Parse(body))
            {
                Check.Equal(error, doc.RootElement.GetProperty("Error").GetString(), what + ": error code");
            }
        }

        private static string? Header(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return values.FirstOrDefault();
            if (response.Content.Headers.TryGetValues(name, out values)) return values.FirstOrDefault();
            return null;
        }

        private static async Task<JsonElement> WsAsync(ClientWebSocket ws, object request, CancellationToken ct)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request));
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            byte[] buffer = new byte[65536];
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
            {
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);
                return JsonDocument.Parse(ms.ToArray()).RootElement.Clone();
            }
        }

        private static async Task<JsonElement> ToolAsync(string tool, string arguments, CancellationToken ct)
        {
            string raw = await McpProtocolSuite.CallToolAsync(tool, arguments, ct).ConfigureAwait(false);
            return CommandInterfaceSuite.Structured(raw);
        }

        private static bool IsToolError(string raw)
        {
            return raw.Contains("\"isError\":true", StringComparison.Ordinal) || raw.Contains("\"error\":", StringComparison.Ordinal);
        }

        private static JsonElement ParseRpc(string raw)
        {
            string json = raw;
            foreach (string line in raw.Split('\n'))
            {
                if (line.StartsWith("data:", StringComparison.Ordinal)) json = line.Substring(5).Trim();
            }
            return JsonDocument.Parse(json).RootElement.Clone();
        }

        #endregion
    }
}
