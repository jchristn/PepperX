namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using PepperX.Sdk.Warden;
    using Touchstone.Core;

    /// <summary>
    /// Object versioning in the SDK. <see cref="UnitSuite"/> checks the requests the clients build and the models,
    /// delete results, and errors they read, through a recording HTTP handler and a fake WebSocket server; no node is
    /// needed. <see cref="LiveSuite"/> runs the versioning lifecycle against the node at <c>PEPPERX_URL</c>; it is skipped
    /// unless <c>PEPPERX_VERSIONING=1</c>, because it needs a node with the versioning engine (S3_VERSIONING_PLAN.md V1 to
    /// V3), and when no node answers.
    /// </summary>
    public static class VersioningSuites
    {
        #region Private-Members

        private const string U = "SdkVersioning";
        private const string L = "SdkVersioningLive";
        private const string V1 = "0mj2b6z5k0a1b2c3d4e5f6g7h8i9j0k1";
        private const string V2 = "0mj2b6z5k1a1b2c3d4e5f6g7h8i9j0k1";

        private const string PageJson = "{\"Prefix\":\"logs/\",\"Delimiter\":\"/\",\"KeyMarker\":null,\"VersionIdMarker\":null,"
            + "\"NextKeyMarker\":\"logs/a.txt\",\"NextVersionIdMarker\":\"" + V1 + "\",\"MaxResults\":2,\"IsTruncated\":true,"
            + "\"CommonPrefixes\":[\"logs/2026/\"],\"Versions\":[{\"Key\":\"logs/a.txt\",\"VersionId\":\"" + V2 + "\",\"IsLatest\":true,"
            + "\"IsDeleteMarker\":false,\"SizeBytes\":12,\"Etag\":\"9e107d9d372bb6826bd81d3542a419d6\",\"Sha256\":\"ab\",\"ContentType\":\"text/plain\","
            + "\"ValueType\":\"String\",\"VersionSequence\":41,\"CreatedUtc\":\"2026-12-11T18:00:00.000Z\",\"NoncurrentSinceUtc\":null},"
            + "{\"Key\":null,\"KeyBase64\":\"/wA=\",\"VersionId\":\"null\",\"IsLatest\":false,\"IsDeleteMarker\":true,\"SizeBytes\":0,\"Etag\":null,"
            + "\"Sha256\":null,\"ContentType\":null,\"ValueType\":\"String\",\"VersionSequence\":3,\"CreatedUtc\":\"2026-12-11T17:00:00.000Z\","
            + "\"NoncurrentSinceUtc\":\"2026-12-11T18:00:00.000Z\"}]}";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(U, "SDK: object versioning (unit)", new List<TestCaseDescriptor>
            {
                Unit("ContainerSettings", "Versioning and retention routes, bodies, and answers", async () =>
                {
                    Recorder handler = new Recorder();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http))
                    {
                        handler.Enqueue(200, "{\"State\":\"Enabled\"}");
                        SdkSuites.AssertEqual(ContainerVersioningStateEnum.Enabled, await client.ReadContainerVersioningAsync("docs"), "read state");
                        SdkSuites.AssertEqual("GET /v1.0/containers/docs/versioning", handler.Last, "read route");

                        handler.Enqueue(200, "{\"State\":\"Suspended\"}");
                        SdkSuites.AssertEqual(ContainerVersioningStateEnum.Suspended, await client.SetContainerVersioningAsync("docs", ContainerVersioningStateEnum.Suspended), "set state");
                        SdkSuites.AssertEqual("PUT /v1.0/containers/docs/versioning", handler.Last, "set route");
                        SdkSuites.AssertEqual("{\"State\":\"Suspended\"}", handler.LastBody, "set body");

                        handler.Enqueue(200, "{\"NoncurrentVersionExpirationDays\":30,\"NewerNoncurrentVersions\":null,\"ExpiredObjectDeleteMarkerCleanup\":true}");
                        ContainerRetentionSettings stored = await client.SetContainerRetentionAsync("docs", new ContainerRetentionSettings { NoncurrentVersionExpirationDays = 30, ExpiredObjectDeleteMarkerCleanup = true });
                        SdkSuites.AssertEqual("PUT /v1.0/containers/docs/retention", handler.Last, "retention route");
                        SdkSuites.AssertEqual("{\"NoncurrentVersionExpirationDays\":30,\"NewerNoncurrentVersions\":null,\"ExpiredObjectDeleteMarkerCleanup\":true}", handler.LastBody, "retention body sends null to clear");
                        SdkSuites.AssertEqual(30, stored.NoncurrentVersionExpirationDays, "days");
                        SdkSuites.Assert(stored.NewerNoncurrentVersions == null, "newer cleared");
                        SdkSuites.Assert(stored.ExpiredObjectDeleteMarkerCleanup, "marker cleanup");

                        handler.Enqueue(200, "{\"NoncurrentVersionExpirationDays\":null,\"NewerNoncurrentVersions\":5,\"ExpiredObjectDeleteMarkerCleanup\":false}");
                        ContainerRetentionSettings read = await client.ReadContainerRetentionAsync("docs");
                        SdkSuites.AssertEqual("GET /v1.0/containers/docs/retention", handler.Last, "retention read route");
                        SdkSuites.AssertEqual(5, read.NewerNoncurrentVersions, "newer read");

                        handler.Enqueue(400, "{\"Error\":\"InvalidVersioningTransition\",\"Message\":\"A versioned container cannot return to Unversioned.\"}");
                        try
                        {
                            await client.SetContainerVersioningAsync("docs", ContainerVersioningStateEnum.Unversioned);
                            throw new Exception("expected InvalidVersioningTransitionException");
                        }
                        catch (InvalidVersioningTransitionException ex)
                        {
                            SdkSuites.AssertEqual(ApiErrorEnum.InvalidVersioningTransition, ex.ErrorType, "error type");
                            SdkSuites.AssertEqual(400, ex.StatusCode, "status");
                        }
                    }
                }),

                Unit("ContainerModel", "The container record carries the versioning fields", async () =>
                {
                    Recorder handler = new Recorder();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http))
                    {
                        handler.Enqueue(200, "{\"Id\":\"c1\",\"Name\":\"docs\",\"VersioningState\":\"Enabled\",\"NoncurrentVersionExpirationDays\":7,"
                            + "\"NewerNoncurrentVersions\":2,\"ExpiredObjectDeleteMarkerCleanup\":true,\"NoncurrentVersionCount\":4,\"NoncurrentBytes\":400,\"DeleteMarkerCount\":1}");
                        ContainerResponse? c = await client.ReadContainerAsync("docs");
                        SdkSuites.AssertEqual(ContainerVersioningStateEnum.Enabled, c!.VersioningState, "state");
                        SdkSuites.AssertEqual(7, c.NoncurrentVersionExpirationDays, "days");
                        SdkSuites.AssertEqual(2, c.NewerNoncurrentVersions, "newer");
                        SdkSuites.Assert(c.ExpiredObjectDeleteMarkerCleanup, "cleanup");
                        SdkSuites.AssertEqual(4L, c.NoncurrentVersionCount, "noncurrent count");
                        SdkSuites.AssertEqual(400L, c.NoncurrentBytes, "noncurrent bytes");
                        SdkSuites.AssertEqual(1L, c.DeleteMarkerCount, "markers");

                        handler.Enqueue(200, "{\"Id\":\"c2\",\"Name\":\"old\"}");
                        ContainerResponse? old = await client.ReadContainerAsync("old");
                        SdkSuites.AssertEqual(ContainerVersioningStateEnum.Unversioned, old!.VersioningState, "a node without versioning reads as Unversioned");
                    }
                }),

                Unit("ListVersions", "Version listing over GET and POST, and the page model", async () =>
                {
                    Recorder handler = new Recorder();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http))
                    {
                        handler.Enqueue(200, PageJson);
                        ObjectVersionPage page = await client.ListObjectVersionsAsync("docs", new ObjectVersionQuery { Prefix = "logs/", Delimiter = "/", MaxResults = 2 });
                        SdkSuites.AssertEqual("GET /v1.0/containers/docs/versions?prefix=logs%2F&delimiter=%2F&maxResults=2", handler.Last, "GET route");
                        SdkSuites.Assert(page.IsTruncated, "truncated");
                        SdkSuites.AssertEqual("logs/a.txt", page.NextKeyMarker, "next key marker");
                        SdkSuites.AssertEqual(V1, page.NextVersionIdMarker, "next version marker");
                        SdkSuites.AssertEqual("logs/2026/", page.CommonPrefixes[0], "common prefix");
                        SdkSuites.AssertEqual(2, page.Versions.Count, "versions");
                        ObjectVersion first = page.Versions[0];
                        SdkSuites.AssertEqual(V2, first.VersionId, "version id");
                        SdkSuites.Assert(first.IsLatest && !first.IsDeleteMarker, "latest, not a marker");
                        SdkSuites.AssertEqual(12L, first.SizeBytes, "size");
                        SdkSuites.AssertEqual(41L, first.VersionSequence, "sequence");
                        SdkSuites.AssertEqual(ValueTypeEnum.String, first.ValueType, "value type");
                        SdkSuites.Assert(first.NoncurrentSinceUtc == null && first.ExpiresUtc == null, "current, no expiry");
                        ObjectVersion marker = page.Versions[1];
                        SdkSuites.Assert(marker.IsDeleteMarker && marker.Key == null, "binary-key marker");
                        SdkSuites.AssertEqual("null", marker.VersionId, "null version");
                        SdkSuites.Assert(marker.KeyBytes != null && marker.KeyBytes.Length == 2 && marker.KeyBytes[0] == 0xff, "KeyBytes from KeyBase64");
                        SdkSuites.Assert(marker.NoncurrentSinceUtc != null, "noncurrent since");

                        handler.Enqueue(200, PageJson);
                        await client.ListObjectVersionsAsync("docs");
                        SdkSuites.AssertEqual("GET /v1.0/containers/docs/versions", handler.Last, "no query");

                        handler.Enqueue(200, PageJson);
                        await client.EnumerateObjectVersionsAsync("docs", new ObjectVersionQuery { KeyMarker = "a", VersionIdMarker = V1 });
                        SdkSuites.AssertEqual("POST /v1.0/containers/docs/versions/enumerate", handler.Last, "POST route");
                        SdkSuites.AssertEqual("{\"KeyMarker\":\"a\",\"VersionIdMarker\":\"" + V1 + "\"}", handler.LastBody, "POST body omits unset fields");
                    }
                }),

                Unit("PagingHelper", "AllObjectVersionsAsync follows NextKeyMarker and NextVersionIdMarker", async () =>
                {
                    Recorder handler = new Recorder();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http))
                    {
                        handler.Enqueue(200, "{\"IsTruncated\":true,\"NextKeyMarker\":\"a\",\"NextVersionIdMarker\":\"" + V1 + "\",\"Versions\":[{\"Key\":\"a\",\"VersionId\":\"" + V2 + "\"},{\"Key\":\"a\",\"VersionId\":\"" + V1 + "\"}]}");
                        handler.Enqueue(200, "{\"IsTruncated\":false,\"Versions\":[{\"Key\":\"b\",\"VersionId\":\"null\"}]}");
                        List<string> seen = new List<string>();
                        await foreach (ObjectVersion v in client.AllObjectVersionsAsync("docs", new ObjectVersionQuery { Prefix = "p", MaxResults = 2 }))
                            seen.Add(v.Key + "@" + v.VersionId);
                        SdkSuites.AssertEqual("a@" + V2 + ",a@" + V1 + ",b@null", String.Join(",", seen), "every version across pages");
                        SdkSuites.AssertEqual(2, handler.Requests.Count, "two pages");
                        SdkSuites.AssertEqual("{\"Prefix\":\"p\",\"MaxResults\":2}", handler.Requests[0].Body, "first page");
                        SdkSuites.AssertEqual("{\"Prefix\":\"p\",\"KeyMarker\":\"a\",\"VersionIdMarker\":\"" + V1 + "\",\"MaxResults\":2}", handler.Requests[1].Body, "second page carries the markers");
                    }
                }),

                Unit("ReadVersion", "versionId on read, open, metadata, HEAD, and metadata update", async () =>
                {
                    Recorder handler = new Recorder();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http))
                    {
                        handler.Enqueue(200, "old", new Dictionary<string, string> { { "x-pepperx-version-id", V1 } }, "text/plain");
                        ObjectReadResult? read = await client.ReadObjectAsync("docs", "a b", V1);
                        SdkSuites.AssertEqual("GET /v1.0/containers/docs/object?key=a%20b&versionId=" + V1, handler.Last, "read route");
                        SdkSuites.AssertEqual("old", Encoding.UTF8.GetString(read!.Data), "payload");
                        SdkSuites.AssertEqual(V1, read.VersionId, "version id header");

                        handler.Enqueue(200, "cur", new Dictionary<string, string> { { "x-pepperx-version-id", "null" } }, "text/plain");
                        ObjectReadResult? current = await client.ReadObjectAsync("docs", "a b");
                        SdkSuites.AssertEqual("GET /v1.0/containers/docs/object?key=a%20b", handler.Last, "no versionId without one");
                        SdkSuites.AssertEqual("null", current!.VersionId, "null version");

                        handler.Enqueue(200, "old", null, "text/plain");
                        using (Stream? stream = await client.OpenObjectAsync("docs", new byte[] { 0xff }, V1))
                        {
                            SdkSuites.Assert(stream != null, "stream opened");
                        }
                        SdkSuites.AssertEqual("GET /v1.0/containers/docs/object?keyBase64=%2Fw%3D%3D&versionId=" + V1, handler.Last, "binary key route");

                        handler.Enqueue(200, "{\"Key\":\"a\",\"VersionId\":\"" + V1 + "\",\"IsDeleteMarker\":true,\"IsLatest\":true,\"VersionSequence\":9,\"NoncurrentSinceUtc\":\"2026-12-11T18:00:00Z\"}");
                        ObjectMetadata? meta = await client.ReadObjectMetadataAsync("docs", "a", V1);
                        SdkSuites.AssertEqual("GET /v1.0/containers/docs/object/metadata?key=a&versionId=" + V1, handler.Last, "metadata route");
                        SdkSuites.Assert(meta!.IsDeleteMarker && meta.IsLatest, "marker metadata");
                        SdkSuites.AssertEqual(V1, meta.VersionId, "metadata version id");
                        SdkSuites.AssertEqual(9L, meta.VersionSequence, "sequence");
                        SdkSuites.Assert(meta.NoncurrentSinceUtc != null, "noncurrent since");

                        handler.Enqueue(200, "{\"Key\":\"a\"}");
                        ObjectMetadata? plain = await client.ReadObjectMetadataAsync("docs", "a");
                        SdkSuites.AssertEqual("null", plain!.VersionId, "VersionId defaults to null");

                        handler.Enqueue(200, "");
                        SdkSuites.Assert(await client.ObjectExistsAsync("docs", "a", V1), "HEAD 200");
                        SdkSuites.AssertEqual("HEAD /v1.0/containers/docs/object?key=a&versionId=" + V1, handler.Last, "HEAD route");
                        handler.Enqueue(405, "", new Dictionary<string, string> { { "x-pepperx-delete-marker", "true" } });
                        SdkSuites.Assert(!await client.ObjectExistsAsync("docs", "a", V1), "a delete marker does not exist as an object");
                        handler.Enqueue(404, "");
                        SdkSuites.Assert(!await client.ObjectExistsAsync("docs", "a", V2), "an unknown version does not exist");

                        handler.Enqueue(200, "{\"Key\":\"a\",\"VersionId\":\"" + V2 + "\"}");
                        ObjectWriteResponse updated = await client.UpdateObjectMetadataAsync("docs", "a", new UpdateMetadataRequest(), V1);
                        SdkSuites.AssertEqual("PUT /v1.0/containers/docs/object/metadata?key=a&versionId=" + V1, handler.Last, "metadata update route");
                        SdkSuites.AssertEqual(V2, updated.VersionId, "write VersionId");
                    }
                }),

                Unit("VersionErrors", "NoSuchVersion and MethodNotAllowed are typed; a plain 404 is still null", async () =>
                {
                    Recorder handler = new Recorder();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http))
                    {
                        string noSuch = "{\"Error\":\"NoSuchVersion\",\"Message\":\"Version not found.\"}";
                        handler.Enqueue(404, noSuch);
                        await ExpectAsync<NoSuchVersionException>(() => client.ReadObjectAsync("docs", "a", V1), "read");
                        handler.Enqueue(404, noSuch);
                        await ExpectAsync<NoSuchVersionException>(() => client.ReadObjectMetadataAsync("docs", "a", V1), "metadata");
                        handler.Enqueue(404, noSuch);
                        await ExpectAsync<NoSuchVersionException>(() => client.OpenObjectAsync("docs", "a", V1), "open");
                        handler.Enqueue(404, noSuch);
                        await ExpectAsync<NoSuchVersionException>(() => client.DeleteObjectWithResultAsync("docs", "a", V1), "delete");

                        handler.Enqueue(404, "{\"Error\":\"NotFound\",\"Message\":\"Object not found.\"}");
                        SdkSuites.Assert(await client.ReadObjectAsync("docs", "a", V1) == null, "NotFound is null");
                        handler.Enqueue(404, "{\"Error\":\"NotFound\",\"Message\":\"Object not found.\"}");
                        SdkSuites.Assert(!(await client.DeleteObjectWithResultAsync("docs", "a")).Deleted, "NotFound deletes nothing");

                        handler.Enqueue(405, "{\"Error\":\"MethodNotAllowed\",\"Message\":\"A delete marker has no content.\"}",
                            new Dictionary<string, string> { { "x-pepperx-delete-marker", "true" }, { "x-pepperx-version-id", V1 } });
                        MethodNotAllowedException marker = await ExpectAsync<MethodNotAllowedException>(() => client.ReadObjectAsync("docs", "a", V1), "marker read");
                        SdkSuites.Assert(marker.IsDeleteMarker, "IsDeleteMarker from the header");
                        SdkSuites.AssertEqual(V1, marker.VersionId, "VersionId from the header");
                        SdkSuites.AssertEqual(405, marker.StatusCode, "status");

                        handler.Enqueue(405, "{\"Error\":\"MethodNotAllowed\",\"Message\":\"A delete marker has no content.\"}");
                        await ExpectAsync<MethodNotAllowedException>(() => client.RestoreObjectVersionAsync("docs", "a", V1), "marker restore");

                        SdkSuites.AssertEqual(ApiErrorEnum.MethodNotAllowed, PepperXErrorMap.ForStatus(405), "405 by status");
                        SdkSuites.AssertEqual(ApiErrorEnum.NoSuchVersion, PepperXErrorMap.Classify("NoSuchVersion", 404), "NoSuchVersion code");
                        SdkSuites.AssertEqual(ApiErrorEnum.InvalidVersioningTransition, PepperXErrorMap.Classify("InvalidVersioningTransition", 400), "transition code");
                        SdkSuites.Assert(PepperXException.Create(ApiErrorEnum.NoSuchVersion, 404, "x") is NoSuchVersionException, "factory");
                    }
                }),

                Unit("DeleteAndRestore", "Delete results from headers, restore route and result, backup IncludeVersions", async () =>
                {
                    Recorder handler = new Recorder();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http))
                    {
                        handler.Enqueue(204, "", new Dictionary<string, string> { { "x-pepperx-version-id", V2 }, { "x-pepperx-delete-marker", "true" } });
                        ObjectDeleteResult created = await client.DeleteObjectWithResultAsync("docs", "a");
                        SdkSuites.AssertEqual("DELETE /v1.0/containers/docs/object?key=a", handler.Last, "delete route");
                        SdkSuites.Assert(created.Deleted && created.IsDeleteMarker && created.DeleteMarkerCreated, "marker created");
                        SdkSuites.AssertEqual(V2, created.VersionId, "marker version");
                        SdkSuites.AssertEqual(V2, created.DeleteMarkerVersionId, "DeleteMarkerVersionId");

                        handler.Enqueue(204, "", new Dictionary<string, string> { { "x-pepperx-version-id", V2 }, { "x-pepperx-delete-marker", "true" } });
                        ObjectDeleteResult removed = await client.DeleteObjectWithResultAsync("docs", "a", V2);
                        SdkSuites.AssertEqual("DELETE /v1.0/containers/docs/object?key=a&versionId=" + V2, handler.Last, "permanent delete route");
                        SdkSuites.Assert(removed.IsDeleteMarker && !removed.DeleteMarkerCreated && removed.DeleteMarkerVersionId == null, "marker removed (undelete)");

                        handler.Enqueue(204, "", new Dictionary<string, string> { { "x-pepperx-version-id", "null" } });
                        ObjectDeleteResult unversioned = await client.DeleteObjectWithResultAsync("docs", "a");
                        SdkSuites.Assert(unversioned.Deleted && !unversioned.IsDeleteMarker, "unversioned delete");
                        SdkSuites.AssertEqual("null", unversioned.VersionId, "null version");

                        handler.Enqueue(204, "");
                        SdkSuites.Assert(await client.DeleteObjectAsync("docs", "a"), "the bool delete still works");

                        handler.Enqueue(200, "{\"Key\":\"a\",\"SourceVersionId\":\"" + V1 + "\",\"VersionId\":\"" + V2 + "\"}");
                        ObjectVersionRestoreResult restored = await client.RestoreObjectVersionAsync("docs", "a", V1);
                        SdkSuites.AssertEqual("POST /v1.0/containers/docs/object/restore?key=a&versionId=" + V1, handler.Last, "restore route");
                        SdkSuites.AssertEqual(V1, restored.SourceVersionId, "source");
                        SdkSuites.AssertEqual(V2, restored.VersionId, "new version");

                        handler.Enqueue(200, "{\"Id\":\"b1\",\"State\":\"Completed\"}");
                        await client.CreateBackupAsync(new BackupCreateRequest { Container = "docs", IncludeVersions = true });
                        SdkSuites.Assert(handler.LastBody.Contains("\"IncludeVersions\":true"), "IncludeVersions sent");
                    }
                }),

                Unit("WardenEnums", "The Warden ObjectVersion resource type and ObjectVersionDeleted audit event", () =>
                {
                    SdkSuites.Assert(Enum.TryParse("ObjectVersion", false, out WardenResourceTypeEnum resource) && resource == WardenResourceTypeEnum.ObjectVersion, "ObjectVersion");
                    SdkSuites.Assert(Enum.TryParse("ObjectVersionDeleted", false, out WardenAuditEventTypeEnum audit) && audit == WardenAuditEventTypeEnum.ObjectVersionDeleted, "ObjectVersionDeleted");
                    SdkSuites.Assert(Enum.TryParse("Script", false, out WardenResourceTypeEnum script) && script == WardenResourceTypeEnum.Script, "Script");
                    SdkSuites.Assert(Enum.TryParse("Snapshot", false, out WardenResourceTypeEnum snapshot) && snapshot == WardenResourceTypeEnum.Snapshot, "Snapshot");
                    SdkSuites.Assert(Enum.TryParse("SnapshotContent", false, out WardenResourceTypeEnum inside) && inside == WardenResourceTypeEnum.SnapshotContent, "SnapshotContent");
                    SdkSuites.Assert(Enum.TryParse("ScriptManaged", false, out WardenAuditEventTypeEnum managed) && managed == WardenAuditEventTypeEnum.ScriptManaged, "ScriptManaged");
                    return Task.CompletedTask;
                }),

                Unit("Websocket", "The WebSocket operations send VersionId and read the results", async () =>
                {
                    using (FakeWebsocketServer server = new FakeWebsocketServer(Answer))
                    await using (PepperXWebsocketClient ws = new PepperXWebsocketClient(server.Url))
                    {
                        await ws.ConnectAsync();

                        SdkSuites.AssertEqual(ContainerVersioningStateEnum.Enabled, await ws.SetContainerVersioningAsync("docs", ContainerVersioningStateEnum.Enabled), "set state");
                        JsonObject sent = server.Last!;
                        SdkSuites.AssertEqual("ContainerVersioningUpdate", sent["Operation"]!.GetValue<string>(), "operation");
                        SdkSuites.AssertEqual("Enabled", sent["Body"]!["State"]!.GetValue<string>(), "body state");

                        SdkSuites.AssertEqual(ContainerVersioningStateEnum.Enabled, await ws.ReadContainerVersioningAsync("docs"), "read state");
                        SdkSuites.AssertEqual("ContainerVersioningRead", server.Last!["Operation"]!.GetValue<string>(), "read operation");

                        ContainerRetentionSettings retention = await ws.SetContainerRetentionAsync("docs", new ContainerRetentionSettings { NewerNoncurrentVersions = 3 });
                        SdkSuites.AssertEqual("ContainerRetentionUpdate", server.Last!["Operation"]!.GetValue<string>(), "retention operation");
                        SdkSuites.AssertEqual(3, server.Last!["Body"]!["NewerNoncurrentVersions"]!.GetValue<int>(), "retention body");
                        SdkSuites.AssertEqual(3, retention.NewerNoncurrentVersions, "retention result");
                        await ws.ReadContainerRetentionAsync("docs");
                        SdkSuites.AssertEqual("ContainerRetentionRead", server.Last!["Operation"]!.GetValue<string>(), "retention read operation");

                        ObjectVersionPage page = await ws.ListKeyVersionsAsync("docs", "logs/a.txt", new ObjectVersionQuery { MaxResults = 2 });
                        SdkSuites.AssertEqual("ObjectVersionList", server.Last!["Operation"]!.GetValue<string>(), "list operation");
                        SdkSuites.AssertEqual("logs/a.txt", server.Last!["Key"]!.GetValue<string>(), "list key");
                        SdkSuites.AssertEqual(2, server.Last!["Body"]!["MaxResults"]!.GetValue<int>(), "list body");
                        SdkSuites.AssertEqual(2, page.Versions.Count, "page");

                        byte[]? data = await ws.ReadObjectAsync("docs", "a", V1);
                        SdkSuites.AssertEqual(V1, server.Last!["VersionId"]!.GetValue<string>(), "read VersionId");
                        SdkSuites.AssertEqual("old", Encoding.UTF8.GetString(data!), "read payload");
                        ObjectReadResult? result = await ws.ReadObjectResultAsync("docs", "a", V1);
                        SdkSuites.AssertEqual(V1, result!.VersionId, "read result VersionId");

                        await ws.ReadObjectAsync("docs", "a");
                        SdkSuites.Assert(server.Last!["VersionId"] == null, "no VersionId without one");

                        ObjectMetadata? meta = await ws.ReadObjectMetadataAsync("docs", "a", V1);
                        SdkSuites.AssertEqual("ObjectReadMetadata", server.Last!["Operation"]!.GetValue<string>(), "metadata operation");
                        SdkSuites.AssertEqual(V1, meta!.VersionId, "metadata VersionId");

                        ObjectDeleteResult deleted = await ws.DeleteObjectWithResultAsync("docs", "a");
                        SdkSuites.Assert(deleted.Deleted && deleted.DeleteMarkerCreated && deleted.IsDeleteMarker, "marker created");
                        SdkSuites.AssertEqual(V2, deleted.DeleteMarkerVersionId, "marker version");
                        SdkSuites.Assert(await ws.DeleteObjectAsync("docs", "a"), "the bool delete still works");

                        ObjectDeleteResult permanent = await ws.DeleteObjectWithResultAsync("docs", "a", V2);
                        SdkSuites.AssertEqual(V2, server.Last!["VersionId"]!.GetValue<string>(), "delete VersionId");
                        SdkSuites.AssertEqual(V1, permanent.PromotedVersionId, "promoted version");

                        ObjectVersionRestoreResult restored = await ws.RestoreObjectVersionAsync("docs", "a", V1);
                        SdkSuites.AssertEqual("ObjectVersionRestore", server.Last!["Operation"]!.GetValue<string>(), "restore operation");
                        SdkSuites.AssertEqual(V1, server.Last!["VersionId"]!.GetValue<string>(), "restore VersionId");
                        SdkSuites.AssertEqual(V2, restored.VersionId, "restored version");

                        try
                        {
                            await ws.ReadObjectAsync("docs", "missing", V1);
                            throw new Exception("expected NoSuchVersionException");
                        }
                        catch (NoSuchVersionException)
                        {
                        }
                        SdkSuites.Assert(await ws.ReadObjectAsync("docs", "missing") == null, "a plain 404 is null");

                        try
                        {
                            await ws.ReadObjectAsync("docs", "marker", V1);
                            throw new Exception("expected MethodNotAllowedException");
                        }
                        catch (MethodNotAllowedException ex)
                        {
                            SdkSuites.AssertEqual(405, ex.StatusCode, "status");
                        }
                    }
                })
            });
        }

        /// <summary>
        /// Build the live suite: the versioning lifecycle over REST and WebSockets against the node at
        /// <c>PEPPERX_URL</c>.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor(L, "SDK: object versioning against a node", new List<TestCaseDescriptor>
            {
                Live("Unversioned", "An unversioned container: state, retention, null versions, and an ordinary delete", async ct =>
                {
                    using (PepperXRestClient client = SdkSuites.Rest())
                    {
                        string container = SdkSuites.NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            SdkSuites.AssertEqual(ContainerVersioningStateEnum.Unversioned, await client.ReadContainerVersioningAsync(container, ct), "starts unversioned");
                            ContainerRetentionSettings retention = await client.SetContainerRetentionAsync(container, new ContainerRetentionSettings { NoncurrentVersionExpirationDays = 30, NewerNoncurrentVersions = 5, ExpiredObjectDeleteMarkerCleanup = true }, ct);
                            SdkSuites.AssertEqual(30, retention.NoncurrentVersionExpirationDays, "retention stored");
                            ContainerResponse? record = await client.ReadContainerAsync(container, ct);
                            SdkSuites.AssertEqual(5, record!.NewerNoncurrentVersions, "the container record carries retention");

                            ObjectWriteResponse write = await client.WriteObjectAsync(container, "a.txt", Encoding.UTF8.GetBytes("one"), null, ct);
                            SdkSuites.AssertEqual("null", write.VersionId, "an unversioned write is version null");
                            ObjectVersionPage page = await client.ListObjectVersionsAsync(container, null, ct);
                            SdkSuites.AssertEqual(1, page.Versions.Count, "one version");
                            SdkSuites.AssertEqual("null", page.Versions[0].VersionId, "listed as null");
                            ObjectReadResult? read = await client.ReadObjectAsync(container, "a.txt", "null", ct);
                            SdkSuites.AssertEqual("one", Encoding.UTF8.GetString(read!.Data), "read the null version");

                            try
                            {
                                await client.ReadObjectAsync(container, "a.txt", V1, ct);
                                throw new Exception("expected NoSuchVersionException");
                            }
                            catch (NoSuchVersionException)
                            {
                            }

                            ObjectDeleteResult deleted = await client.DeleteObjectWithResultAsync(container, "a.txt", null, ct);
                            SdkSuites.Assert(deleted.Deleted && !deleted.DeleteMarkerCreated, "an unversioned delete leaves no marker");
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Live("RestLifecycle", "REST: enable, overwrite, list, read an old version, delete to a marker, undelete, restore", async ct =>
                {
                    using (PepperXRestClient client = SdkSuites.Rest())
                    {
                        string container = SdkSuites.NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            SdkSuites.AssertEqual(ContainerVersioningStateEnum.Enabled, await client.SetContainerVersioningAsync(container, ContainerVersioningStateEnum.Enabled, ct), "enabled");
                            ObjectWriteResponse first = await client.WriteObjectAsync(container, "doc.txt", Encoding.UTF8.GetBytes("v1"), null, ct);
                            ObjectWriteResponse second = await client.WriteObjectAsync(container, "doc.txt", Encoding.UTF8.GetBytes("v2"), null, ct);
                            SdkSuites.Assert(first.VersionId != "null" && second.VersionId != "null" && first.VersionId != second.VersionId, "two version IDs");

                            List<ObjectVersion> versions = new List<ObjectVersion>();
                            await foreach (ObjectVersion v in client.AllObjectVersionsAsync(container, new ObjectVersionQuery { MaxResults = 1 }, ct)) versions.Add(v);
                            SdkSuites.AssertEqual(2, versions.Count, "two versions across pages of one");
                            SdkSuites.AssertEqual(second.VersionId, versions[0].VersionId, "newest first");
                            SdkSuites.Assert(versions[0].IsLatest && !versions[1].IsLatest, "IsLatest");

                            ObjectReadResult? old = await client.ReadObjectAsync(container, "doc.txt", first.VersionId, ct);
                            SdkSuites.AssertEqual("v1", Encoding.UTF8.GetString(old!.Data), "read the old version");
                            SdkSuites.AssertEqual(first.VersionId, old.VersionId, "read VersionId");

                            ObjectDeleteResult marker = await client.DeleteObjectWithResultAsync(container, "doc.txt", null, ct);
                            SdkSuites.Assert(marker.DeleteMarkerCreated && marker.DeleteMarkerVersionId != null, "a delete leaves a marker");
                            SdkSuites.Assert(await client.ReadObjectAsync(container, "doc.txt", ct) == null, "the key reads as absent");
                            try
                            {
                                await client.ReadObjectAsync(container, "doc.txt", marker.DeleteMarkerVersionId, ct);
                                throw new Exception("expected MethodNotAllowedException");
                            }
                            catch (MethodNotAllowedException ex)
                            {
                                SdkSuites.Assert(ex.IsDeleteMarker, "x-pepperx-delete-marker on the 405");
                            }
                            ObjectMetadata? markerMeta = await client.ReadObjectMetadataAsync(container, "doc.txt", marker.DeleteMarkerVersionId, ct);
                            SdkSuites.Assert(markerMeta!.IsDeleteMarker, "marker metadata");

                            ObjectDeleteResult undelete = await client.DeleteObjectWithResultAsync(container, "doc.txt", marker.DeleteMarkerVersionId, ct);
                            SdkSuites.Assert(undelete.IsDeleteMarker && !undelete.DeleteMarkerCreated, "the marker was removed");
                            ObjectReadResult? back = await client.ReadObjectAsync(container, "doc.txt", ct);
                            SdkSuites.AssertEqual("v2", Encoding.UTF8.GetString(back!.Data), "undeleted");

                            ObjectVersionRestoreResult restored = await client.RestoreObjectVersionAsync(container, "doc.txt", first.VersionId, ct);
                            SdkSuites.AssertEqual(first.VersionId, restored.SourceVersionId, "restore source");
                            ObjectReadResult? now = await client.ReadObjectAsync(container, "doc.txt", ct);
                            SdkSuites.AssertEqual("v1", Encoding.UTF8.GetString(now!.Data), "restored to v1");
                            SdkSuites.AssertEqual(restored.VersionId, now.VersionId, "the restore is the current version");

                            ContainerResponse? record = await client.ReadContainerAsync(container, ct);
                            SdkSuites.AssertEqual(ContainerVersioningStateEnum.Enabled, record!.VersioningState, "record state");
                            SdkSuites.Assert(record.NoncurrentVersionCount >= 2, "noncurrent versions counted");

                            try
                            {
                                await client.SetContainerVersioningAsync(container, ContainerVersioningStateEnum.Unversioned, ct);
                                throw new Exception("expected InvalidVersioningTransitionException");
                            }
                            catch (InvalidVersioningTransitionException)
                            {
                            }
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Live("StructuredVersion", "REST: a hash written twice keeps the first value, read by version ID as its envelope", async ct =>
                {
                    using (PepperXRestClient client = SdkSuites.Rest())
                    {
                        string container = SdkSuites.NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            await client.SetContainerVersioningAsync(container, ContainerVersioningStateEnum.Enabled, ct);
                            HashValue firstValue = new HashValue();
                            firstValue.Fields["name"] = "Ada";
                            HashValue secondValue = new HashValue();
                            secondValue.Fields["name"] = "Ada Lovelace";
                            await client.WriteValueAsync(container, "user:42", firstValue, null, ct);
                            await client.WriteValueAsync(container, "user:42", secondValue, null, ct);

                            // The version IDs come from the listing: newest first, the first write now noncurrent.
                            ObjectVersionPage page = await client.ListObjectVersionsAsync(container, new ObjectVersionQuery { Prefix = "user:42" }, ct);
                            SdkSuites.AssertEqual(2, page.Versions.Count, "two versions of the hash");
                            SdkSuites.Assert(page.Versions[0].IsLatest && !page.Versions[1].IsLatest, "the first write is noncurrent");
                            SdkSuites.AssertEqual(ValueTypeEnum.Hash, page.Versions[1].ValueType, "listed as a hash");
                            ObjectVersion first = page.Versions[1];
                            SdkSuites.Assert(first.VersionId != "null" && first.VersionId != page.Versions[0].VersionId, "two version IDs");

                            ObjectReadResult? old = await client.ReadObjectAsync(container, "user:42", first.VersionId, ct);
                            SdkSuites.Assert(old != null, "the old version reads");
                            SdkSuites.AssertEqual(first.VersionId, old!.VersionId, "read VersionId");
                            SdkSuites.AssertEqual(ValueTypeEnum.Hash, old.ValueType, "a hash version");
                            SdkSuites.Assert(old.ContentType != null && old.ContentType.StartsWith("application/vnd.pepperx.value+json", StringComparison.OrdinalIgnoreCase), "the envelope content type");
                            HashValue? envelope = ValueEnvelope.Parse(Encoding.UTF8.GetString(old.Data)) as HashValue;
                            SdkSuites.Assert(envelope != null, "the body is a hash envelope");
                            SdkSuites.AssertEqual("Ada", envelope!.Fields["name"], "the hash as it was");
                            SdkSuites.AssertEqual(1, envelope.Fields.Count, "one field");

                            ObjectReadResult? now = await client.ReadObjectAsync(container, "user:42", ct);
                            HashValue? current = ValueEnvelope.Parse(Encoding.UTF8.GetString(now!.Data)) as HashValue;
                            SdkSuites.AssertEqual("Ada Lovelace", current!.Fields["name"], "the current value");
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Live("WebsocketLifecycle", "WebSockets: enable, overwrite, list a key, read an old version, delete, restore", async ct =>
                {
                    using (PepperXRestClient rest = SdkSuites.Rest())
                    await using (PepperXWebsocketClient ws = SdkSuites.Websocket())
                    {
                        await ws.ConnectAsync(ct);
                        string container = SdkSuites.NewContainerName();
                        await rest.CreateContainerAsync(container, null, ct);
                        try
                        {
                            SdkSuites.AssertEqual(ContainerVersioningStateEnum.Enabled, await ws.SetContainerVersioningAsync(container, ContainerVersioningStateEnum.Enabled, ct), "enabled");
                            ObjectWriteResponse first = await ws.WriteObjectAsync(container, "k", Encoding.UTF8.GetBytes("one"), null, ct);
                            await ws.WriteObjectAsync(container, "k", Encoding.UTF8.GetBytes("two"), null, ct);

                            ObjectVersionPage page = await ws.ListKeyVersionsAsync(container, "k", null, ct);
                            SdkSuites.AssertEqual(2, page.Versions.Count, "two versions of k");
                            SdkSuites.AssertEqual("one", Encoding.UTF8.GetString((await ws.ReadObjectAsync(container, "k", first.VersionId, ct))!), "old version");

                            ObjectDeleteResult deleted = await ws.DeleteObjectWithResultAsync(container, "k", null, ct);
                            SdkSuites.Assert(deleted.DeleteMarkerCreated, "marker created");
                            SdkSuites.Assert(await ws.ReadObjectAsync(container, "k", ct) == null, "absent");

                            ObjectVersionRestoreResult restored = await ws.RestoreObjectVersionAsync(container, "k", first.VersionId, ct);
                            SdkSuites.AssertEqual("one", Encoding.UTF8.GetString((await ws.ReadObjectAsync(container, "k", ct))!), "restored");
                            SdkSuites.Assert(restored.VersionId != first.VersionId, "a new version");
                        }
                        finally
                        {
                            await rest.DeleteContainerAsync(container, true, ct);
                        }
                    }
                })
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Live(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!String.Equals(Environment.GetEnvironmentVariable("PEPPERX_VERSIONING"), "1", StringComparison.Ordinal))
            {
                return new TestCaseDescriptor(L, caseId, displayName, _ => Task.CompletedTask,
                    skip: true, skipReason: "Set PEPPERX_VERSIONING=1 to run against a node with the versioning engine (S3_VERSIONING_PLAN.md V1 to V3)");
            }
            return SdkSuites.Case(L, caseId, displayName, body);
        }

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(U, caseId, displayName, _ => body());
        }

        private static async Task<T> ExpectAsync<T>(Func<Task> action, string what) where T : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (T ex)
            {
                return ex;
            }

            throw new Exception("Assertion failed: " + what + " must throw " + typeof(T).Name);
        }

        private static JsonObject Answer(JsonObject request)
        {
            string operation = request["Operation"]!.GetValue<string>();
            string? key = request["Key"]?.GetValue<string>();
            string? versionId = request["VersionId"]?.GetValue<string>();
            JsonObject response = new JsonObject
            {
                ["RequestId"] = request["RequestId"]!.GetValue<string>(),
                ["Operation"] = operation,
                ["Success"] = true,
                ["StatusCode"] = 200
            };

            if (key == "missing" || key == "marker")
            {
                bool marker = key == "marker";
                response["Success"] = false;
                response["StatusCode"] = marker ? 405 : 404;
                string code = marker ? "MethodNotAllowed" : (versionId != null ? "NoSuchVersion" : "NotFound");
                response["Error"] = new JsonObject { ["Error"] = code, ["Message"] = code };
                return response;
            }

            switch (operation)
            {
                case "ContainerVersioningRead":
                case "ContainerVersioningUpdate":
                    response["Result"] = new JsonObject { ["State"] = "Enabled" };
                    break;
                case "ContainerRetentionRead":
                case "ContainerRetentionUpdate":
                    response["Result"] = new JsonObject { ["NoncurrentVersionExpirationDays"] = null, ["NewerNoncurrentVersions"] = 3, ["ExpiredObjectDeleteMarkerCleanup"] = false };
                    break;
                case "ObjectVersionList":
                    response["Result"] = JsonNode.Parse(PageJson);
                    break;
                case "ObjectRead":
                    response["DataBase64"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(versionId == null ? "cur" : "old"));
                    response["Result"] = new JsonObject { ["VersionId"] = versionId ?? "null" };
                    break;
                case "ObjectReadMetadata":
                    response["Result"] = new JsonObject { ["Key"] = key, ["VersionId"] = versionId ?? "null" };
                    break;
                case "ObjectDelete":
                    response["StatusCode"] = 204;
                    response["Result"] = versionId == null
                        ? new JsonObject { ["Deleted"] = true, ["VersionId"] = V2, ["IsDeleteMarker"] = true, ["DeleteMarkerCreated"] = true, ["DeleteMarkerVersionId"] = V2 }
                        : new JsonObject { ["Deleted"] = true, ["VersionId"] = versionId, ["PromotedVersionId"] = V1 };
                    break;
                case "ObjectVersionRestore":
                    response["Result"] = new JsonObject { ["Key"] = key, ["SourceVersionId"] = versionId, ["VersionId"] = V2 };
                    break;
            }

            return response;
        }

        #endregion

        #region Private-Types

        private sealed class RecordedRequest
        {
            internal string Line { get; set; } = String.Empty;

            internal string Body { get; set; } = String.Empty;
        }

        private sealed class Recorder : HttpMessageHandler
        {
            internal List<RecordedRequest> Requests { get; } = new List<RecordedRequest>();

            internal string Last
            {
                get
                {
                    return Requests.Count == 0 ? String.Empty : Requests[Requests.Count - 1].Line;
                }
            }

            internal string LastBody
            {
                get
                {
                    return Requests.Count == 0 ? String.Empty : Requests[Requests.Count - 1].Body;
                }
            }

            private readonly Queue<(int Status, string Body, Dictionary<string, string>? Headers, string ContentType)> _Responses =
                new Queue<(int Status, string Body, Dictionary<string, string>? Headers, string ContentType)>();

            internal void Enqueue(int status, string body, Dictionary<string, string>? headers = null, string contentType = "application/json")
            {
                _Responses.Enqueue((status, body, headers, contentType));
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content == null ? String.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                Requests.Add(new RecordedRequest { Line = request.Method.Method + " " + request.RequestUri!.PathAndQuery, Body = body });
                if (_Responses.Count == 0) throw new InvalidOperationException("No response queued for " + request.Method + " " + request.RequestUri);
                (int status, string text, Dictionary<string, string>? headers, string contentType) = _Responses.Dequeue();
                HttpResponseMessage response = new HttpResponseMessage((HttpStatusCode)status);
                response.RequestMessage = request;
                response.Content = new StringContent(text, Encoding.UTF8, contentType);
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers) response.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
                return response;
            }
        }

        internal sealed class FakeWebsocketServer : IDisposable
        {
            private readonly HttpListener _Listener = new HttpListener();
            private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
            private readonly Func<JsonObject, JsonObject> _Answer;
            private readonly Func<JsonObject, IEnumerable<JsonObject>>? _PushesAfter;

            internal string Url { get; }

            internal JsonObject? Last { get; private set; }

            /// <param name="answer">The reply to each request.</param>
            /// <param name="pushesAfter">Server-pushed messages (for example notifications) sent after a request's reply, or null.</param>
            internal FakeWebsocketServer(Func<JsonObject, JsonObject> answer, Func<JsonObject, IEnumerable<JsonObject>>? pushesAfter = null)
            {
                _Answer = answer;
                _PushesAfter = pushesAfter;
                TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                _Listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                _Listener.Start();
                Url = "ws://127.0.0.1:" + port + "/";
                _ = Task.Run(AcceptAsync);
            }

            public void Dispose()
            {
                _Cts.Cancel();
                try { _Listener.Stop(); } catch (ObjectDisposedException) { }
                _Listener.Close();
                _Cts.Dispose();
            }

            private async Task AcceptAsync()
            {
                while (!_Cts.IsCancellationRequested)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await _Listener.GetContextAsync();
                    }
                    catch (Exception)
                    {
                        return;
                    }
                    if (!context.Request.IsWebSocketRequest)
                    {
                        context.Response.StatusCode = 400;
                        context.Response.Close();
                        continue;
                    }
                    HttpListenerWebSocketContext ws = await context.AcceptWebSocketAsync(null);
                    _ = Task.Run(() => ServeAsync(ws.WebSocket));
                }
            }

            private async Task ServeAsync(WebSocket socket)
            {
                byte[] buffer = new byte[65536];
                try
                {
                    while (socket.State == WebSocketState.Open && !_Cts.IsCancellationRequested)
                    {
                        using (MemoryStream ms = new MemoryStream())
                        {
                            WebSocketReceiveResult result;
                            do
                            {
                                result = await socket.ReceiveAsync(buffer, _Cts.Token);
                                if (result.MessageType == WebSocketMessageType.Close)
                                {
                                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                                    return;
                                }
                                ms.Write(buffer, 0, result.Count);
                            }
                            while (!result.EndOfMessage);

                            JsonObject request = JsonNode.Parse(Encoding.UTF8.GetString(ms.ToArray()))!.AsObject();
                            Last = request;
                            byte[] payload = Encoding.UTF8.GetBytes(_Answer(request).ToJsonString());
                            await socket.SendAsync(payload, WebSocketMessageType.Text, true, _Cts.Token);
                            if (_PushesAfter != null)
                            {
                                foreach (JsonObject push in _PushesAfter(request))
                                {
                                    await socket.SendAsync(Encoding.UTF8.GetBytes(push.ToJsonString()), WebSocketMessageType.Text, true, _Cts.Token);
                                }
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // The client went away or the server is stopping.
                }
            }
        }

        #endregion
    }
}
