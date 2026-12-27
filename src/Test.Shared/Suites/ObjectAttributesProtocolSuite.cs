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
    using Amazon.S3;
    using Amazon.S3.Model;
    using Touchstone.Core;

    /// <summary>
    /// T-ATTR-P: the per-object fields of S3_IMPROVEMENTS_PLAN.md S06 (user metadata and content headers, and the
    /// checksum and part layout in object metadata) on REST, WebSockets, and MCP (S07, D5): raw and JSON writes, reads,
    /// heads, the metadata route and its version reads, listings, refusals (reserved names, the size limit, structured
    /// values per D9), an S3 copy carrying them, and OpenAPI and MCP schemas. Runs on the Durable target and,
    /// retargeted, on the Memory target.
    /// </summary>
    public static class ObjectAttributesProtocolSuite
    {
        #region Private-Members

        private const string SuiteId = "ObjectAttributesProtocol";
        private const string DisplayName = "Object attributes on REST, WebSockets, and MCP (S07)";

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
                return new TestSuiteDescriptor(SuiteId, DisplayName, new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(SuiteId, "Unavailable", "Object attribute protocols (database unavailable)", _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable")
                });
            }

            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: DisplayName,
                cases: new List<TestCaseDescriptor>
                {
                    Case("RestRawWrite", "Raw PUT stores the content headers and x-pepperx-user-* headers; GET, HEAD, metadata, and listings return them", RestRawWriteAsync),
                    Case("RestJsonWrite", "JSON POST stores UserMetadata and the content header fields; reads return them", RestJsonWriteAsync),
                    Case("RestRefusals", "Reserved and malformed names are 400, oversized user metadata 413, structured values 400; nothing is committed", RestRefusalsAsync),
                    Case("RestStructuredRequestDirectives", "A raw envelope PUT ignores Cache-Control, Pragma, and Expires (not stored); other fields and the JSON CacheControl field are still 400", RestStructuredRequestDirectivesAsync),
                    Case("RestVersions", "Each version keeps its own fields: version GET, HEAD, and metadata; restore carries them", RestVersionsAsync),
                    Case("RestMetadataUpdateKeeps", "A labels, tags, or metadata object update keeps the fields; an overwrite without them clears them", RestMetadataUpdateKeepsAsync),
                    Case("WsWriteRead", "WebSocket ObjectWrite stores the fields; ObjectRead and ObjectReadMetadata return them; a structured write with them is 400", WsWriteReadAsync),
                    Case("McpWriteRead", "MCP pepperx_object_write stores the fields; read and read_metadata return them; a structured write with them is an error", McpWriteReadAsync),
                    Case("S3CopyAcrossSurfaces", "Written over REST, copied over S3 (CopyObject), read over REST, WebSockets, and MCP", S3CopyAcrossSurfacesAsync),
                    Case("S3FileAttributes", "FP1.9: x-pepperx-file-* headers on PutObject, CreateMultipartUpload, and CopyObject; a copy keeps the source's mode", S3FileAttributesAsync),
                    Case("CloneRestoreFileAttributes", "FP1.9: clones of live data and of a snapshot, and (Durable) backup restores, keep each object's file attributes", CloneRestoreFileAttributesAsync),
                    Case("RestFileAttributes", "FP1.6: x-pepperx-file-* headers set file attributes on a raw PUT; GET, HEAD, and metadata return them; PUT metadata changes them in place", RestFileAttributesAsync),
                    Case("Schemas", "OpenAPI documents the headers and fields; the MCP write tool declares them", SchemasAsync),
                    Case("DefaultChecksum", "S10.6: REST (raw PUT and JSON POST), WebSocket, and MCP string writes store a full-object CRC64NVME, the value S3 HeadObject returns; structured writes store none (D9); S3.DefaultChecksumAlgorithm None turns it off on REST too", DefaultChecksumAsync)
                });
        }

        #endregion

        #region REST

        private static async Task RestFileAttributesAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string obj = "/v1.0/containers/" + name + "/object?key=f.txt";
                HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, obj) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("hello")) };
                put.Headers.TryAddWithoutValidation("x-pepperx-file-mode", "0600");
                put.Headers.TryAddWithoutValidation("x-pepperx-file-uid", "7");
                put.Headers.TryAddWithoutValidation("x-pepperx-file-mtime", "2026-01-02T03:04:05Z");
                HttpResponseMessage written = await http.SendAsync(put, ct);
                Check.Equal(HttpStatusCode.Created, written.StatusCode, "raw PUT: " + await written.Content.ReadAsStringAsync(ct));

                HttpResponseMessage get = await http.GetAsync(obj, ct);
                Check.Equal("0600", Header(get, "x-pepperx-file-mode"), "GET mode");
                Check.Equal("7", Header(get, "x-pepperx-file-uid"), "GET uid");
                Check.Equal("0", Header(get, "x-pepperx-file-gid"), "GET gid");
                Check.True((Header(get, "x-pepperx-file-mtime") ?? String.Empty).StartsWith("2026-01-02T03:04:05", StringComparison.Ordinal), "GET mtime");
                Check.NotNull(Header(get, "x-pepperx-object-id"), "GET object id");
                Check.NotNull(Header(get, "x-pepperx-change-counter"), "GET change counter");
                using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, obj))
                {
                    HttpResponseMessage headResponse = await http.SendAsync(head, ct);
                    Check.Equal("0600", Header(headResponse, "x-pepperx-file-mode"), "HEAD mode");
                }

                string metaPath = "/v1.0/containers/" + name + "/object/metadata?key=f.txt";
                JsonElement meta = await JsonAsync(await http.GetAsync(metaPath, ct), ct);
                Check.Equal("0600", meta.GetProperty("FileAttributes").GetProperty("Mode").GetString(), "metadata FileAttributes");

                HttpResponseMessage chmod = await http.PutAsync(metaPath, Json("{\"FileAttributes\":{\"Mode\":\"0640\",\"Gid\":2000}}"), ct);
                Check.Equal(HttpStatusCode.OK, chmod.StatusCode, "PUT metadata FileAttributes: " + await chmod.Content.ReadAsStringAsync(ct));
                HttpResponseMessage after = await http.GetAsync(obj, ct);
                Check.Equal("0640", Header(after, "x-pepperx-file-mode"), "mode changed");
                Check.Equal("2000", Header(after, "x-pepperx-file-gid"), "group changed");
                Check.Equal("hello", await after.Content.ReadAsStringAsync(ct), "content unchanged");

                HttpResponseMessage readOnly = await http.PutAsync(metaPath, Json("{\"FileAttributes\":{\"BirthUtc\":\"2026-01-01T00:00:00Z\"}}"), ct);
                Check.Equal(HttpStatusCode.BadRequest, readOnly.StatusCode, "a read-only field is 400");
                Check.True((await readOnly.Content.ReadAsStringAsync(ct)).Contains("BirthUtc", StringComparison.Ordinal), "the refusal names the field");

                HttpRequestMessage bad = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + name + "/object?key=bad") { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("x")) };
                bad.Headers.TryAddWithoutValidation("x-pepperx-file-mode", "rwx");
                Check.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(bad, ct)).StatusCode, "a bad mode header is 400");
                Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/v1.0/containers/" + name + "/object?key=bad", ct)).StatusCode, "and nothing was written");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestRawWriteAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string obj = "/v1.0/containers/" + name + "/object?key=dir/report.txt";
                HttpResponseMessage put = await http.SendAsync(RawPut(obj, "hello", true), ct);
                Check.Equal(HttpStatusCode.Created, put.StatusCode, "raw PUT: " + await put.Content.ReadAsStringAsync(ct));

                HttpResponseMessage get = await http.GetAsync(obj, ct);
                Check.Equal(HttpStatusCode.OK, get.StatusCode, "GET");
                Check.Equal("hello", await get.Content.ReadAsStringAsync(ct), "GET body");
                CheckHeaders(get, "GET");
                string? expose = Header(get, "Access-Control-Expose-Headers");
                Check.True(expose != null && expose.Contains("x-pepperx-user-color", StringComparison.OrdinalIgnoreCase) && expose.Contains("Content-Disposition", StringComparison.OrdinalIgnoreCase) && expose.Contains("x-pepperx-version-id", StringComparison.OrdinalIgnoreCase), "CORS exposes the per-object headers with the fixed list: " + expose);

                using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, obj))
                {
                    HttpResponseMessage headResponse = await http.SendAsync(head, ct);
                    Check.Equal(HttpStatusCode.OK, headResponse.StatusCode, "HEAD");
                    CheckHeaders(headResponse, "HEAD");
                }

                JsonElement meta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=dir/report.txt", ct), ct);
                CheckJson(meta, "metadata");
                // S10.6: a REST write stores the default CRC64NVME, as an S3 PutObject does.
                Check.Equal(PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Crc64Nvme, Encoding.UTF8.GetBytes("hello")), meta.GetProperty("ChecksumValue").GetString(), "the default CRC64NVME");
                Check.False(meta.TryGetProperty("PartCount", out _), "no part layout: omitted");

                JsonElement list = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/objects?prefix=dir/", ct), ct);
                JsonElement listed = list.GetProperty("Objects")[0];
                Check.Equal("blue", listed.GetProperty("UserMetadata").GetProperty("color").GetString(), "listing carries user metadata");
                Check.Equal("attachment; filename=\"report.txt\"", listed.GetProperty("ContentDisposition").GetString(), "listing carries content headers");

                // A plain write carries none of them.
                await http.PutAsync("/v1.0/containers/" + name + "/object?key=plain", new ByteArrayContent(Encoding.UTF8.GetBytes("x")), ct);
                HttpResponseMessage plain = await http.GetAsync("/v1.0/containers/" + name + "/object?key=plain", ct);
                Check.True(Header(plain, "x-pepperx-user-color") == null && Header(plain, "Content-Disposition") == null, "a plain object has no fields");
                JsonElement plainMeta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=plain", ct), ct);
                Check.False(plainMeta.TryGetProperty("UserMetadata", out _), "UserMetadata omitted when unset");
                Check.False(plainMeta.TryGetProperty("CacheControl", out _), "CacheControl omitted when unset");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestJsonWriteAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string body = JsonSerializer.Serialize(new
                {
                    DataBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("hello")),
                    ContentType = "text/plain",
                    UserMetadata = new Dictionary<string, string> { { "Color", "blue" }, { "mtime", "1700000000" } },
                    ContentDisposition = "attachment; filename=\"report.txt\"",
                    ContentEncoding = "identity",
                    ContentLanguage = "en-US",
                    CacheControl = "max-age=60",
                    ExpiresHeader = "Thu, 01 Dec 2033 16:00:00 GMT"
                });
                HttpResponseMessage post = await http.PostAsync("/v1.0/containers/" + name + "/object?key=dir/report.txt", Json(body), ct);
                Check.Equal(HttpStatusCode.Created, post.StatusCode, "JSON POST: " + await post.Content.ReadAsStringAsync(ct));

                HttpResponseMessage get = await http.GetAsync("/v1.0/containers/" + name + "/object?key=dir/report.txt", ct);
                CheckHeaders(get, "GET after JSON write");
                CheckJson(await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=dir/report.txt", ct), ct), "metadata after JSON write");

                // A non-ASCII value round-trips through JSON (headers are best kept US-ASCII).
                string accented = JsonSerializer.Serialize(new { DataBase64 = "", UserMetadata = new Dictionary<string, string> { { "title", "café" } } });
                Check.Equal(HttpStatusCode.Created, (await http.PostAsync("/v1.0/containers/" + name + "/object?key=accent", Json(accented), ct)).StatusCode, "non-ASCII value");
                JsonElement accentMeta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=accent", ct), ct);
                Check.Equal("café", accentMeta.GetProperty("UserMetadata").GetProperty("title").GetString(), "non-ASCII value in metadata");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestRefusalsAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string obj = "/v1.0/containers/" + name + "/object?key=refused";
                await ExpectErrorAsync(await http.SendAsync(Put(obj, "x", "x-pepperx-user-pepperx-ttl-seconds", "5"), ct), 400, "BadRequest", "reserved name", ct);
                await ExpectErrorAsync(await http.SendAsync(Put(obj, "x", "x-pepperx-user-a", new string('v', 2048)), ct), 413, "TooLarge", "user metadata over 2048 bytes", ct);
                await ExpectErrorAsync(await http.PostAsync(obj, Json(JsonSerializer.Serialize(new { DataBase64 = "", UserMetadata = new Dictionary<string, string> { { "bad name", "v" } } })), ct), 400, "BadRequest", "a space in a name", ct);
                await ExpectErrorAsync(await http.PostAsync(obj, Json(JsonSerializer.Serialize(new { DataBase64 = "", UserMetadata = new Dictionary<string, string> { { "A", "1" }, { "a", "2" } } })), ct), 400, "BadRequest", "names differing by case", ct);

                // D9: a structured value takes none of them.
                using (HttpRequestMessage envelope = new HttpRequestMessage(HttpMethod.Put, obj))
                {
                    envelope.Content = new StringContent("{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\"}}", Encoding.UTF8);
                    envelope.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.pepperx.value+json");
                    envelope.Headers.TryAddWithoutValidation("x-pepperx-user-color", "blue");
                    await ExpectErrorAsync(await http.SendAsync(envelope, ct), 400, "BadRequest", "raw envelope with user metadata", ct);
                }
                using (HttpRequestMessage envelope = new HttpRequestMessage(HttpMethod.Put, obj))
                {
                    envelope.Content = new StringContent("{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\"}}", Encoding.UTF8);
                    envelope.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.pepperx.value+json");
                    envelope.Content.Headers.TryAddWithoutValidation("Content-Disposition", "inline");
                    await ExpectErrorAsync(await http.SendAsync(envelope, ct), 400, "BadRequest", "raw envelope with Content-Disposition", ct);
                }
                await ExpectErrorAsync(await http.PostAsync(obj, Json(JsonSerializer.Serialize(new { ValueType = "Hash", Value = new { a = "1" }, ContentDisposition = "inline" })), ct), 400, "BadRequest", "JSON structured value with ContentDisposition", ct);

                Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=refused", ct)).StatusCode, "nothing committed");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestStructuredRequestDirectivesAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string obj = "/v1.0/containers/" + name + "/object?key=h";

                // Postman, Newman, and browsers send Cache-Control: no-cache on every request: a structured value
                // ignores the request directives instead of refusing them, and stores none of them.
                using (HttpRequestMessage envelope = EnvelopePut(obj))
                {
                    envelope.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
                    envelope.Headers.TryAddWithoutValidation("Pragma", "no-cache");
                    envelope.Content!.Headers.TryAddWithoutValidation("Expires", "Thu, 01 Jan 2099 00:00:00 GMT");
                    HttpResponseMessage written = await http.SendAsync(envelope, ct);
                    Check.Equal(HttpStatusCode.Created, written.StatusCode, "raw envelope with Cache-Control, Pragma, and Expires: " + await written.Content.ReadAsStringAsync(ct));
                }
                JsonElement meta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=h", ct), ct);
                Check.Equal("Hash", meta.GetProperty("ValueType").GetString(), "the hash was written");
                Check.False(meta.TryGetProperty("CacheControl", out _), "Cache-Control not stored on a structured value");
                Check.False(meta.TryGetProperty("ExpiresHeader", out _), "Expires not stored on a structured value");
                HttpResponseMessage head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, obj), ct);
                Check.Equal(HttpStatusCode.OK, head.StatusCode, "HEAD of the hash");
                Check.True(Header(head, "Expires") == null, "no stored Expires on HEAD of the hash");

                // Every other field is still refused (D9), with Cache-Control alongside it, and the hash is unchanged.
                using (HttpRequestMessage envelope = EnvelopePut(obj))
                {
                    envelope.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
                    envelope.Content!.Headers.TryAddWithoutValidation("Content-Language", "en");
                    HttpResponseMessage refused = await http.SendAsync(envelope, ct);
                    string body = await refused.Content.ReadAsStringAsync(ct);
                    Check.Equal(400, (int)refused.StatusCode, "raw envelope with Content-Language and Cache-Control: " + body);
                    Check.True(body.Contains("Content-Language", StringComparison.Ordinal), "the refusal names Content-Language: " + body);
                }
                using (HttpRequestMessage envelope = EnvelopePut(obj))
                {
                    envelope.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
                    envelope.Headers.TryAddWithoutValidation("x-pepperx-user-color", "blue");
                    await ExpectErrorAsync(await http.SendAsync(envelope, ct), 400, "BadRequest", "raw envelope with user metadata and Cache-Control", ct);
                }

                // The JSON fields are deliberate, not ambient: still refused for a structured value.
                await ExpectErrorAsync(await http.PostAsync("/v1.0/containers/" + name + "/object?key=j", Json(JsonSerializer.Serialize(new { ValueType = "Hash", Value = new { a = "1" }, CacheControl = "no-cache" })), ct), 400, "BadRequest", "JSON structured value with CacheControl", ct);
                await ExpectErrorAsync(await http.PostAsync("/v1.0/containers/" + name + "/object?key=j", Json(JsonSerializer.Serialize(new { ValueType = "Hash", Value = new { a = "1" }, ExpiresHeader = "Thu, 01 Jan 2099 00:00:00 GMT" })), ct), 400, "BadRequest", "JSON structured value with ExpiresHeader", ct);
                Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=j", ct)).StatusCode, "nothing committed for the JSON refusals");

                // A string still stores Cache-Control and Expires.
                using (HttpRequestMessage plain = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + name + "/object?key=s"))
                {
                    plain.Content = new ByteArrayContent(Encoding.UTF8.GetBytes("x"));
                    plain.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
                    plain.Content.Headers.TryAddWithoutValidation("Expires", "Thu, 01 Jan 2099 00:00:00 GMT");
                    Check.Equal(HttpStatusCode.Created, (await http.SendAsync(plain, ct)).StatusCode, "string with Cache-Control and Expires");
                }
                JsonElement stringMeta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=s", ct), ct);
                Check.Equal("no-cache", stringMeta.GetProperty("CacheControl").GetString(), "a string stores Cache-Control");
                Check.Equal("Thu, 01 Jan 2099 00:00:00 GMT", stringMeta.GetProperty("ExpiresHeader").GetString(), "a string stores Expires");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static HttpRequestMessage EnvelopePut(string path)
        {
            HttpRequestMessage envelope = new HttpRequestMessage(HttpMethod.Put, path);
            envelope.Content = new StringContent("{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\"}}", Encoding.UTF8);
            envelope.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.pepperx.value+json");
            return envelope;
        }

        private static async Task RestVersionsAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                await http.PutAsync("/v1.0/containers/" + name + "/versioning", Json("{\"State\":\"Enabled\"}"), ct);
                string obj = "/v1.0/containers/" + name + "/object?key=doc";
                string v1 = Header(await http.SendAsync(Put(obj, "one", "x-pepperx-user-gen", "1"), ct), "x-pepperx-version-id")!;
                string v2 = Header(await http.SendAsync(Put(obj, "two", "x-pepperx-user-gen", "2"), ct), "x-pepperx-version-id")!;
                Check.True(v1 != v2, "two versions");

                Check.Equal("1", Header(await http.GetAsync(obj + "&versionId=" + v1, ct), "x-pepperx-user-gen"), "GET of the old version");
                Check.Equal("2", Header(await http.GetAsync(obj, ct), "x-pepperx-user-gen"), "GET of the current version");
                using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, obj + "&versionId=" + v1))
                {
                    Check.Equal("1", Header(await http.SendAsync(head, ct), "x-pepperx-user-gen"), "HEAD of the old version");
                }
                JsonElement oldMeta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=doc&versionId=" + v1, ct), ct);
                Check.Equal("1", oldMeta.GetProperty("UserMetadata").GetProperty("gen").GetString(), "metadata of the old version");

                // Restore copies the old version's fields to the new current version.
                HttpResponseMessage restore = await http.PostAsync("/v1.0/containers/" + name + "/object/restore?key=doc&versionId=" + v1, null, ct);
                Check.Equal(HttpStatusCode.OK, restore.StatusCode, "restore");
                Check.Equal("1", Header(await http.GetAsync(obj, ct), "x-pepperx-user-gen"), "the restored version carries the fields");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task RestMetadataUpdateKeepsAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string obj = "/v1.0/containers/" + name + "/object?key=doc";
                Check.Equal(HttpStatusCode.Created, (await http.SendAsync(RawPut(obj, "hello", true), ct)).StatusCode, "write");
                HttpResponseMessage update = await http.PutAsync("/v1.0/containers/" + name + "/object/metadata?key=doc", Json("{\"Labels\":[\"x\"],\"Tags\":{\"t\":\"1\"},\"Object\":{\"a\":1}}"), ct);
                Check.Equal(HttpStatusCode.OK, update.StatusCode, "metadata update");
                CheckHeaders(await http.GetAsync(obj, ct), "after a metadata update");

                // An overwrite without the fields replaces them, as Amazon S3 does.
                await http.PutAsync(obj, new ByteArrayContent(Encoding.UTF8.GetBytes("again")), ct);
                JsonElement meta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=doc", ct), ct);
                Check.False(meta.TryGetProperty("UserMetadata", out _), "an overwrite starts with none");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        #endregion

        #region WebSockets and MCP

        private static async Task WsWriteReadAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    JsonElement write = await WsAsync(ws, new
                    {
                        RequestId = "w",
                        Operation = "ObjectWrite",
                        Container = name,
                        Key = "dir/report.txt",
                        Body = new
                        {
                            DataBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("hello")),
                            UserMetadata = new Dictionary<string, string> { { "Color", "blue" }, { "mtime", "1700000000" } },
                            ContentDisposition = "attachment; filename=\"report.txt\"",
                            ContentEncoding = "identity",
                            ContentLanguage = "en-US",
                            CacheControl = "max-age=60",
                            ExpiresHeader = "Thu, 01 Dec 2033 16:00:00 GMT"
                        }
                    }, ct);
                    Check.Equal(201, write.GetProperty("StatusCode").GetInt32(), "WebSocket write: " + write.GetRawText());
                    Check.Equal("0644", write.GetProperty("Result").GetProperty("FileAttributes").GetProperty("Mode").GetString(), "FP4.9: the write's answer has the file attributes");

                    JsonElement meta = await WsAsync(ws, new { RequestId = "m", Operation = "ObjectReadMetadata", Container = name, Key = "dir/report.txt" }, ct);
                    CheckJson(meta.GetProperty("Result"), "WebSocket metadata");

                    JsonElement read = await WsAsync(ws, new { RequestId = "r", Operation = "ObjectRead", Container = name, Key = "dir/report.txt" }, ct);
                    CheckJson(read.GetProperty("Result"), "WebSocket read");

                    JsonElement structured = await WsAsync(ws, new { RequestId = "s", Operation = "ObjectWrite", Container = name, Key = "h", Body = new { ValueType = "Hash", Value = new { a = "1" }, UserMetadata = new Dictionary<string, string> { { "a", "1" } } } }, ct);
                    Check.Equal(400, structured.GetProperty("StatusCode").GetInt32(), "WebSocket structured write with user metadata");
                    JsonElement missing = await WsAsync(ws, new { RequestId = "x", Operation = "ObjectReadMetadata", Container = name, Key = "h" }, ct);
                    Check.Equal(404, missing.GetProperty("StatusCode").GetInt32(), "nothing committed");

                    JsonElement reserved = await WsAsync(ws, new { RequestId = "p", Operation = "ObjectWrite", Container = name, Key = "p", Body = new { DataBase64 = "", UserMetadata = new Dictionary<string, string> { { "pepperx-x", "1" } } } }, ct);
                    Check.Equal(400, reserved.GetProperty("StatusCode").GetInt32(), "WebSocket reserved name");
                }
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task McpWriteReadAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string args = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    { "container", name },
                    { "key", "dir/report.txt" },
                    { "dataBase64", Convert.ToBase64String(Encoding.UTF8.GetBytes("hello")) },
                    { "userMetadata", new Dictionary<string, string> { { "Color", "blue" }, { "mtime", "1700000000" } } },
                    { "contentDisposition", "attachment; filename=\"report.txt\"" },
                    { "contentEncoding", "identity" },
                    { "contentLanguage", "en-US" },
                    { "cacheControl", "max-age=60" },
                    { "expiresHeader", "Thu, 01 Dec 2033 16:00:00 GMT" }
                });
                JsonElement written = await ToolAsync("pepperx_object_write", args, ct);
                Check.Equal("0644", written.GetProperty("FileAttributes").GetProperty("Mode").GetString(), "FP4.9: the write's answer has the file attributes");
                CheckJson(await ToolAsync("pepperx_object_read_metadata", "{\"container\":\"" + name + "\",\"key\":\"dir/report.txt\"}", ct), "MCP metadata");
                CheckJson(await ToolAsync("pepperx_object_read", "{\"container\":\"" + name + "\",\"key\":\"dir/report.txt\"}", ct), "MCP read");

                // The same fields over REST.
                CheckHeaders(await http.GetAsync("/v1.0/containers/" + name + "/object?key=dir/report.txt", ct), "REST read of an MCP write");

                string structured = await McpProtocolSuite.CallToolAsync("pepperx_object_write", "{\"container\":\"" + name + "\",\"key\":\"h\",\"valueType\":\"Hash\",\"value\":{\"a\":\"1\"},\"cacheControl\":\"no-cache\"}", ct);
                Check.True(IsToolError(structured), "MCP structured write with cacheControl is an error: " + structured);
                Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=h", ct)).StatusCode, "nothing committed");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task DefaultChecksumAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                byte[] raw = Encoding.UTF8.GetBytes("raw body");
                Check.Equal(HttpStatusCode.Created, (await http.PutAsync("/v1.0/containers/" + name + "/object?key=raw", new ByteArrayContent(raw), ct)).StatusCode, "REST raw PUT");
                byte[] posted = Encoding.UTF8.GetBytes("posted body");
                Check.Equal(HttpStatusCode.Created, (await http.PostAsync("/v1.0/containers/" + name + "/object?key=posted", Json("{\"DataBase64\":\"" + Convert.ToBase64String(posted) + "\"}"), ct)).StatusCode, "REST JSON POST");
                byte[] empty = Array.Empty<byte>();
                Check.Equal(HttpStatusCode.Created, (await http.PutAsync("/v1.0/containers/" + name + "/object?key=empty", new ByteArrayContent(empty), ct)).StatusCode, "REST empty PUT");

                byte[] wsBody = Encoding.UTF8.GetBytes("websocket body");
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    JsonElement write = await WsAsync(ws, new { RequestId = "w", Operation = "ObjectWrite", Container = name, Key = "ws", Body = new { DataBase64 = Convert.ToBase64String(wsBody) } }, ct);
                    Check.Equal(201, write.GetProperty("StatusCode").GetInt32(), "WebSocket write: " + write.GetRawText());
                }
                byte[] mcpBody = Encoding.UTF8.GetBytes("mcp body");
                await ToolAsync("pepperx_object_write", "{\"container\":\"" + name + "\",\"key\":\"mcp\",\"dataBase64\":\"" + Convert.ToBase64String(mcpBody) + "\"}", ct);

                Dictionary<string, byte[]> written = new Dictionary<string, byte[]> { { "raw", raw }, { "posted", posted }, { "empty", empty }, { "ws", wsBody }, { "mcp", mcpBody } };
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    foreach (KeyValuePair<string, byte[]> entry in written)
                    {
                        string expected = PepperX.Core.S3.S3ChecksumAlgorithm.ComputeBase64(PepperX.Core.S3.S3ChecksumAlgorithmEnum.Crc64Nvme, entry.Value);
                        JsonElement meta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=" + entry.Key, ct), ct);
                        Check.Equal("Crc64Nvme", meta.GetProperty("ChecksumAlgorithm").GetString(), entry.Key + ": algorithm");
                        Check.Equal(expected, meta.GetProperty("ChecksumValue").GetString(), entry.Key + ": value");
                        Check.Equal("FullObject", meta.GetProperty("ChecksumType").GetString(), entry.Key + ": type");

                        GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = name, Key = entry.Key, ChecksumMode = ChecksumMode.ENABLED }, ct);
                        Check.Equal(expected, head.ChecksumCRC64NVME, entry.Key + ": S3 HeadObject returns it");
                    }
                }

                // D9: a structured value stores no checksum, whichever protocol writes it.
                Check.Equal(HttpStatusCode.Created, (await http.PostAsync("/v1.0/containers/" + name + "/object?key=h", Json("{\"ValueType\":\"Hash\",\"Value\":{\"a\":\"1\"}}"), ct)).StatusCode, "REST structured write");
                JsonElement hash = await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=h", ct), ct);
                Check.False(hash.TryGetProperty("ChecksumValue", out _), "a structured value has no checksum");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }

            // S3.DefaultChecksumAlgorithm None turns the default off on REST as on S3.
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, false, false, false, settings => settings.S3.DefaultChecksumAlgorithm = PepperX.Core.S3.S3ChecksumAlgorithmEnum.None, ct))
            {
                string container = DbTest.NewContainerName();
                Check.Equal(HttpStatusCode.Created, (await server.Client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + container + "\"}"), ct)).StatusCode, "container on the None node");
                Check.Equal(HttpStatusCode.Created, (await server.Client.PutAsync("/v1.0/containers/" + container + "/object?key=k", new ByteArrayContent(Encoding.UTF8.GetBytes("x")), ct)).StatusCode, "REST PUT on the None node");
                JsonElement meta = await JsonAsync(await server.Client.GetAsync("/v1.0/containers/" + container + "/object/metadata?key=k", ct), ct);
                Check.False(meta.TryGetProperty("ChecksumValue", out _), "no checksum with the default off");
            }
        }

        private static async Task S3CopyAcrossSurfacesAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                string obj = "/v1.0/containers/" + name + "/object?key=src";
                Check.Equal(HttpStatusCode.Created, (await http.SendAsync(RawPut(obj, "hello", true), ct)).StatusCode, "REST write");

                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = name, SourceKey = "src", DestinationBucket = name, DestinationKey = "copied" }, ct);
                }

                CheckHeaders(await http.GetAsync("/v1.0/containers/" + name + "/object?key=copied", ct), "REST read of an S3 copy");
                CheckJson(await JsonAsync(await http.GetAsync("/v1.0/containers/" + name + "/object/metadata?key=copied", ct), ct), "REST metadata of an S3 copy");
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    JsonElement meta = await WsAsync(ws, new { RequestId = "m", Operation = "ObjectReadMetadata", Container = name, Key = "copied" }, ct);
                    CheckJson(meta.GetProperty("Result"), "WebSocket metadata of an S3 copy");
                }
                CheckJson(await ToolAsync("pepperx_object_read_metadata", "{\"container\":\"" + name + "\",\"key\":\"copied\"}", ct), "MCP metadata of an S3 copy");
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task S3FileAttributesAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            try
            {
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    PutObjectRequest put = new PutObjectRequest { BucketName = name, Key = "put", ContentBody = "hello" };
                    put.Headers["x-pepperx-file-mode"] = "0600";
                    put.Headers["x-pepperx-file-uid"] = "7";
                    await s3.PutObjectAsync(put, ct);
                    HttpResponseMessage putRead = await http.GetAsync("/v1.0/containers/" + name + "/object?key=put", ct);
                    Check.Equal("0600", Header(putRead, "x-pepperx-file-mode"), "PutObject mode");
                    Check.Equal("7", Header(putRead, "x-pepperx-file-uid"), "PutObject uid");

                    InitiateMultipartUploadRequest initiate = new InitiateMultipartUploadRequest { BucketName = name, Key = "multi" };
                    initiate.Headers["x-pepperx-file-mode"] = "0640";
                    initiate.Headers["x-pepperx-file-gid"] = "33";
                    InitiateMultipartUploadResponse started = await s3.InitiateMultipartUploadAsync(initiate, ct);
                    UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = name, Key = "multi", UploadId = started.UploadId, PartNumber = 1, InputStream = new System.IO.MemoryStream(Encoding.UTF8.GetBytes("multipart")) }, ct);
                    CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = name, Key = "multi", UploadId = started.UploadId };
                    complete.AddPartETags(new PartETag(1, part.ETag));
                    await s3.CompleteMultipartUploadAsync(complete, ct);
                    HttpResponseMessage multiRead = await http.GetAsync("/v1.0/containers/" + name + "/object?key=multi", ct);
                    Check.Equal("0640", Header(multiRead, "x-pepperx-file-mode"), "multipart mode from CreateMultipartUpload");
                    Check.Equal("33", Header(multiRead, "x-pepperx-file-gid"), "multipart gid from CreateMultipartUpload");
                    Check.Equal("multipart", await multiRead.Content.ReadAsStringAsync(ct), "multipart content");

                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = name, SourceKey = "put", DestinationBucket = name, DestinationKey = "copy" }, ct);
                    HttpResponseMessage copyRead = await http.GetAsync("/v1.0/containers/" + name + "/object?key=copy", ct);
                    Check.Equal("0600", Header(copyRead, "x-pepperx-file-mode"), "a copy keeps the source's mode");
                    Check.Equal("0", Header(copyRead, "x-pepperx-file-uid"), "a copy to a new key takes the destination's default owner");
                    Check.True(Header(copyRead, "x-pepperx-object-id") != Header(putRead, "x-pepperx-object-id"), "a copy is another object");

                    CopyObjectRequest owned = new CopyObjectRequest { SourceBucket = name, SourceKey = "put", DestinationBucket = name, DestinationKey = "owned" };
                    owned.Headers["x-pepperx-file-uid"] = "9";
                    owned.Headers["x-pepperx-file-mode"] = "0700";
                    await s3.CopyObjectAsync(owned, ct);
                    HttpResponseMessage ownedRead = await http.GetAsync("/v1.0/containers/" + name + "/object?key=owned", ct);
                    Check.Equal("0700", Header(ownedRead, "x-pepperx-file-mode"), "the request's mode over the source's");
                    Check.Equal("9", Header(ownedRead, "x-pepperx-file-uid"), "the request's owner");
                }
            }
            finally
            {
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static async Task CloneRestoreFileAttributesAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string name = await CreateContainerAsync(http, ct);
            List<string> made = new List<string>();
            try
            {
                HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + name + "/object?key=f") { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("hello")) };
                put.Headers.TryAddWithoutValidation("x-pepperx-file-mode", "0751");
                put.Headers.TryAddWithoutValidation("x-pepperx-file-uid", "1001");
                put.Headers.TryAddWithoutValidation("x-pepperx-file-gid", "2002");
                put.Headers.TryAddWithoutValidation("x-pepperx-file-mtime", "2025-03-04T05:06:07Z");
                Check.Equal(HttpStatusCode.Created, (await http.SendAsync(put, ct)).StatusCode, "write");
                HttpResponseMessage dos = await http.PutAsync("/v1.0/containers/" + name + "/object/metadata?key=f", Json("{\"FileAttributes\":{\"DosAttributes\":[\"ReadOnly\",\"Hidden\"]}}"), ct);
                Check.Equal(HttpStatusCode.OK, dos.StatusCode, "Windows attributes set");

                string live = await TargetNameAsync(made);
                HttpResponseMessage cloned = await http.PostAsync("/v1.0/containers/" + name + "/clone", Json("{\"Name\":\"" + live + "\",\"Wait\":true}"), ct);
                Check.Equal(HttpStatusCode.Created, cloned.StatusCode, "clone of live data: " + await cloned.Content.ReadAsStringAsync(ct));
                await CheckFileAttributesAsync(http, live, "clone of live data", ct);

                Check.True((await http.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"s\"}"), ct)).IsSuccessStatusCode, "snapshot");
                string fromSnapshot = await TargetNameAsync(made);
                HttpResponseMessage snapClone = await http.PostAsync("/v1.0/containers/" + name + "/snapshots/s/clone", Json("{\"Name\":\"" + fromSnapshot + "\",\"Wait\":true}"), ct);
                Check.Equal(HttpStatusCode.Created, snapClone.StatusCode, "clone of a snapshot: " + await snapClone.Content.ReadAsStringAsync(ct));
                await CheckFileAttributesAsync(http, fromSnapshot, "clone of a snapshot", ct);

                if (TestTarget.Current == TestTargetEnum.Durable)
                {
                    HttpResponseMessage backup = await http.PostAsync("/v1.0/backups", Json("{\"Container\":\"" + name + "\"}"), ct);
                    Check.Equal(HttpStatusCode.Created, backup.StatusCode, "backup: " + await backup.Content.ReadAsStringAsync(ct));
                    string backupId = (await JsonAsync(backup, ct)).GetProperty("Id").GetString()!;
                    string restoredInto = await TargetNameAsync(made);
                    HttpResponseMessage restore = await http.PostAsync("/v1.0/backups/" + backupId + "/restore", Json("{\"TargetContainer\":\"" + restoredInto + "\"}"), ct);
                    Check.Equal(HttpStatusCode.OK, restore.StatusCode, "restore: " + await restore.Content.ReadAsStringAsync(ct));
                    await CheckFileAttributesAsync(http, restoredInto, "restore into another container", ct);

                    // A restore over the same key brings the backup's attributes back, not the key's.
                    HttpResponseMessage chmod = await http.PutAsync("/v1.0/containers/" + name + "/object/metadata?key=f", Json("{\"FileAttributes\":{\"Mode\":\"0600\",\"Uid\":5}}"), ct);
                    Check.Equal(HttpStatusCode.OK, chmod.StatusCode, "changed after the backup");
                    HttpResponseMessage inPlace = await http.PostAsync("/v1.0/backups/" + backupId + "/restore", Json("{}"), ct);
                    Check.Equal(HttpStatusCode.OK, inPlace.StatusCode, "restore in place: " + await inPlace.Content.ReadAsStringAsync(ct));
                    await CheckFileAttributesAsync(http, name, "restore in place", ct);
                    await http.DeleteAsync("/v1.0/backups/" + backupId, ct);
                }
            }
            finally
            {
                foreach (string other in made) await DeleteContainerAsync(http, other, ct);
                await DeleteContainerAsync(http, name, ct);
            }
        }

        private static Task<string> TargetNameAsync(List<string> made)
        {
            string name = "fa-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            made.Add(name);
            return Task.FromResult(name);
        }

        private static async Task CheckFileAttributesAsync(HttpClient http, string container, string what, CancellationToken ct)
        {
            HttpResponseMessage read = await http.GetAsync("/v1.0/containers/" + container + "/object?key=f", ct);
            Check.Equal(HttpStatusCode.OK, read.StatusCode, what + ": read");
            Check.Equal("hello", await read.Content.ReadAsStringAsync(ct), what + ": content");
            Check.Equal("0751", Header(read, "x-pepperx-file-mode"), what + ": mode");
            Check.Equal("1001", Header(read, "x-pepperx-file-uid"), what + ": owner");
            Check.Equal("2002", Header(read, "x-pepperx-file-gid"), what + ": group");
            Check.True((Header(read, "x-pepperx-file-mtime") ?? String.Empty).StartsWith("2025-03-04T05:06:07", StringComparison.Ordinal), what + ": modification time");
            JsonElement meta = await JsonAsync(await http.GetAsync("/v1.0/containers/" + container + "/object/metadata?key=f", ct), ct);
            JsonElement dosNames = meta.GetProperty("FileAttributes").GetProperty("DosAttributes");
            List<string> names = new List<string>();
            foreach (JsonElement n in dosNames.EnumerateArray()) names.Add(n.GetString()!);
            Check.True(names.Contains("ReadOnly") && names.Contains("Hidden"), what + ": Windows attributes (" + String.Join(",", names) + ")");
        }

        private static async Task SchemasAsync(CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct);
            string doc = await (await http.GetAsync("/openapi.json", ct)).Content.ReadAsStringAsync(ct);
            foreach (string expected in new[] { "x-pepperx-user-{name}", "\"UserMetadata\"", "\"ContentDisposition\"", "\"ContentEncoding\"", "\"ContentLanguage\"", "\"CacheControl\"", "\"ExpiresHeader\"", "Cache-Control", "MaxUserMetadataBytes" })
            {
                Check.True(doc.Contains(expected, StringComparison.Ordinal), "OpenAPI mentions " + expected);
            }

            JsonElement root = ParseRpc(await McpProtocolSuite.ToolsListAsync(ct));
            JsonElement? write = null;
            foreach (JsonElement tool in root.GetProperty("result").GetProperty("tools").EnumerateArray())
            {
                if (tool.GetProperty("name").GetString() == "pepperx_object_write") write = tool;
            }
            Check.True(write.HasValue, "pepperx_object_write listed");
            JsonElement properties = write!.Value.GetProperty("inputSchema").GetProperty("properties");
            foreach (string argument in new[] { "userMetadata", "contentDisposition", "contentEncoding", "contentLanguage", "cacheControl", "expiresHeader" })
            {
                Check.True(properties.TryGetProperty(argument, out _), "pepperx_object_write declares " + argument);
            }
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, name, body);
        }

        private static HttpRequestMessage RawPut(string path, string body, bool withFields)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, path);
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
            if (withFields)
            {
                request.Content.Headers.TryAddWithoutValidation("Content-Disposition", "attachment; filename=\"report.txt\"");
                request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "identity");
                request.Content.Headers.TryAddWithoutValidation("Content-Language", "en-US");
                request.Content.Headers.TryAddWithoutValidation("Expires", "Thu, 01 Dec 2033 16:00:00 GMT");
                request.Headers.TryAddWithoutValidation("Cache-Control", "max-age=60");
                request.Headers.TryAddWithoutValidation("x-pepperx-user-Color", "blue");
                request.Headers.TryAddWithoutValidation("x-pepperx-user-mtime", "1700000000");
            }
            return request;
        }

        private static HttpRequestMessage Put(string path, string body, string header, string value)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, path);
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            request.Headers.TryAddWithoutValidation(header, value);
            return request;
        }

        private static void CheckHeaders(HttpResponseMessage response, string what)
        {
            Check.Equal("blue", Header(response, "x-pepperx-user-color"), what + ": x-pepperx-user-color (name lowercased)");
            Check.Equal("1700000000", Header(response, "x-pepperx-user-mtime"), what + ": x-pepperx-user-mtime");
            Check.Equal("attachment; filename=\"report.txt\"", Header(response, "Content-Disposition"), what + ": Content-Disposition");
            Check.Equal("identity", Header(response, "Content-Encoding"), what + ": Content-Encoding");
            Check.Equal("en-US", Header(response, "Content-Language"), what + ": Content-Language");
            Check.Equal("max-age=60", Header(response, "Cache-Control"), what + ": Cache-Control");
            Check.Equal("Thu, 01 Dec 2033 16:00:00 GMT", Header(response, "Expires"), what + ": Expires");
        }

        private static void CheckJson(JsonElement element, string what)
        {
            JsonElement user = element.GetProperty("UserMetadata");
            Check.Equal("blue", user.GetProperty("color").GetString(), what + ": UserMetadata.color (name lowercased)");
            Check.Equal("1700000000", user.GetProperty("mtime").GetString(), what + ": UserMetadata.mtime");
            Check.Equal("attachment; filename=\"report.txt\"", element.GetProperty("ContentDisposition").GetString(), what + ": ContentDisposition");
            Check.Equal("identity", element.GetProperty("ContentEncoding").GetString(), what + ": ContentEncoding");
            Check.Equal("en-US", element.GetProperty("ContentLanguage").GetString(), what + ": ContentLanguage");
            Check.Equal("max-age=60", element.GetProperty("CacheControl").GetString(), what + ": CacheControl");
            Check.Equal("Thu, 01 Dec 2033 16:00:00 GMT", element.GetProperty("ExpiresHeader").GetString(), what + ": ExpiresHeader");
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
            if (response.Headers.TryGetValues(name, out values)) return String.Join(", ", values);
            if (response.Content.Headers.TryGetValues(name, out values)) return String.Join(", ", values);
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
            Check.False(IsToolError(raw), tool + " succeeded: " + raw);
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
