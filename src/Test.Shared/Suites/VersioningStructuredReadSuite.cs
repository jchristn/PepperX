namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using Touchstone.Core;

    /// <summary>
    /// Reads and restores of structured versions by version ID on every object protocol, S3 CopyObject from a
    /// structured version, and backups of structured history (S3_VERSIONING_PLAN.md D10, V25). The cases named
    /// <c>...(needs V23/V24)</c> read noncurrent structured versions, which the engines keep from V23 (Durable) and V24
    /// (Memory) on; before those land a replaced or changed structured value keeps no noncurrent version and they fail
    /// with 404 NoSuchVersion. The other cases read the current structured version by its ID and pass on their own.
    /// </summary>
    public static class VersioningStructuredReadSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that do not apply to the Memory target, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>
        {
            { "BackupRoundTrip", "Backups are a Durable-mode feature" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "VersioningStructuredRead";

        private const string EnvelopeType = "application/vnd.pepperx.value+json";

        private const string Hash1 = "{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\",\"b\":\"2\",\"c\":\"3\"}}";

        private const string Hash2 = "{\"Type\":\"Hash\",\"Value\":{\"z\":\"9\"}}";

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
                return new TestSuiteDescriptor(SuiteId, "Structured versions by version ID", new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(SuiteId, "Unavailable", "Structured versions (database unavailable)", _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable")
                });
            }

            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Structured versions by version ID",
                cases: new List<TestCaseDescriptor>
                {
                    Case("CurrentVersionReads", "REST GET and HEAD, S3 GetObject and HeadObject, WebSockets, and MCP read the current structured version by its ID exactly as the current value", CurrentVersionReadsAsync),
                    Case("NullVersionStructured", "An unversioned container's structured value reads by version ID null", NullVersionStructuredAsync),
                    Case("MarkerAndUnknown", "A structured key's delete marker is 405 and an unknown version 404 NoSuchVersion on every protocol", MarkerAndUnknownAsync),
                    Case("RestoreCurrentVersion", "Restoring the current structured version writes a copy of it as a new version", RestoreCurrentVersionAsync),
                    Case("WriteReportsVersionId", "A whole structured value write reports the version it created on REST, S3, WebSockets, and MCP, and null in an unversioned container (Durable listing check needs V23)", WriteReportsVersionIdAsync),
                    Case("S3CopyCurrentVersion", "S3 CopyObject from the current structured version to another key and onto itself", S3CopyCurrentVersionAsync),
                    Case("NoncurrentReads", "REST, S3, WebSockets, and MCP read a noncurrent structured version as it read when current, paged (needs V23/V24)", NoncurrentReadsAsync),
                    Case("NoncurrentTypes", "A list, set, sorted set, stream, and JSON document read by version ID after a change (needs V23/V24)", NoncurrentTypesAsync),
                    Case("NoncurrentRestore", "REST, WebSockets, and MCP restore a noncurrent structured version as the new current version (needs V23/V24)", NoncurrentRestoreAsync),
                    Case("S3CopyNoncurrentVersion", "S3 CopyObject from a noncurrent structured version to another key and onto itself (needs V23/V24)", S3CopyNoncurrentVersionAsync),
                    Case("BackupRoundTrip", "A backup with IncludeVersions keeps a structured key's history and its version IDs (Durable; needs V23)", BackupRoundTripAsync)
                });
        }

        #endregion

        #region Cases

        private static async Task CurrentVersionReadsAsync(CancellationToken ct)
        {
            await WithContainerAsync(true, async (http, name) =>
            {
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash1, 201, ct);
                string v1 = await CurrentVersionIdAsync(http, name, "h", ct);
                Check.True(VersionIdGenerator.IsValid(v1), "the structured value has a generated version ID: " + v1);
                await ExpectSameReadsAsync(http, name, "h", v1, null, ct);
            }, ct);
        }

        private static async Task NullVersionStructuredAsync(CancellationToken ct)
        {
            await WithContainerAsync(false, async (http, name) =>
            {
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash1, 201, ct);
                Check.Equal("null", await CurrentVersionIdAsync(http, name, "h", ct), "the null version");
                await ExpectSameReadsAsync(http, name, "h", "null", null, ct);
            }, ct);
        }

        private static async Task MarkerAndUnknownAsync(CancellationToken ct)
        {
            await WithContainerAsync(true, async (http, name) =>
            {
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash1, 201, ct);
                string obj = ObjectPath(name, "h");
                HttpResponseMessage del = await http.DeleteAsync(obj, ct);
                Check.Equal("true", Header(del, "x-pepperx-delete-marker"), "the delete left a marker");
                string marker = Header(del, "x-pepperx-version-id")!;

                await ExpectErrorAsync(await http.GetAsync(obj + "&versionId=" + marker, ct), 405, "MethodNotAllowed", "REST GET of the marker", ct);
                using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, obj + "&versionId=" + marker))
                using (HttpResponseMessage response = await http.SendAsync(head, ct))
                {
                    Check.Equal(405, (int)response.StatusCode, "REST HEAD of the marker");
                }
                string unknown = VersionIdGenerator.Generate();
                await ExpectErrorAsync(await http.GetAsync(obj + "&versionId=" + unknown, ct), 404, "NoSuchVersion", "REST GET of an unknown version", ct);

                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    JsonElement wsMarker = await WsAsync(ws, new { RequestId = "m", Operation = "ObjectRead", Container = name, Key = "h", VersionId = marker }, ct);
                    Check.Equal(405, wsMarker.GetProperty("StatusCode").GetInt32(), "WebSocket read of the marker");
                    JsonElement wsUnknown = await WsAsync(ws, new { RequestId = "u", Operation = "ObjectRead", Container = name, Key = "h", VersionId = unknown }, ct);
                    Check.Equal(404, wsUnknown.GetProperty("StatusCode").GetInt32(), "WebSocket read of an unknown version");
                }

                string mcp = await McpProtocolSuite.CallToolAsync("pepperx_object_read", "{\"container\":\"" + name + "\",\"key\":\"h\",\"versionId\":\"" + marker + "\"}", ct);
                Check.True(IsToolError(mcp), "MCP read of the marker is an error");

                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    AmazonS3Exception? s3Marker = null;
                    try
                    {
                        using (GetObjectResponse _ = await s3.GetObjectAsync(new GetObjectRequest { BucketName = name, Key = "h", VersionId = marker }, ct)) { }
                    }
                    catch (AmazonS3Exception ex)
                    {
                        s3Marker = ex;
                    }
                    Check.True(s3Marker != null && (int)s3Marker.StatusCode == 405, "S3 GetObject of the marker is 405");
                }
            }, ct);
        }

        private static async Task RestoreCurrentVersionAsync(CancellationToken ct)
        {
            await WithContainerAsync(true, async (http, name) =>
            {
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash1, 201, ct);
                string v1 = await CurrentVersionIdAsync(http, name, "h", ct);
                string body1 = await ReadBodyAsync(http, name, "h", null, ct);

                HttpResponseMessage restore = await http.PostAsync("/v1.0/containers/" + name + "/object/restore?key=h&versionId=" + v1, null, ct);
                Check.Equal(HttpStatusCode.OK, restore.StatusCode, "restore: " + await restore.Content.ReadAsStringAsync(ct));
                JsonElement restored = await JsonAsync(restore, ct);
                Check.Equal(v1, restored.GetProperty("SourceVersionId").GetString(), "SourceVersionId");
                string v2 = restored.GetProperty("VersionId").GetString()!;
                Check.True(VersionIdGenerator.IsValid(v2) && !String.Equals(v1, v2, StringComparison.Ordinal), "a new version ID: " + v2);
                Check.Equal(v2, await CurrentVersionIdAsync(http, name, "h", ct), "the copy is current");
                Check.Equal(body1, await ReadBodyAsync(http, name, "h", null, ct), "the copy holds the same value");
            }, ct);
        }

        private static async Task WriteReportsVersionIdAsync(CancellationToken ct)
        {
            await WithContainerAsync(true, async (http, name) =>
            {
                List<string> reported = new List<string>();

                // REST: the response header and body.
                StringContent content = new StringContent(Hash1, Encoding.UTF8);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(EnvelopeType);
                using (HttpResponseMessage put = await http.PutAsync(ObjectPath(name, "h"), content, ct))
                {
                    string header = Header(put, "x-pepperx-version-id") ?? String.Empty;
                    Check.True(VersionIdGenerator.IsValid(header), "REST x-pepperx-version-id is a generated ID: " + header);
                    Check.Equal(header, (await JsonAsync(put, ct)).GetProperty("VersionId").GetString(), "REST body VersionId");
                    Check.Equal(header, await CurrentVersionIdAsync(http, name, "h", ct), "REST reports the current version");
                    reported.Add(header);
                }

                // S3 PutObject with the envelope content type.
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = name, Key = "h", ContentBody = Hash2, ContentType = EnvelopeType }, ct);
                    Check.True(VersionIdGenerator.IsValid(put.VersionId), "S3 x-amz-version-id is a generated ID: " + put.VersionId);
                    Check.Equal(put.VersionId, await CurrentVersionIdAsync(http, name, "h", ct), "S3 reports the current version");
                    reported.Add(put.VersionId);
                }

                // WebSockets.
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    JsonElement write = await WsAsync(ws, new { RequestId = "w", Operation = "ObjectWrite", Container = name, Key = "h", Body = new { ValueType = "Hash", Value = JsonDocument.Parse("{\"w\":\"1\"}").RootElement } }, ct);
                    Check.Equal(201, write.GetProperty("StatusCode").GetInt32(), "WebSocket write: " + write.GetRawText());
                    string id = write.GetProperty("Result").GetProperty("VersionId").GetString() ?? String.Empty;
                    Check.True(VersionIdGenerator.IsValid(id), "WebSocket VersionId is a generated ID: " + id);
                    Check.Equal(id, await CurrentVersionIdAsync(http, name, "h", ct), "WebSocket reports the current version");
                    reported.Add(id);
                }

                // MCP.
                JsonElement mcp = await ToolAsync("pepperx_object_write", "{\"container\":\"" + name + "\",\"key\":\"h\",\"valueType\":\"Hash\",\"value\":{\"m\":\"1\"}}", ct);
                string mcpId = mcp.GetProperty("VersionId").GetString() ?? String.Empty;
                Check.True(VersionIdGenerator.IsValid(mcpId), "MCP VersionId is a generated ID: " + mcpId);
                Check.Equal(mcpId, await CurrentVersionIdAsync(http, name, "h", ct), "MCP reports the current version");
                reported.Add(mcpId);

                Check.Equal(4, reported.Distinct(StringComparer.Ordinal).Count(), "every write created its own version");
                JsonElement page = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/versions?prefix=h", ct), ct);
                List<string> listed = page.GetProperty("Versions").EnumerateArray().Select(v => v.GetProperty("VersionId").GetString() ?? String.Empty).ToList();
                foreach (string id in reported) Check.True(listed.Contains(id), "the listing shows the reported version " + id);
            }, ct);

            await WithContainerAsync(false, async (http, name) =>
            {
                JsonElement written = await DataTypeApi.PutEnvelopeAsync(name, "h", Hash1, 201, ct);
                Check.Equal("null", written.GetProperty("VersionId").GetString(), "an unversioned container reports the null version");
            }, ct);
        }

        private static async Task S3CopyCurrentVersionAsync(CancellationToken ct)
        {
            await WithContainerAsync(true, async (http, name) =>
            {
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash1, 201, ct);
                string v1 = await CurrentVersionIdAsync(http, name, "h", ct);
                string body1 = await ReadBodyAsync(http, name, "h", null, ct);

                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    CopyObjectResponse other = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = name, SourceKey = "h", SourceVersionId = v1, DestinationBucket = name, DestinationKey = "copy" }, ct);
                    Check.Equal(HttpStatusCode.OK, other.HttpStatusCode, "copy to another key");
                    Check.Equal(body1, await ReadBodyAsync(http, name, "copy", null, ct), "the copy holds the version's value");

                    CopyObjectResponse self = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = name, SourceKey = "h", SourceVersionId = v1, DestinationBucket = name, DestinationKey = "h" }, ct);
                    Check.Equal(HttpStatusCode.OK, self.HttpStatusCode, "copy onto itself");
                    string v2 = await CurrentVersionIdAsync(http, name, "h", ct);
                    Check.True(!String.Equals(v1, v2, StringComparison.Ordinal), "copying a version onto its key writes a new version");
                    Check.Equal(v2, self.VersionId, "CopyObject reports the new version");
                    Check.Equal(body1, await ReadBodyAsync(http, name, "h", null, ct), "same value");
                }
            }, ct);
        }

        private static async Task NoncurrentReadsAsync(CancellationToken ct)
        {
            await WithContainerAsync(true, async (http, name) =>
            {
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash1, 201, ct);
                string v1 = await CurrentVersionIdAsync(http, name, "h", ct);
                StructuredReadSnapshot first = await SnapshotAsync(http, name, "h", null, ct);
                StructuredReadSnapshot firstPage = await SnapshotAsync(http, name, "h", "&offset=1&count=1", ct);

                // A whole-value replace, then a command that changes the value: each leaves the previous version.
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash2, 201, ct);
                string v2 = await CurrentVersionIdAsync(http, name, "h", ct);
                StructuredReadSnapshot second = await SnapshotAsync(http, name, "h", null, ct);
                await DataTypeApi.CommandAsync(name, "h", "HSET", new object?[] { "y", "8" }, ct);
                string v3 = await CurrentVersionIdAsync(http, name, "h", ct);
                Check.True(v1 != v2 && v2 != v3, "three versions: " + v1 + ", " + v2 + ", " + v3);

                JsonElement page = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/versions?prefix=h", ct), ct);
                Check.Equal(3, page.GetProperty("Versions").GetArrayLength(), "three versions listed");

                await ExpectSnapshotAsync(http, name, "h", v1, null, first, ct);
                await ExpectSnapshotAsync(http, name, "h", v1, "&offset=1&count=1", firstPage, ct);
                await ExpectSnapshotAsync(http, name, "h", v2, null, second, ct);
                await ExpectProtocolsAsync(name, "h", v1, first, ct);
            }, ct);
        }

        private static async Task NoncurrentTypesAsync(CancellationToken ct)
        {
            await WithContainerAsync(true, async (http, name) =>
            {
                List<string[]> steps = new List<string[]>
                {
                    new string[] { "l", "RPUSH", "a", "b", "c" },
                    new string[] { "s", "SADD", "a", "b" },
                    new string[] { "z", "ZADD", "1", "a", "2", "b" },
                    new string[] { "x", "XADD", "1-1", "f", "v" },
                    new string[] { "j", "JSON.SET", "$", "{\"a\":1}" }
                };
                List<string[]> changes = new List<string[]>
                {
                    new string[] { "l", "RPUSH", "d" },
                    new string[] { "s", "SADD", "c" },
                    new string[] { "z", "ZADD", "3", "c" },
                    new string[] { "x", "XADD", "2-1", "g", "w" },
                    new string[] { "j", "JSON.SET", "$.b", "2" }
                };

                for (int i = 0; i < steps.Count; i++)
                {
                    string key = steps[i][0];
                    await DataTypeApi.CommandAsync(name, key, steps[i][1], steps[i].Skip(2).Cast<object?>().ToArray(), ct);
                    string before = await CurrentVersionIdAsync(http, name, key, ct);
                    string body = await ReadBodyAsync(http, name, key, null, ct);
                    await DataTypeApi.CommandAsync(name, key, changes[i][1], changes[i].Skip(2).Cast<object?>().ToArray(), ct);
                    string after = await CurrentVersionIdAsync(http, name, key, ct);
                    Check.True(!String.Equals(before, after, StringComparison.Ordinal), key + ": the change made a version");
                    Check.Equal(body, await ReadBodyAsync(http, name, key, "&versionId=" + before, ct), key + ": the earlier version reads as it did");
                    Check.True(!String.Equals(body, await ReadBodyAsync(http, name, key, null, ct), StringComparison.Ordinal), key + ": the current value differs");
                }
            }, ct);
        }

        private static async Task NoncurrentRestoreAsync(CancellationToken ct)
        {
            await WithContainerAsync(true, async (http, name) =>
            {
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash1, 201, ct);
                string v1 = await CurrentVersionIdAsync(http, name, "h", ct);
                string body1 = await ReadBodyAsync(http, name, "h", null, ct);
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash2, 201, ct);
                string v2 = await CurrentVersionIdAsync(http, name, "h", ct);
                string body2 = await ReadBodyAsync(http, name, "h", null, ct);

                // REST.
                HttpResponseMessage restore = await http.PostAsync("/v1.0/containers/" + name + "/object/restore?key=h&versionId=" + v1, null, ct);
                Check.Equal(HttpStatusCode.OK, restore.StatusCode, "REST restore: " + await restore.Content.ReadAsStringAsync(ct));
                string v3 = (await JsonAsync(restore, ct)).GetProperty("VersionId").GetString()!;
                Check.Equal(v3, await CurrentVersionIdAsync(http, name, "h", ct), "REST: the restored copy is current");
                Check.Equal(body1, await ReadBodyAsync(http, name, "h", null, ct), "REST: the first value is back");
                Check.Equal(body2, await ReadBodyAsync(http, name, "h", "&versionId=" + v2, ct), "REST: the replaced value is noncurrent");

                // WebSockets.
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    JsonElement wsRestore = await WsAsync(ws, new { RequestId = "r", Operation = "ObjectVersionRestore", Container = name, Key = "h", VersionId = v2 }, ct);
                    Check.Equal(v2, wsRestore.GetProperty("Result").GetProperty("SourceVersionId").GetString(), "WebSocket SourceVersionId");
                    Check.Equal(body2, await ReadBodyAsync(http, name, "h", null, ct), "WebSocket: the second value is back");
                }

                // MCP.
                JsonElement mcpRestore = await ToolAsync("pepperx_object_restore_version", "{\"container\":\"" + name + "\",\"key\":\"h\",\"versionId\":\"" + v1 + "\"}", ct);
                Check.Equal(v1, mcpRestore.GetProperty("SourceVersionId").GetString(), "MCP SourceVersionId");
                Check.Equal(body1, await ReadBodyAsync(http, name, "h", null, ct), "MCP: the first value is back");

                JsonElement page = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/versions?prefix=h", ct), ct);
                Check.Equal(5, page.GetProperty("Versions").GetArrayLength(), "two writes and three restores");
            }, ct);
        }

        private static async Task S3CopyNoncurrentVersionAsync(CancellationToken ct)
        {
            await WithContainerAsync(true, async (http, name) =>
            {
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash1, 201, ct);
                string v1 = await CurrentVersionIdAsync(http, name, "h", ct);
                string body1 = await ReadBodyAsync(http, name, "h", null, ct);
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash2, 201, ct);

                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = name, SourceKey = "h", SourceVersionId = v1, DestinationBucket = name, DestinationKey = "copy" }, ct);
                    Check.Equal(body1, await ReadBodyAsync(http, name, "copy", null, ct), "the copy elsewhere holds the noncurrent version");

                    CopyObjectResponse self = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = name, SourceKey = "h", SourceVersionId = v1, DestinationBucket = name, DestinationKey = "h" }, ct);
                    Check.Equal(self.VersionId, await CurrentVersionIdAsync(http, name, "h", ct), "the restore is current");
                    Check.Equal(body1, await ReadBodyAsync(http, name, "h", null, ct), "copying the version onto its key restores it");
                }
            }, ct);
        }

        private static async Task BackupRoundTripAsync(CancellationToken ct)
        {
            HttpClient http = await DataTypeApi.ClientAsync(ct);
            List<string> cleanup = new List<string>();
            string? backupId = null;
            try
            {
                string name = await DataTypeApi.NewContainerAsync(ct);
                cleanup.Add(name);
                await http.PutAsync("/v1.0/containers/" + name + "/versioning", Json("{\"State\":\"Enabled\"}"), ct);
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash1, 201, ct);
                string v1 = await CurrentVersionIdAsync(http, name, "h", ct);
                string body1 = await ReadBodyAsync(http, name, "h", null, ct);
                await DataTypeApi.PutEnvelopeAsync(name, "h", Hash2, 201, ct);
                string v2 = await CurrentVersionIdAsync(http, name, "h", ct);
                string body2 = await ReadBodyAsync(http, name, "h", null, ct);

                HttpResponseMessage create = await http.PostAsync("/v1.0/backups", Json("{\"Container\":\"" + name + "\",\"IncludeVersions\":true}"), ct);
                Check.Equal(HttpStatusCode.Created, create.StatusCode, "backup: " + await create.Content.ReadAsStringAsync(ct));
                backupId = (await JsonAsync(create, ct)).GetProperty("Id").GetString()!;

                string target = await DataTypeApi.NewContainerAsync(ct);
                cleanup.Add(target);
                await http.PutAsync("/v1.0/containers/" + target + "/versioning", Json("{\"State\":\"Enabled\"}"), ct);
                HttpResponseMessage restore = await http.PostAsync("/v1.0/backups/" + backupId + "/restore", Json("{\"TargetContainer\":\"" + target + "\"}"), ct);
                Check.True(restore.IsSuccessStatusCode, "restore: " + (int)restore.StatusCode + " " + await restore.Content.ReadAsStringAsync(ct));

                JsonElement page = await JsonAsync(await http.GetAsync("/v1.0/containers/" + target + "/versions?prefix=h", ct), ct);
                JsonElement versions = page.GetProperty("Versions");
                Check.Equal(2, versions.GetArrayLength(), "both versions restored");
                Check.Equal(v2, versions[0].GetProperty("VersionId").GetString(), "the current version keeps its ID");
                Check.Equal(v1, versions[1].GetProperty("VersionId").GetString(), "the noncurrent version keeps its ID");
                Check.Equal(body2, await ReadBodyAsync(http, target, "h", null, ct), "current value restored");
                Check.Equal(body1, await ReadBodyAsync(http, target, "h", "&versionId=" + v1, ct), "noncurrent value restored");
            }
            finally
            {
                if (backupId != null)
                {
                    try { await http.DeleteAsync("/v1.0/backups/" + backupId, ct); } catch (Exception) { }
                }
                foreach (string container in cleanup) await DataTypeApi.DeleteContainerAsync(container, CancellationToken.None);
            }
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, name, body);
        }

        private static async Task WithContainerAsync(bool versioned, Func<HttpClient, string, Task> body, CancellationToken ct)
        {
            HttpClient http = await DataTypeApi.ClientAsync(ct);
            string name = await DataTypeApi.NewContainerAsync(ct);
            // Memory: an unprepared change of a versioned key throws (V24), so a missed version fails the case.
            bool memory = TestTarget.Current == TestTargetEnum.Memory;
            bool strict = MemoryStore.StrictVersionChecks;
            if (memory) MemoryStore.StrictVersionChecks = true;
            try
            {
                if (versioned)
                {
                    HttpResponseMessage enable = await http.PutAsync("/v1.0/containers/" + name + "/versioning", Json("{\"State\":\"Enabled\"}"), ct);
                    Check.Equal(HttpStatusCode.OK, enable.StatusCode, "versioning enabled");
                }
                await body(http, name);
            }
            finally
            {
                if (memory) MemoryStore.StrictVersionChecks = strict;
                await DataTypeApi.DeleteContainerAsync(name, CancellationToken.None);
            }
        }

        private static string ObjectPath(string container, string key)
        {
            return "/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key);
        }

        private static async Task<string> CurrentVersionIdAsync(HttpClient http, string container, string key, CancellationToken ct)
        {
            JsonElement meta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + container + "/object/metadata?key=" + Uri.EscapeDataString(key), ct), ct);
            return meta.GetProperty("VersionId").GetString()!;
        }

        private static async Task<string> ReadBodyAsync(HttpClient http, string container, string key, string? query, CancellationToken ct)
        {
            using (HttpResponseMessage response = await http.GetAsync(ObjectPath(container, key) + (query ?? String.Empty), ct))
            {
                string text = await response.Content.ReadAsStringAsync(ct);
                Check.Equal(200, (int)response.StatusCode, "GET " + key + (query ?? String.Empty) + ": " + text);
                Check.Equal(EnvelopeType, response.Content.Headers.ContentType?.MediaType, "envelope content type");
                return text;
            }
        }

        private static async Task<StructuredReadSnapshot> SnapshotAsync(HttpClient http, string container, string key, string? query, CancellationToken ct)
        {
            using (HttpResponseMessage response = await http.GetAsync(ObjectPath(container, key) + (query ?? String.Empty), ct))
            {
                string text = await response.Content.ReadAsStringAsync(ct);
                Check.Equal(200, (int)response.StatusCode, "GET " + key + ": " + text);
                return new StructuredReadSnapshot(text, Header(response, "ETag"), response.Content.Headers.ContentType?.MediaType, Header(response, "x-pepperx-member-count"));
            }
        }

        private static async Task ExpectSnapshotAsync(HttpClient http, string container, string key, string versionId, string? query, StructuredReadSnapshot expected, CancellationToken ct)
        {
            using (HttpResponseMessage response = await http.GetAsync(ObjectPath(container, key) + "&versionId=" + versionId + (query ?? String.Empty), ct))
            {
                string text = await response.Content.ReadAsStringAsync(ct);
                Check.Equal(200, (int)response.StatusCode, "GET version " + versionId + ": " + text);
                Check.Equal(expected.Body, text, "version " + versionId + (query ?? String.Empty) + ": body");
                Check.Equal(expected.ETag, Header(response, "ETag"), "version " + versionId + ": ETag");
                Check.Equal(expected.ContentType, response.Content.Headers.ContentType?.MediaType, "version " + versionId + ": content type");
                Check.Equal(expected.MemberCount, Header(response, "x-pepperx-member-count"), "version " + versionId + ": member count");
                Check.Equal(versionId, Header(response, "x-pepperx-version-id"), "version " + versionId + ": version header");
            }

            if (query != null) return;
            using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, ObjectPath(container, key) + "&versionId=" + versionId))
            using (HttpResponseMessage response = await http.SendAsync(head, ct))
            {
                Check.Equal(200, (int)response.StatusCode, "HEAD version " + versionId);
                Check.Equal(expected.ETag, Header(response, "ETag"), "HEAD version " + versionId + ": ETag");
                Check.Equal((long)Encoding.UTF8.GetByteCount(expected.Body), response.Content.Headers.ContentLength, "HEAD version " + versionId + ": Content-Length");
            }
        }

        /// <summary>
        /// The REST, S3, WebSocket, and MCP reads of a version by ID match the reads of the key's current value.
        /// </summary>
        private static async Task ExpectSameReadsAsync(HttpClient http, string container, string key, string versionId, string? query, CancellationToken ct)
        {
            StructuredReadSnapshot current = await SnapshotAsync(http, container, key, query, ct);
            StructuredReadSnapshot currentPage = await SnapshotAsync(http, container, key, "&offset=1&count=1", ct);
            await ExpectSnapshotAsync(http, container, key, versionId, query, current, ct);
            await ExpectSnapshotAsync(http, container, key, versionId, "&offset=1&count=1", currentPage, ct);
            await ExpectProtocolsAsync(container, key, versionId, current, ct);
        }

        private static async Task ExpectProtocolsAsync(string container, string key, string versionId, StructuredReadSnapshot expected, CancellationToken ct)
        {
            // S3: the same body, ETag, and content type as REST.
            using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
            {
                using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = container, Key = key, VersionId = versionId }, ct))
                using (StreamReader reader = new StreamReader(get.ResponseStream, Encoding.UTF8))
                {
                    Check.Equal(expected.Body, await reader.ReadToEndAsync(ct), "S3 GetObject body");
                    Check.Equal(expected.ETag, get.ETag, "S3 GetObject ETag");
                    Check.Equal(EnvelopeType, get.Headers.ContentType, "S3 GetObject content type");
                    Check.Equal(versionId, get.VersionId, "S3 GetObject version");
                }
                GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = container, Key = key, VersionId = versionId }, ct);
                Check.Equal(expected.ETag, head.ETag, "S3 HeadObject ETag");
                Check.Equal((long)Encoding.UTF8.GetByteCount(expected.Body), head.ContentLength, "S3 HeadObject length");
            }

            // WebSockets and MCP: the envelope REST returns, as Value.
            string expectedValue = JsonDocument.Parse(expected.Body).RootElement.GetRawText();
            using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
            {
                JsonElement read = await WsAsync(ws, new { RequestId = "r", Operation = "ObjectRead", Container = container, Key = key, VersionId = versionId }, ct);
                Check.Equal(200, read.GetProperty("StatusCode").GetInt32(), "WebSocket read: " + read.GetRawText());
                JsonElement result = read.GetProperty("Result");
                Check.Equal(versionId, result.GetProperty("VersionId").GetString(), "WebSocket VersionId");
                Check.Equal(EnvelopeType, result.GetProperty("ContentType").GetString(), "WebSocket ContentType");
                Check.Equal(expectedValue, result.GetProperty("Value").GetRawText(), "WebSocket Value");
            }

            JsonElement mcp = await ToolAsync("pepperx_object_read", "{\"container\":\"" + container + "\",\"key\":\"" + key + "\",\"versionId\":\"" + versionId + "\"}", ct);
            Check.Equal(versionId, mcp.GetProperty("VersionId").GetString(), "MCP VersionId");
            Check.Equal(expectedValue, mcp.GetProperty("Value").GetRawText(), "MCP Value");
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
            using (MemoryStream ms = new MemoryStream())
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

        #endregion
    }
}
