namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using PepperX.Sdk.Warden;
    using Touchstone.Core;

    /// <summary>
    /// The object attributes S3 shares (user metadata, content headers, stored checksum, part count), conditional writes,
    /// and conditional reads (S24.1 to S24.4). <see cref="UnitSuite"/> needs no node: it feeds the recorded exchanges in
    /// <c>sdk/fixtures/objects</c> and <c>sdk/fixtures/warden</c> through <see cref="FixtureExchangeHandler"/> and a fake
    /// WebSocket server, and checks both the typed results and the requests the clients send. <see cref="LiveSuite"/> runs
    /// against the node at <c>PEPPERX_URL</c> and <c>PEPPERX_WS_URL</c> and skips when it does not answer; its per-version
    /// case also needs <c>PEPPERX_VERSIONING=1</c>.
    /// </summary>
    public static class ObjectAttributeSuites
    {
        #region Private-Members

        private const string U = "SdkObjectAttributes";
        private const string L = "SdkObjectAttributesLive";
        private const string WriteResponse = "{\"ExtentId\":\"ext_1\",\"Key\":\"report.pdf\",\"ContainerId\":\"ctr_1\",\"SizeBytes\":9,\"Sha256\":\"ab\",\"Md5\":\"cd\",\"Replaced\":false,\"ValueType\":\"String\",\"Version\":1,\"VersionId\":\"null\",\"FileAttributes\":{\"ObjectId\":4182,\"Kind\":\"File\",\"Mode\":\"0640\",\"LinkCount\":2}}";
        private const string Quoted = "\"ccddd5b3b30a96131e643da414673113\"";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(U, "SDK: object attributes, conditional writes and reads, Warden S3 settings (unit)", new List<TestCaseDescriptor>
            {
                Unit("MetadataModels", "metadata-*.json parse into ObjectMetadata with every new field", async () =>
                {
                    ObjectMetadata attributes = await ReadMetadataFixtureAsync("metadata-attributes.json").ConfigureAwait(false);
                    SdkSuites.AssertEqual(2, attributes.UserMetadata.Count, "two user metadata entries");
                    SdkSuites.AssertEqual("1765530000", attributes.UserMetadata["mtime"], "mtime");
                    SdkSuites.AssertEqual("ada", attributes.UserMetadata["owner"], "owner");
                    SdkSuites.AssertEqual("attachment; filename=\"q4.pdf\"", attributes.ContentDisposition, "content disposition");
                    SdkSuites.Assert(attributes.ContentEncoding == null, "no content encoding");
                    SdkSuites.AssertEqual("en-US", attributes.ContentLanguage, "content language");
                    SdkSuites.AssertEqual("max-age=3600", attributes.CacheControl, "cache control");
                    SdkSuites.AssertEqual("Thu, 31 Dec 2026 23:59:59 GMT", attributes.ExpiresHeader, "Expires header text");
                    SdkSuites.Assert(attributes.ExpiresUtc == null, "the Expires header is not the object's expiry");
                    SdkSuites.AssertEqual("Crc64Nvme", attributes.ChecksumAlgorithm, "checksum algorithm");
                    SdkSuites.AssertEqual("B3VxqOi6MiI=", attributes.ChecksumValue, "checksum value");
                    SdkSuites.AssertEqual("FullObject", attributes.ChecksumType, "checksum type");
                    SdkSuites.Assert(attributes.PartCount == null, "no part count");
                    SdkSuites.Assert(attributes.Etag == null, "no stored S3 ETag for a single-part object");

                    ObjectMetadata multipart = await ReadMetadataFixtureAsync("metadata-multipart.json").ConfigureAwait(false);
                    SdkSuites.AssertEqual("30dcfd3901d1c613b7fb532281748544-2", multipart.Etag, "multipart ETag");
                    SdkSuites.AssertEqual(2, multipart.PartCount, "part count");
                    SdkSuites.AssertEqual("Crc32", multipart.ChecksumAlgorithm, "composite algorithm");
                    SdkSuites.AssertEqual("4fn9rQ==-2", multipart.ChecksumValue, "composite value ends -N");
                    SdkSuites.AssertEqual("Composite", multipart.ChecksumType, "composite type");
                    SdkSuites.AssertEqual("front", multipart.UserMetadata["camera"], "camera");
                    SdkSuites.Assert(multipart.ContentDisposition == null && multipart.CacheControl == null && multipart.ExpiresHeader == null, "unset headers are null");

                    ObjectMetadata nonAscii = await ReadMetadataFixtureAsync("metadata-non-ascii.json").ConfigureAwait(false);
                    SdkSuites.AssertEqual("café", nonAscii.UserMetadata["note"], "a non-ASCII value round-trips through the metadata route");
                    SdkSuites.AssertEqual("inline", nonAscii.ContentDisposition, "inline");

                    ObjectMetadata bare = JsonSerializer.Deserialize<ObjectMetadata>("{\"Key\":\"k\",\"UserMetadata\":null}")!;
                    SdkSuites.Assert(bare.UserMetadata != null && bare.UserMetadata.Count == 0, "UserMetadata is never null");
                    SdkSuites.Assert(attributes.FileAttributes == null, "no FileAttributes block parses as null");
                }),

                Unit("FileAttributesModel", "metadata-file-attributes.json parses the FileAttributes block", async () =>
                {
                    ObjectMetadata metadata = await ReadMetadataFixtureAsync("metadata-file-attributes.json").ConfigureAwait(false);
                    SdkSuites.Assert(metadata.FileAttributes != null, "FileAttributes present");
                    Models.FileAttributes attributes = metadata.FileAttributes!;
                    SdkSuites.AssertEqual(4182L, attributes.ObjectId, "object ID");
                    SdkSuites.AssertEqual("File", attributes.Kind, "kind");
                    SdkSuites.AssertEqual("0644", attributes.Mode, "mode");
                    SdkSuites.AssertEqual(1000L, attributes.Uid, "uid");
                    SdkSuites.AssertEqual(1000L, attributes.Gid, "gid");
                    SdkSuites.AssertEqual(1, attributes.LinkCount, "link count");
                    SdkSuites.AssertEqual(new DateTime(2026, 12, 22, 8, 0, 11, DateTimeKind.Utc), attributes.BirthUtc!.Value.ToUniversalTime(), "birth");
                    SdkSuites.Assert(attributes.ModifiedUtc.HasValue && attributes.AccessedUtc.HasValue && attributes.ChangedUtc.HasValue, "timestamps");
                    SdkSuites.AssertEqual(43L, attributes.ChangeCounter, "change counter");
                    SdkSuites.AssertEqual(1, attributes.DosAttributes!.Count, "one Windows attribute");
                    SdkSuites.AssertEqual("Archive", attributes.DosAttributes[0], "Archive");
                }),

                Unit("FileAttributesUpdate", "UpdateMetadataRequest.FileAttributes sends only the fields set", async () =>
                {
                    FixtureExchangeHandler handler = new FixtureExchangeHandler(200, null, WriteResponse);
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        UpdateMetadataRequest update = new UpdateMetadataRequest
                        {
                            FileAttributes = new Models.FileAttributes { Mode = "0640", Gid = 2000, DosAttributes = new List<string> { "ReadOnly" } }
                        };
                        await client.UpdateObjectMetadataAsync("fixtures", "report.pdf", update).ConfigureAwait(false);
                        SdkSuites.AssertEqual("PUT", handler.LastMethod, "method");
                        JsonObject body = JsonNode.Parse(handler.LastBody)!.AsObject();
                        JsonObject sent = body["FileAttributes"]!.AsObject();
                        SdkSuites.AssertEqual(3, sent.Count, "only the three fields set");
                        SdkSuites.AssertEqual("0640", sent["Mode"]!.GetValue<string>(), "mode");
                        SdkSuites.AssertEqual(2000L, sent["Gid"]!.GetValue<long>(), "gid");
                        SdkSuites.AssertEqual("ReadOnly", sent["DosAttributes"]![0]!.GetValue<string>(), "Windows attributes");
                        SdkSuites.Assert(body["Labels"] == null, "labels not sent");

                        await client.UpdateObjectMetadataAsync("fixtures", "report.pdf", new UpdateMetadataRequest { Labels = new List<string>() }).ConfigureAwait(false);
                        SdkSuites.Assert(JsonNode.Parse(handler.LastBody)!.AsObject()["FileAttributes"] == null, "no FileAttributes when not set");
                    }
                }),

                Unit("ReadAttributes", "read-attributes.json: the REST read result carries user metadata and the content headers", async () =>
                {
                    FixtureExchangeHandler handler = FixtureExchangeHandler.FromFixture("objects", "read-attributes.json");
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        ObjectReadResult read = (await client.ReadObjectAsync("fixtures", "report.pdf").ConfigureAwait(false))!;
                        SdkSuites.AssertEqual("pdf-bytes", Encoding.UTF8.GetString(read.Data), "data");
                        SdkSuites.Assert(!read.NotModified, "not a 304");
                        SdkSuites.AssertEqual("application/pdf", read.ContentType, "content type");
                        SdkSuites.AssertEqual(2, read.UserMetadata.Count, "two user metadata entries");
                        SdkSuites.AssertEqual("1765530000", read.UserMetadata["mtime"], "mtime");
                        SdkSuites.AssertEqual("ada", read.UserMetadata["owner"], "owner");
                        SdkSuites.AssertEqual("attachment; filename=\"q4.pdf\"", read.ContentDisposition, "content disposition");
                        SdkSuites.AssertEqual("en-US", read.ContentLanguage, "content language");
                        SdkSuites.AssertEqual("max-age=3600", read.CacheControl, "cache control");
                        SdkSuites.AssertEqual("Thu, 31 Dec 2026 23:59:59 GMT", read.ExpiresHeader, "Expires kept as the raw string");
                        SdkSuites.Assert(read.ContentEncoding == null, "no content encoding");
                        SdkSuites.Assert(read.ExpiresUtc == null, "no object expiry");
                        SdkSuites.AssertEqual(Quoted, read.ETag, "ETag");
                        SdkSuites.AssertEqual(new DateTime(2026, 12, 13, 2, 26, 1, DateTimeKind.Utc), read.LastModifiedUtc, "last modified");
                        SdkSuites.AssertEqual("null", read.VersionId, "version ID");
                        SdkSuites.Assert(!handler.LastHeaders.ContainsKey("If-None-Match") && !handler.LastHeaders.ContainsKey("If-Match"), "an unconditional read sends no conditions");
                    }
                }),

                Unit("ReadRfc2047", "read-rfc2047.json: RFC 2047 encoded user metadata values of a REST read are decoded (B, Q, adjacent words); a malformed one is kept as sent", async () =>
                {
                    FixtureExchangeHandler handler = FixtureExchangeHandler.FromFixture("objects", "read-rfc2047.json");
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        ObjectReadResult read = (await client.ReadObjectAsync("fixtures", "accent").ConfigureAwait(false))!;
                        SdkSuites.AssertEqual(5, read.UserMetadata.Count, "five user metadata entries");
                        SdkSuites.AssertEqual("café ☕ 東京", read.UserMetadata["title"], "B encoded");
                        SdkSuites.AssertEqual("café au lait", read.UserMetadata["q"], "Q encoded");
                        SdkSuites.AssertEqual("café ☕", read.UserMetadata["split"], "adjacent encoded words joined");
                        SdkSuites.AssertEqual("=?UTF-8?B?not base64!?=", read.UserMetadata["bad"], "malformed kept as sent");
                        SdkSuites.AssertEqual("ascii ok", read.UserMetadata["plain"], "ASCII unchanged");
                    }
                }),

                Unit("ReadNotModified","read-not-modified.json: a 304 is a NotModified result, and the conditional headers are sent", async () =>
                {
                    FixtureExchangeHandler handler = FixtureExchangeHandler.FromFixture("objects", "read-not-modified.json");
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        ObjectReadOptions options = new ObjectReadOptions
                        {
                            VersionId = "null",
                            IfNoneMatch = Quoted,
                            IfModifiedSince = new DateTime(2026, 12, 13, 2, 26, 1, DateTimeKind.Utc),
                            IfMatch = "*",
                            IfUnmodifiedSince = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Unspecified)
                        };
                        ObjectReadResult? read = await client.ReadObjectAsync("fixtures", "report.pdf", options).ConfigureAwait(false);
                        SdkSuites.Assert(read != null, "a 304 is never null");
                        SdkSuites.Assert(read!.NotModified, "NotModified");
                        SdkSuites.AssertEqual(0, read.Data.Length, "no data");
                        SdkSuites.AssertEqual(Quoted, read.ETag, "ETag");
                        SdkSuites.AssertEqual(new DateTime(2026, 12, 13, 2, 26, 1, DateTimeKind.Utc), read.LastModifiedUtc, "last modified");
                        SdkSuites.AssertEqual("null", read.VersionId, "version ID");
                        SdkSuites.AssertEqual(0, read.UserMetadata.Count, "no attributes on a 304");

                        SdkSuites.AssertEqual("GET", handler.LastMethod, "method");
                        SdkSuites.Assert(handler.LastPathAndQuery.Contains("versionId=null", StringComparison.Ordinal), "version ID in the query");
                        SdkSuites.AssertEqual(Quoted, handler.LastHeaders["If-None-Match"], "If-None-Match");
                        SdkSuites.AssertEqual("*", handler.LastHeaders["If-Match"], "If-Match");
                        SdkSuites.AssertEqual("Sun, 13 Dec 2026 02:26:01 GMT", handler.LastHeaders["If-Modified-Since"], "If-Modified-Since as an HTTP date");
                        SdkSuites.AssertEqual("Mon, 14 Dec 2026 00:00:00 GMT", handler.LastHeaders["If-Unmodified-Since"], "an unspecified kind is UTC");
                    }
                }),

                Unit("ReadPreconditionFailed", "read-precondition-failed.json: a 412 throws PreconditionFailedException", async () =>
                {
                    using (HttpClient http = new HttpClient(FixtureExchangeHandler.FromFixture("objects", "read-precondition-failed.json")))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        PreconditionFailedException ex = await ExpectAsync<PreconditionFailedException>(() => client.ReadObjectAsync("fixtures", "report.pdf", new ObjectReadOptions { IfMatch = "\"stale\"" }), "a stale If-Match").ConfigureAwait(false);
                        SdkSuites.Assert(ex is PepperXException, "a PepperXException");
                        SdkSuites.AssertEqual(ApiErrorEnum.PreconditionFailed, ex.ErrorType, "classification");
                        SdkSuites.AssertEqual(412, ex.StatusCode, "status");
                        SdkSuites.Assert(ex.Message.Contains("If-Match", StringComparison.Ordinal), "message names the header");
                    }
                }),

                Unit("WriteHeaders", "A raw PUT sends the content headers, user metadata, and conditions as headers", async () =>
                {
                    FixtureExchangeHandler handler = new FixtureExchangeHandler(201, null, WriteResponse);
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        ObjectWriteResponse write = await client.WriteObjectAsync("fixtures", "report.pdf", Encoding.UTF8.GetBytes("pdf-bytes"), new WriteObjectRequest
                        {
                            ContentType = "application/pdf",
                            UserMetadata = new Dictionary<string, string> { { "owner", "ada" }, { "mtime", "1765530000" } },
                            ContentDisposition = "attachment; filename=\"q4.pdf\"",
                            ContentEncoding = "identity",
                            ContentLanguage = "en-US",
                            CacheControl = "max-age=3600",
                            ExpiresHeader = "Thu, 31 Dec 2026 23:59:59 GMT",
                            IfMatch = Quoted
                        }).ConfigureAwait(false);
                        SdkSuites.AssertEqual("ext_1", write.ExtentId, "write result");
                        SdkSuites.AssertEqual("0640", write.FileAttributes!.Mode, "the write result's mode");
                        SdkSuites.AssertEqual(2, write.FileAttributes!.LinkCount, "the write result's link count");
                        SdkSuites.AssertEqual("PUT", handler.LastMethod, "a raw PUT");
                        SdkSuites.AssertEqual("pdf-bytes", handler.LastBody, "raw body");
                        SdkSuites.AssertEqual("application/pdf", handler.LastHeaders["Content-Type"], "content type");
                        SdkSuites.AssertEqual("attachment; filename=\"q4.pdf\"", handler.LastHeaders["Content-Disposition"], "Content-Disposition");
                        SdkSuites.AssertEqual("identity", handler.LastHeaders["Content-Encoding"], "Content-Encoding");
                        SdkSuites.AssertEqual("en-US", handler.LastHeaders["Content-Language"], "Content-Language");
                        SdkSuites.AssertEqual("max-age=3600", handler.LastHeaders["Cache-Control"], "Cache-Control");
                        SdkSuites.AssertEqual("Thu, 31 Dec 2026 23:59:59 GMT", handler.LastHeaders["Expires"], "Expires from ExpiresHeader");
                        SdkSuites.AssertEqual("ada", handler.LastHeaders["x-pepperx-user-owner"], "user metadata owner");
                        SdkSuites.AssertEqual("1765530000", handler.LastHeaders["x-pepperx-user-mtime"], "user metadata mtime");
                        SdkSuites.AssertEqual(Quoted, handler.LastHeaders["If-Match"], "If-Match");
                        SdkSuites.Assert(!handler.LastHeaders.ContainsKey("If-None-Match"), "no If-None-Match");

                        await client.WriteObjectAsync("fixtures", "lock", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfNoneMatch = "*" }).ConfigureAwait(false);
                        SdkSuites.AssertEqual("*", handler.LastHeaders["If-None-Match"], "If-None-Match: *");
                        SdkSuites.Assert(!handler.LastHeaders.ContainsKey("If-Match") && !handler.LastHeaders.Keys.Any(k => k.StartsWith("x-pepperx-user-", StringComparison.OrdinalIgnoreCase)), "nothing else");
                    }
                }),

                Unit("WriteJsonFallback", "A value that is not US-ASCII sends the write as JSON POST with base64 data and the conditions", async () =>
                {
                    FixtureExchangeHandler handler = new FixtureExchangeHandler(201, null, WriteResponse);
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes("{}")))
                        {
                            await client.WriteObjectAsync("fixtures", "json1", stream, new WriteObjectRequest
                            {
                                ContentType = "application/json",
                                UserMetadata = new Dictionary<string, string> { { "note", "café" } },
                                ContentDisposition = "inline",
                                Labels = new List<string> { "sdk" },
                                TtlSeconds = 600,
                                IfNoneMatch = "*"
                            }).ConfigureAwait(false);
                        }

                        SdkSuites.AssertEqual("POST", handler.LastMethod, "JSON POST");
                        SdkSuites.Assert(handler.LastPathAndQuery.StartsWith("/v1.0/containers/fixtures/object?key=json1", StringComparison.Ordinal), "object route");
                        SdkSuites.AssertEqual("*", handler.LastHeaders["If-None-Match"], "the condition travels as a header");
                        SdkSuites.Assert(!handler.LastHeaders.Keys.Any(k => k.StartsWith("x-pepperx-user-", StringComparison.OrdinalIgnoreCase)), "no user metadata headers");
                        JsonObject body = JsonNode.Parse(handler.LastBody)!.AsObject();
                        SdkSuites.AssertEqual("café", body["UserMetadata"]!["note"]!.GetValue<string>(), "the value survives as JSON");
                        SdkSuites.AssertEqual("{}", Encoding.UTF8.GetString(Convert.FromBase64String(body["DataBase64"]!.GetValue<string>())), "base64 payload");
                        SdkSuites.AssertEqual("application/json", body["ContentType"]!.GetValue<string>(), "content type");
                        SdkSuites.AssertEqual("inline", body["ContentDisposition"]!.GetValue<string>(), "content disposition");
                        SdkSuites.AssertEqual("sdk", body["Labels"]![0]!.GetValue<string>(), "labels");
                        SdkSuites.AssertEqual(600, body["TtlSeconds"]!.GetValue<int>(), "ttl");
                        SdkSuites.Assert(!body.ContainsKey("CacheControl") && !body.ContainsKey("NoOverwrite"), "unset fields are absent");

                        await client.WriteObjectAsync("fixtures", "k", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { ContentDisposition = "attachment; filename=\"résumé.pdf\"" }).ConfigureAwait(false);
                        SdkSuites.AssertEqual("POST", handler.LastMethod, "a non-ASCII content header also uses JSON");
                        await client.WriteObjectAsync("fixtures", "k", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { CacheControl = "max-age=1\r\nX-Injected: 1" }).ConfigureAwait(false);
                        SdkSuites.AssertEqual("POST", handler.LastMethod, "a control character also uses JSON (the server then refuses it)");
                        await client.WriteObjectAsync("fixtures", "k", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { UserMetadata = new Dictionary<string, string> { { "tab", "a\tb" } } }).ConfigureAwait(false);
                        SdkSuites.AssertEqual("PUT", handler.LastMethod, "a tab stays in a header");
                    }
                }),

                Unit("WriteErrors", "write-*.json: 412, 409 with and without a condition, 404 for If-Match, 501; local refusals", async () =>
                {
                    using (HttpClient http = new HttpClient(FixtureExchangeHandler.FromFixture("objects", "write-precondition-failed.json")))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        PreconditionFailedException failed = await ExpectAsync<PreconditionFailedException>(() => client.WriteObjectAsync("fixtures", "report.pdf", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfNoneMatch = "*" }), "a held lock").ConfigureAwait(false);
                        SdkSuites.AssertEqual(412, failed.StatusCode, "412");
                        SdkSuites.AssertEqual(ApiErrorEnum.PreconditionFailed, failed.ErrorType, "PreconditionFailed");
                        await ExpectAsync<PreconditionFailedException>(() => client.WriteValueAsync("fixtures", "h", Hash(), new WriteObjectRequest { IfMatch = Quoted }), "a structured value's stale If-Match").ConfigureAwait(false);
                    }

                    FixtureExchangeHandler conflictHandler = FixtureExchangeHandler.FromFixture("objects", "write-conflict.json");
                    using (HttpClient http = new HttpClient(conflictHandler))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        ConditionalWriteConflictException lost = await ExpectAsync<ConditionalWriteConflictException>(() => client.WriteObjectAsync("fixtures", "report.pdf", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfMatch = Quoted }), "a lost race").ConfigureAwait(false);
                        SdkSuites.Assert(lost is PepperXException, "a PepperXException");
                        SdkSuites.AssertEqual(ApiErrorEnum.Conflict, lost.ErrorType, "Conflict");
                        SdkSuites.AssertEqual(409, lost.StatusCode, "409");
                        SdkSuites.Assert(lost.Message.Contains("retry", StringComparison.Ordinal), "the server's message");
                        await ExpectAsync<ConditionalWriteConflictException>(() => client.WriteObjectAsync("fixtures", "report.pdf", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfNoneMatch = "*", UserMetadata = new Dictionary<string, string> { { "n", "é" } } }), "a lost race on the JSON form").ConfigureAwait(false);

                        PepperXException plain = await ExpectAsync<PepperXException>(() => client.WriteObjectAsync("fixtures", "report.pdf", Encoding.UTF8.GetBytes("x")), "an unconditional 409").ConfigureAwait(false);
                        SdkSuites.Assert(!(plain is ConditionalWriteConflictException) && plain.ErrorType == ApiErrorEnum.Conflict, "an unconditional 409 stays a plain Conflict");
                        PepperXException noOverwrite = await ExpectAsync<PepperXException>(() => client.WriteObjectAsync("fixtures", "report.pdf", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { NoOverwrite = true }), "a NoOverwrite 409").ConfigureAwait(false);
                        SdkSuites.Assert(!(noOverwrite is ConditionalWriteConflictException), "a NoOverwrite 409 stays a plain Conflict");

                        int sent = conflictHandler.Count;
                        await ExpectAsync<ArgumentException>(() => client.WriteObjectAsync("fixtures", "k", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfNoneMatch = Quoted }), "If-None-Match with an ETag").ConfigureAwait(false);
                        await ExpectAsync<ArgumentException>(() => client.WriteObjectAsync("fixtures", "k", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { NoOverwrite = true, IfMatch = Quoted }), "NoOverwrite with If-Match").ConfigureAwait(false);
                        await ExpectAsync<ArgumentException>(() => client.WriteObjectAsync("fixtures", "k", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { NoOverwrite = true, IfNoneMatch = "*" }), "NoOverwrite with If-None-Match").ConfigureAwait(false);
                        await ExpectAsync<ArgumentException>(() => client.WriteValueAsync("fixtures", "h", Hash(), new WriteObjectRequest { ContentDisposition = "inline" }), "attributes on a structured value").ConfigureAwait(false);
                        await ExpectAsync<ArgumentException>(() => client.WriteValueAsync("fixtures", "h", Hash(), new WriteObjectRequest { CacheControl = "no-cache" }), "Cache-Control on a structured value").ConfigureAwait(false);
                        SdkSuites.AssertEqual(sent, conflictHandler.Count, "local refusals send nothing");
                    }

                    using (HttpClient http = new HttpClient(FixtureExchangeHandler.FromFixture("objects", "write-if-match-missing.json")))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        PepperXException missing = await ExpectAsync<PepperXException>(() => client.WriteObjectAsync("fixtures", "no-such-key", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfMatch = Quoted }), "If-Match on a missing key").ConfigureAwait(false);
                        SdkSuites.AssertEqual(ApiErrorEnum.NotFound, missing.ErrorType, "NotFound, not null");
                        SdkSuites.AssertEqual(404, missing.StatusCode, "404");
                    }

                    using (HttpClient http = new HttpClient(FixtureExchangeHandler.FromFixture("objects", "write-if-none-match-etag.json")))
                    using (PepperXRestClient client = new PepperXRestClient("http://test", http))
                    {
                        PepperXException notImplemented = await ExpectAsync<PepperXException>(() => client.WriteObjectAsync("fixtures", "k", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfNoneMatch = "*" }), "a 501").ConfigureAwait(false);
                        SdkSuites.AssertEqual(ApiErrorEnum.NotImplemented, notImplemented.ErrorType, "a 501 the SDK cannot provoke still maps to NotImplemented");
                    }
                }),

                Unit("Websocket", "ws-read-attributes.json parses through the WebSocket read; writes carry the fields; conditions are refused", async () =>
                {
                    using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(WebsocketAnswer))
                    await using (PepperXWebsocketClient ws = new PepperXWebsocketClient(server.Url))
                    {
                        await ws.ConnectAsync().ConfigureAwait(false);
                        ObjectReadResult read = (await ws.ReadObjectResultAsync("fixtures", "ws.txt").ConfigureAwait(false))!;
                        SdkSuites.AssertEqual("ws-bytes", Encoding.UTF8.GetString(read.Data), "data");
                        SdkSuites.AssertEqual("ws", read.UserMetadata["origin"], "origin");
                        SdkSuites.AssertEqual("café", read.UserMetadata["note"], "WebSockets carry a non-ASCII value exactly");
                        SdkSuites.AssertEqual("inline; filename=\"ws.txt\"", read.ContentDisposition, "content disposition");
                        SdkSuites.AssertEqual("identity", read.ContentEncoding, "content encoding");
                        SdkSuites.AssertEqual("de", read.ContentLanguage, "content language");
                        SdkSuites.AssertEqual("no-store", read.CacheControl, "cache control");
                        SdkSuites.AssertEqual("Fri, 01 Jan 2027 00:00:00 GMT", read.ExpiresHeader, "Expires header");
                        SdkSuites.Assert(!read.NotModified && read.ETag == null, "no validators over WebSockets");

                        await ws.WriteObjectAsync("fixtures", "ws.txt", Encoding.UTF8.GetBytes("ws-bytes"), new WriteObjectRequest
                        {
                            UserMetadata = new Dictionary<string, string> { { "note", "café" } },
                            ContentDisposition = "inline",
                            ContentEncoding = "identity",
                            ContentLanguage = "de",
                            CacheControl = "no-store",
                            ExpiresHeader = "Fri, 01 Jan 2027 00:00:00 GMT"
                        }).ConfigureAwait(false);
                        JsonObject body = server.Last!["Body"]!.AsObject();
                        SdkSuites.AssertEqual("ObjectWrite", server.Last["Operation"]!.GetValue<string>(), "operation");
                        SdkSuites.AssertEqual("café", body["UserMetadata"]!["note"]!.GetValue<string>(), "user metadata");
                        SdkSuites.AssertEqual("inline", body["ContentDisposition"]!.GetValue<string>(), "content disposition");
                        SdkSuites.AssertEqual("identity", body["ContentEncoding"]!.GetValue<string>(), "content encoding");
                        SdkSuites.AssertEqual("de", body["ContentLanguage"]!.GetValue<string>(), "content language");
                        SdkSuites.AssertEqual("no-store", body["CacheControl"]!.GetValue<string>(), "cache control");
                        SdkSuites.AssertEqual("Fri, 01 Jan 2027 00:00:00 GMT", body["ExpiresHeader"]!.GetValue<string>(), "Expires header");

                        await ws.WriteObjectAsync("fixtures", "plain", Encoding.UTF8.GetBytes("x")).ConfigureAwait(false);
                        SdkSuites.Assert(!server.Last!["Body"]!.AsObject().ContainsKey("UserMetadata"), "unset fields are absent");

                        await ExpectAsync<NotSupportedException>(() => ws.WriteObjectAsync("fixtures", "k", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfMatch = Quoted }), "If-Match over WebSockets").ConfigureAwait(false);
                        await ExpectAsync<NotSupportedException>(() => ws.WriteObjectAsync("fixtures", "k", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfNoneMatch = "*" }), "If-None-Match over WebSockets").ConfigureAwait(false);
                        await ExpectAsync<NotSupportedException>(() => ws.WriteValueAsync("fixtures", "h", Hash(), new WriteObjectRequest { IfNoneMatch = "*" }), "a structured value's condition over WebSockets").ConfigureAwait(false);
                        await ExpectAsync<ArgumentException>(() => ws.WriteValueAsync("fixtures", "h", Hash(), new WriteObjectRequest { UserMetadata = new Dictionary<string, string> { { "a", "b" } } }), "attributes on a structured value over WebSockets").ConfigureAwait(false);
                    }
                }),

                Unit("WebsocketMetadataUpdate", "ws-update-metadata.json: ObjectUpdateMetadata sends the body, Key or KeyBase64, and VersionId, and parses the write result", async () =>
                {
                    using (VersioningSuites.FakeWebsocketServer server = new VersioningSuites.FakeWebsocketServer(MetadataUpdateAnswer))
                    await using (PepperXWebsocketClient ws = new PepperXWebsocketClient(server.Url))
                    {
                        await ws.ConnectAsync().ConfigureAwait(false);
                        UpdateMetadataRequest update = new UpdateMetadataRequest
                        {
                            Labels = new List<string> { "final" },
                            Tags = new Dictionary<string, string> { { "owner", "ops" } },
                            Object = new Dictionary<string, object> { { "pages", 3 } },
                            FileAttributes = new Models.FileAttributes { Mode = "0640", Gid = 2000, DosAttributes = new List<string> { "ReadOnly" } }
                        };
                        ObjectWriteResponse result = await ws.UpdateObjectMetadataAsync("fixtures", "report.pdf", update).ConfigureAwait(false);
                        JsonObject sent = server.Last!;
                        SdkSuites.AssertEqual("ObjectUpdateMetadata", sent["Operation"]!.GetValue<string>(), "operation");
                        SdkSuites.AssertEqual("fixtures", sent["Container"]!.GetValue<string>(), "container");
                        SdkSuites.AssertEqual("report.pdf", sent["Key"]!.GetValue<string>(), "key");
                        SdkSuites.Assert(sent["VersionId"] == null && sent["KeyBase64"] == null, "no VersionId or KeyBase64");
                        JsonObject body = sent["Body"]!.AsObject();
                        SdkSuites.AssertEqual("final", body["Labels"]![0]!.GetValue<string>(), "labels");
                        SdkSuites.AssertEqual("ops", body["Tags"]!["owner"]!.GetValue<string>(), "tags");
                        SdkSuites.AssertEqual(3, body["Object"]!["pages"]!.GetValue<int>(), "metadata object");
                        SdkSuites.Assert(!body["ClearObject"]!.GetValue<bool>(), "clear object false");
                        JsonObject attributes = body["FileAttributes"]!.AsObject();
                        SdkSuites.AssertEqual(3, attributes.Count, "only the three attributes set");
                        SdkSuites.AssertEqual("0640", attributes["Mode"]!.GetValue<string>(), "mode");
                        SdkSuites.AssertEqual(2000L, attributes["Gid"]!.GetValue<long>(), "gid");
                        SdkSuites.AssertEqual("report.pdf", result.Key, "result key");
                        SdkSuites.AssertEqual("ext_mxm1q2r3_9hTxuX7phRJ", result.ExtentId, "result extent");
                        SdkSuites.Assert(result.Replaced, "replaced");
                        SdkSuites.AssertEqual(9L, result.Version, "version");
                        SdkSuites.AssertEqual("null", result.VersionId, "version ID");

                        await ws.UpdateObjectMetadataAsync("fixtures", new byte[] { 0xFF, 0x00, 0x41 }, new UpdateMetadataRequest { Tags = new Dictionary<string, string>(), ClearObject = true }, "v1").ConfigureAwait(false);
                        sent = server.Last!;
                        SdkSuites.Assert(sent["Key"] == null, "a binary key sends no Key");
                        SdkSuites.AssertEqual("/wBB", sent["KeyBase64"]!.GetValue<string>(), "KeyBase64");
                        SdkSuites.AssertEqual("v1", sent["VersionId"]!.GetValue<string>(), "VersionId");
                        body = sent["Body"]!.AsObject();
                        SdkSuites.Assert(body["ClearObject"]!.GetValue<bool>(), "clear object");
                        SdkSuites.AssertEqual(0, body["Tags"]!.AsObject().Count, "empty tags replace the set");
                        SdkSuites.Assert(body["Labels"] == null && body["FileAttributes"] == null, "unset fields are absent");

                        await ExpectAsync<NoSuchVersionException>(() => ws.UpdateObjectMetadataAsync("fixtures", "missing", new UpdateMetadataRequest { Labels = new List<string>() }, "v9"), "an unknown version").ConfigureAwait(false);
                    }
                }),

                Unit("WardenS3Settings", "settings.json, settings-invalid-base-domain.json: typed S3 settings, the update body, field errors, overridden fields", async () =>
                {
                    FixtureExchangeHandler settings = new FixtureExchangeHandler(200, null, FixtureExchangeHandler.FixtureText("warden", "settings.json"));
                    using (HttpClient http = new HttpClient(settings))
                    using (WardenManagementClient client = new WardenManagementClient("http://test", http))
                    {
                        WardenS3ProtocolSettings s3 = await client.GetS3ProtocolSettingsAsync().ConfigureAwait(false);
                        SdkSuites.AssertEqual("us-west-1", s3.Regions![0], "regions");
                        SdkSuites.AssertEqual("s3", s3.Service, "service");
                        SdkSuites.AssertEqual(900, s3.ClockSkewSeconds, "clock skew");
                        SdkSuites.AssertEqual(604800, s3.MaxPresignedExpirySeconds, "presigned expiry");
                        SdkSuites.AssertEqual(8388608L, s3.ListBufferLimitBytes, "list buffer");
                        SdkSuites.AssertEqual(65536L, s3.ErrorBufferLimitBytes, "error buffer");
                        SdkSuites.AssertEqual(4194304L, s3.DeleteObjectsBodyLimitBytes, "delete objects body");
                        SdkSuites.AssertEqual("s3.localhost", s3.BaseDomains![0], "base domains");
                        SdkSuites.AssertEqual(true, s3.PostObjectEnabled, "post object");
                        SdkSuites.AssertEqual("GET", settings.LastMethod, "GET");
                        SdkSuites.AssertEqual("/v1.0/settings", settings.LastPathAndQuery, "settings route");

                        List<string> overridden = await client.GetOverriddenFieldsAsync().ConfigureAwait(false);
                        SdkSuites.Assert(overridden.Contains("Bootstrap.AdministratorEmail"), "overridden fields");
                    }

                    FixtureExchangeHandler update = new FixtureExchangeHandler(200, null, "{\"appliedLive\":[\"DataPlane.S3Protocol.PostObjectEnabled\"],\"restartRequired\":[],\"warnings\":[],\"persisted\":true}");
                    using (HttpClient http = new HttpClient(update))
                    using (WardenManagementClient client = new WardenManagementClient("http://test", http))
                    {
                        WardenSettingsUpdateResult result = await client.UpdateS3ProtocolSettingsAsync(new WardenS3ProtocolSettings { PostObjectEnabled = false, BaseDomains = new List<string> { "s3.example.com" } }).ConfigureAwait(false);
                        SdkSuites.AssertEqual("PUT", update.LastMethod, "PUT");
                        SdkSuites.AssertEqual("{\"dataPlane\":{\"s3Protocol\":{\"baseDomains\":[\"s3.example.com\"],\"postObjectEnabled\":false}}}", update.LastBody, "only the fields set, camelCase");
                        SdkSuites.AssertEqual("DataPlane.S3Protocol.PostObjectEnabled", result.AppliedLive[0], "applied live");
                        SdkSuites.Assert(result.Persisted, "persisted");
                    }

                    using (JsonDocument fixture = JsonDocument.Parse(FixtureExchangeHandler.FixtureText("warden", "settings-invalid-base-domain.json")))
                    using (HttpClient http = new HttpClient(new FixtureExchangeHandler(400, null, fixture.RootElement.GetProperty("Body").GetRawText())))
                    using (WardenManagementClient client = new WardenManagementClient("http://test", http))
                    {
                        WardenException ex = await ExpectAsync<WardenException>(() => client.UpdateS3ProtocolSettingsAsync(new WardenS3ProtocolSettings { BaseDomains = new List<string> { "bad domain!" } }), "a bad base domain").ConfigureAwait(false);
                        SdkSuites.AssertEqual(400, ex.StatusCode, "400");
                        SdkSuites.AssertEqual("InvalidSettings", ex.Code, "code");
                        List<WardenFieldError> fields = ex.FieldErrors();
                        SdkSuites.AssertEqual(1, fields.Count, "one field error");
                        SdkSuites.AssertEqual("DataPlane.S3Protocol.BaseDomains", fields[0].Field, "the field");
                        SdkSuites.Assert(fields[0].Message.Contains("bad domain!", StringComparison.Ordinal), "the message");
                        SdkSuites.AssertEqual(0, new WardenException(404, "NotFound", "x").FieldErrors().Count, "no field errors on other errors");
                    }
                }),

                Unit("WardenAuditFilters", "audit-s3-filtered.json: protocol, requestType, statusCode, and sessionId on the GET list and the enumerate body", async () =>
                {
                    FixtureExchangeHandler handler = new FixtureExchangeHandler(200, null, FixtureExchangeHandler.FixtureText("warden", "audit-s3-filtered.json"));
                    using (HttpClient http = new HttpClient(handler))
                    using (WardenManagementClient client = new WardenManagementClient("http://test", http))
                    {
                        WardenAuditQuery query = new WardenAuditQuery { Protocol = WardenProtocolEnum.S3, RequestType = "ContainerCreate", StatusCode = 200, SessionId = "ses_1" };
                        WardenEnumerationResult<WardenAuditRecord> page = await client.Tenant("ten_1").Audit.ListAsync(query).ConfigureAwait(false);
                        SdkSuites.AssertEqual("GET", handler.LastMethod, "GET list");
                        SdkSuites.Assert(handler.LastPathAndQuery.StartsWith("/v1.0/tenants/ten_1/audit?", StringComparison.Ordinal), "tenant audit route: " + handler.LastPathAndQuery);
                        foreach (string parameter in new[] { "protocol=S3", "requestType=ContainerCreate", "statusCode=200", "sessionId=ses_1" })
                        {
                            SdkSuites.Assert(handler.LastPathAndQuery.Contains(parameter, StringComparison.Ordinal), "query has " + parameter + ": " + handler.LastPathAndQuery);
                        }

                        SdkSuites.AssertEqual(2, page.Objects.Count, "two records");
                        foreach (WardenAuditRecord record in page.Objects)
                        {
                            SdkSuites.AssertEqual(WardenProtocolEnum.S3, record.Protocol, "protocol s3");
                            SdkSuites.AssertEqual("ContainerCreate", record.RequestType, "request type");
                            SdkSuites.AssertEqual(200, record.StatusCode, "status");
                            SdkSuites.AssertEqual(WardenAuditEventTypeEnum.ContainerProvisioned, record.EventType, "event type");
                        }

                        await client.Audit.EnumerateAsync(new WardenAuditQuery { Protocol = WardenProtocolEnum.S3, RequestType = "ObjectWrite", StatusCode = 412 }).ConfigureAwait(false);
                        SdkSuites.AssertEqual("POST", handler.LastMethod, "enumerate");
                        SdkSuites.AssertEqual("/v1.0/audit/enumerate", handler.LastPathAndQuery, "system enumerate route");
                        JsonObject body = JsonNode.Parse(handler.LastBody)!.AsObject();
                        SdkSuites.AssertEqual("ObjectWrite", body["requestType"]!.GetValue<string>(), "requestType in the body");
                        SdkSuites.AssertEqual(412, body["statusCode"]!.GetValue<int>(), "statusCode in the body");
                        SdkSuites.AssertEqual("s3", body["protocol"]!.GetValue<string>(), "protocol in the body");
                    }
                })
            });
        }

        /// <summary>
        /// Build the live suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor(L, "SDK: object attributes, conditional writes and reads (live)", new List<TestCaseDescriptor>
            {
                SdkSuites.Case(L, "RestRoundTrip", "REST writes and reads user metadata and content headers; the metadata route adds the checksum; a metadata update keeps them", async ct =>
                {
                    await WithContainerAsync(async (client, container) =>
                    {
                        ObjectWriteResponse write = await client.WriteObjectAsync(container, "report.pdf", Encoding.UTF8.GetBytes("pdf-bytes"), new WriteObjectRequest
                        {
                            ContentType = "application/pdf",
                            UserMetadata = new Dictionary<string, string> { { "Owner", "ada" }, { "mtime", "1765530000" } },
                            ContentDisposition = "attachment; filename=\"q4.pdf\"",
                            ContentLanguage = "en-US",
                            CacheControl = "max-age=3600",
                            ExpiresHeader = "Thu, 31 Dec 2026 23:59:59 GMT"
                        }, ct);

                        ObjectReadResult read = (await client.ReadObjectAsync(container, "report.pdf", ct))!;
                        SdkSuites.AssertEqual("pdf-bytes", Encoding.UTF8.GetString(read.Data), "data");
                        SdkSuites.AssertEqual("ada", read.UserMetadata["owner"], "names are stored lowercase");
                        SdkSuites.AssertEqual("1765530000", read.UserMetadata["mtime"], "mtime");
                        SdkSuites.AssertEqual("attachment; filename=\"q4.pdf\"", read.ContentDisposition, "content disposition");
                        SdkSuites.AssertEqual("en-US", read.ContentLanguage, "content language");
                        SdkSuites.AssertEqual("max-age=3600", read.CacheControl, "cache control");
                        SdkSuites.AssertEqual("Thu, 31 Dec 2026 23:59:59 GMT", read.ExpiresHeader, "Expires header");
                        SdkSuites.Assert(read.ExpiresUtc == null, "no object expiry");

                        ObjectMetadata metadata = (await client.ReadObjectMetadataAsync(container, "report.pdf", ct))!;
                        SdkSuites.AssertEqual("ada", metadata.UserMetadata["owner"], "metadata user metadata");
                        SdkSuites.AssertEqual("attachment; filename=\"q4.pdf\"", metadata.ContentDisposition, "metadata content disposition");
                        SdkSuites.AssertEqual("Thu, 31 Dec 2026 23:59:59 GMT", metadata.ExpiresHeader, "metadata Expires header");
                        SdkSuites.AssertEqual("Crc64Nvme", metadata.ChecksumAlgorithm, "every REST string gets a CRC64NVME");
                        SdkSuites.AssertEqual("FullObject", metadata.ChecksumType, "full object");
                        SdkSuites.Assert(!String.IsNullOrEmpty(metadata.ChecksumValue), "checksum value");
                        SdkSuites.Assert(metadata.PartCount == null, "no part count");

                        await client.UpdateObjectMetadataAsync(container, "report.pdf", new UpdateMetadataRequest { Labels = new List<string> { "kept" } }, ct);
                        ObjectMetadata updated = (await client.ReadObjectMetadataAsync(container, "report.pdf", ct))!;
                        SdkSuites.AssertEqual("ada", updated.UserMetadata["owner"], "a metadata update keeps the user metadata");
                        SdkSuites.AssertEqual("max-age=3600", updated.CacheControl, "and the content headers");

                        EnumerationResult<ObjectMetadata> listed = await client.EnumerateObjectsAsync(container, null, ct);
                        SdkSuites.AssertEqual("ada", listed.Objects.Single().UserMetadata["owner"], "listings carry user metadata");

                        await client.WriteObjectAsync(container, "report.pdf", Encoding.UTF8.GetBytes("v2"), null, ct);
                        ObjectReadResult replaced = (await client.ReadObjectAsync(container, "report.pdf", ct))!;
                        SdkSuites.Assert(replaced.UserMetadata.Count == 0 && replaced.ContentDisposition == null && replaced.CacheControl == null, "a write without them leaves none");
                        SdkSuites.Assert(write.ExtentId != null, "write result");
                    }, ct);
                }),

                SdkSuites.Case(L, "NonAscii", "A non-ASCII value is written through the JSON form; the metadata route, REST GET (RFC 2047 decoded), and WebSockets return it exactly", async ct =>
                {
                    await WithContainerAsync(async (client, container) =>
                    {
                        await client.WriteObjectAsync(container, "json1", Encoding.UTF8.GetBytes("{}"), new WriteObjectRequest
                        {
                            ContentType = "application/json",
                            UserMetadata = new Dictionary<string, string> { { "note", "café" }, { "plain", "ascii" } },
                            ContentDisposition = "inline"
                        }, ct);

                        ObjectMetadata metadata = (await client.ReadObjectMetadataAsync(container, "json1", ct))!;
                        SdkSuites.AssertEqual("café", metadata.UserMetadata["note"], "exact through the metadata route");
                        SdkSuites.AssertEqual("ascii", metadata.UserMetadata["plain"], "ascii entry");
                        SdkSuites.AssertEqual("inline", metadata.ContentDisposition, "content disposition");

                        ObjectReadResult read = (await client.ReadObjectAsync(container, "json1", ct))!;
                        SdkSuites.AssertEqual("{}", Encoding.UTF8.GetString(read.Data), "data");
                        SdkSuites.AssertEqual("ascii", read.UserMetadata["plain"], "ascii entry over REST");
                        SdkSuites.AssertEqual("café", read.UserMetadata["note"], "REST GET carries the non-ASCII value RFC 2047 encoded and the client decodes it");

                        await using (PepperXWebsocketClient ws = SdkSuites.Websocket())
                        {
                            await ws.ConnectAsync(ct);
                            ObjectReadResult wsRead = (await ws.ReadObjectResultAsync(container, "json1", ct))!;
                            SdkSuites.AssertEqual("café", wsRead.UserMetadata["note"], "exact over WebSockets");
                        }
                    }, ct);
                }),

                SdkSuites.Case(L, "ConditionalWrites", "If-None-Match * as a lock, If-Match compare and swap, typed 412, 404 for If-Match on a missing key, local refusals", async ct =>
                {
                    await WithContainerAsync(async (client, container) =>
                    {
                        await client.WriteObjectAsync(container, "lock", Encoding.UTF8.GetBytes("worker-1"), new WriteObjectRequest { IfNoneMatch = "*" }, ct);
                        PreconditionFailedException held = await ExpectAsync<PreconditionFailedException>(() => client.WriteObjectAsync(container, "lock", Encoding.UTF8.GetBytes("worker-2"), new WriteObjectRequest { IfNoneMatch = "*" }, ct), "a held lock").ConfigureAwait(false);
                        SdkSuites.AssertEqual(412, held.StatusCode, "412");
                        SdkSuites.AssertEqual("worker-1", Encoding.UTF8.GetString((await client.ReadObjectAsync(container, "lock", ct))!.Data), "the lock holder's value stands");

                        await client.WriteObjectAsync(container, "counter", Encoding.UTF8.GetBytes("1"), null, ct);
                        string etag = (await client.ReadObjectAsync(container, "counter", ct))!.ETag!;
                        await client.WriteObjectAsync(container, "counter", Encoding.UTF8.GetBytes("2"), new WriteObjectRequest { IfMatch = etag }, ct);
                        await ExpectAsync<PreconditionFailedException>(() => client.WriteObjectAsync(container, "counter", Encoding.UTF8.GetBytes("3"), new WriteObjectRequest { IfMatch = etag }, ct), "a stale ETag").ConfigureAwait(false);
                        string unquoted = (await client.ReadObjectAsync(container, "counter", ct))!.ETag!.Trim('"');
                        await client.WriteObjectAsync(container, "counter", Encoding.UTF8.GetBytes("3"), new WriteObjectRequest { IfMatch = unquoted, UserMetadata = new Dictionary<string, string> { { "by", "zoë" } } }, ct);
                        ObjectMetadata counter = (await client.ReadObjectMetadataAsync(container, "counter", ct))!;
                        SdkSuites.AssertEqual("zoë", counter.UserMetadata["by"], "an unquoted ETag works, and the JSON form carries the condition");
                        await client.WriteObjectAsync(container, "counter", Encoding.UTF8.GetBytes("4"), new WriteObjectRequest { IfMatch = "*" }, ct);
                        SdkSuites.AssertEqual("4", Encoding.UTF8.GetString((await client.ReadObjectAsync(container, "counter", ct))!.Data), "If-Match * on an existing key");

                        PepperXException missing = await ExpectAsync<PepperXException>(() => client.WriteObjectAsync(container, "no-such-key", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfMatch = etag }, ct), "If-Match on a missing key").ConfigureAwait(false);
                        SdkSuites.AssertEqual(404, missing.StatusCode, "404");
                        SdkSuites.AssertEqual(ApiErrorEnum.NotFound, missing.ErrorType, "NotFound");
                        SdkSuites.Assert(!await client.ObjectExistsAsync(container, "no-such-key", ct), "nothing was written");

                        await ExpectAsync<ArgumentException>(() => client.WriteObjectAsync(container, "k", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfNoneMatch = etag }, ct), "If-None-Match with an ETag").ConfigureAwait(false);
                        await ExpectAsync<ArgumentException>(() => client.WriteObjectAsync(container, "k", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { NoOverwrite = true, IfNoneMatch = "*" }, ct), "NoOverwrite with a condition").ConfigureAwait(false);

                        ValueEnvelope hash = Hash();
                        await client.WriteValueAsync(container, "h", hash, new WriteObjectRequest { IfNoneMatch = "*" }, ct);
                        await ExpectAsync<PreconditionFailedException>(() => client.WriteValueAsync(container, "h", hash, new WriteObjectRequest { IfNoneMatch = "*" }, ct), "a structured value's create-only write").ConfigureAwait(false);
                    }, ct);
                }),

                SdkSuites.Case(L, "ConditionalReads", "If-None-Match and If-Modified-Since give NotModified; If-Match and If-Unmodified-Since give PreconditionFailedException; a missing key is null", async ct =>
                {
                    await WithContainerAsync(async (client, container) =>
                    {
                        await client.WriteObjectAsync(container, "doc", Encoding.UTF8.GetBytes("hello"), null, ct);
                        ObjectReadResult current = (await client.ReadObjectAsync(container, "doc", ct))!;

                        ObjectReadResult notModified = (await client.ReadObjectAsync(container, "doc", new ObjectReadOptions { IfNoneMatch = current.ETag }, ct))!;
                        SdkSuites.Assert(notModified.NotModified, "If-None-Match with the current ETag is 304");
                        SdkSuites.AssertEqual(0, notModified.Data.Length, "no data");
                        SdkSuites.AssertEqual(current.ETag, notModified.ETag, "ETag on the 304");
                        SdkSuites.AssertEqual(current.LastModifiedUtc, notModified.LastModifiedUtc, "Last-Modified on the 304");
                        SdkSuites.AssertEqual("null", notModified.VersionId, "version ID on the 304");

                        ObjectReadResult sinceWrite = (await client.ReadObjectAsync(container, "doc", new ObjectReadOptions { IfModifiedSince = current.LastModifiedUtc }, ct))!;
                        SdkSuites.Assert(sinceWrite.NotModified, "If-Modified-Since the last write is 304");
                        ObjectReadResult changed = (await client.ReadObjectAsync(container, "doc", new ObjectReadOptions { IfNoneMatch = "\"0123456789abcdef0123456789abcdef\"" }, ct))!;
                        SdkSuites.Assert(!changed.NotModified && Encoding.UTF8.GetString(changed.Data) == "hello", "another ETag reads the object");
                        ObjectReadResult matched = (await client.ReadObjectAsync(container, "doc", new ObjectReadOptions { IfMatch = current.ETag, IfUnmodifiedSince = DateTime.UtcNow.AddMinutes(5) }, ct))!;
                        SdkSuites.Assert(!matched.NotModified && matched.Data.Length == 5, "a holding If-Match reads the object");

                        await ExpectAsync<PreconditionFailedException>(() => client.ReadObjectAsync(container, "doc", new ObjectReadOptions { IfMatch = "\"0123456789abcdef0123456789abcdef\"" }, ct), "a stale If-Match").ConfigureAwait(false);
                        await ExpectAsync<PreconditionFailedException>(() => client.ReadObjectAsync(container, "doc", new ObjectReadOptions { IfUnmodifiedSince = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc) }, ct), "an old If-Unmodified-Since").ConfigureAwait(false);
                        SdkSuites.Assert(await client.ReadObjectAsync(container, "missing", new ObjectReadOptions { IfMatch = "\"x\"", IfNoneMatch = "*" }, ct) == null, "a missing key is null whatever the conditions");
                    }, ct);
                }),

                SdkSuites.Case(L, "ContentEncodingBytes", "A stored Content-Encoding labels the bytes; reads return them as written (gzip and identity)", async ct =>
                {
                    await WithContainerAsync(async (client, container) =>
                    {
                        byte[] gzip;
                        using (MemoryStream compressed = new MemoryStream())
                        {
                            using (GZipStream zip = new GZipStream(compressed, CompressionLevel.Optimal, true))
                            {
                                zip.Write(Encoding.UTF8.GetBytes("hello, gzip, hello, gzip, hello"));
                            }
                            gzip = compressed.ToArray();
                        }

                        await client.WriteObjectAsync(container, "page.gz", gzip, new WriteObjectRequest { ContentType = "text/plain", ContentEncoding = "gzip" }, ct);
                        ObjectReadResult read = (await client.ReadObjectAsync(container, "page.gz", ct))!;
                        SdkSuites.AssertEqual("gzip", read.ContentEncoding, "Content-Encoding returned");
                        SdkSuites.Assert(read.Data.SequenceEqual(gzip), "the gzip bytes come back as written, not decoded");

                        byte[] plain = Encoding.UTF8.GetBytes("not compressed at all");
                        await client.WriteObjectAsync(container, "page.txt", plain, new WriteObjectRequest { ContentEncoding = "identity" }, ct);
                        ObjectReadResult identity = (await client.ReadObjectAsync(container, "page.txt", ct))!;
                        SdkSuites.AssertEqual("identity", identity.ContentEncoding, "identity returned");
                        SdkSuites.Assert(identity.Data.SequenceEqual(plain), "identity bytes as written");

                        using (Stream? stream = await client.OpenObjectAsync(container, "page.gz", ct))
                        using (MemoryStream copy = new MemoryStream())
                        {
                            await stream!.CopyToAsync(copy, ct);
                            SdkSuites.Assert(copy.ToArray().SequenceEqual(gzip), "the streaming read returns the gzip bytes too");
                        }
                    }, ct);
                }),

                SdkSuites.Case(L, "Websocket", "WebSocket writes and reads the attributes; REST reads what WebSockets wrote; conditions are refused", async ct =>
                {
                    await WithContainerAsync(async (client, container) =>
                    {
                        await using (PepperXWebsocketClient ws = SdkSuites.Websocket())
                        {
                            await ws.ConnectAsync(ct);
                            await ws.WriteObjectAsync(container, "ws.txt", Encoding.UTF8.GetBytes("ws-bytes"), new WriteObjectRequest
                            {
                                ContentType = "text/plain",
                                UserMetadata = new Dictionary<string, string> { { "origin", "ws" }, { "note", "café" } },
                                ContentDisposition = "inline; filename=\"ws.txt\"",
                                ContentEncoding = "identity",
                                ContentLanguage = "de",
                                CacheControl = "no-store",
                                ExpiresHeader = "Fri, 01 Jan 2027 00:00:00 GMT"
                            }, ct);

                            ObjectReadResult read = (await ws.ReadObjectResultAsync(container, "ws.txt", ct))!;
                            SdkSuites.AssertEqual("café", read.UserMetadata["note"], "note");
                            SdkSuites.AssertEqual("ws", read.UserMetadata["origin"], "origin");
                            SdkSuites.AssertEqual("inline; filename=\"ws.txt\"", read.ContentDisposition, "content disposition");
                            SdkSuites.AssertEqual("identity", read.ContentEncoding, "content encoding");
                            SdkSuites.AssertEqual("de", read.ContentLanguage, "content language");
                            SdkSuites.AssertEqual("no-store", read.CacheControl, "cache control");
                            SdkSuites.AssertEqual("Fri, 01 Jan 2027 00:00:00 GMT", read.ExpiresHeader, "Expires header");

                            ObjectMetadata metadata = (await ws.ReadObjectMetadataAsync(container, "ws.txt", ct))!;
                            SdkSuites.AssertEqual("café", metadata.UserMetadata["note"], "WebSocket metadata read");
                            SdkSuites.AssertEqual("Crc64Nvme", metadata.ChecksumAlgorithm, "WebSocket metadata checksum");

                            ObjectReadResult rest = (await client.ReadObjectAsync(container, "ws.txt", ct))!;
                            SdkSuites.AssertEqual("ws", rest.UserMetadata["origin"], "REST reads what WebSockets wrote");
                            SdkSuites.AssertEqual("de", rest.ContentLanguage, "REST content language");

                            await ExpectAsync<NotSupportedException>(() => ws.WriteObjectAsync(container, "ws.txt", Encoding.UTF8.GetBytes("x"), new WriteObjectRequest { IfMatch = rest.ETag }, ct), "If-Match over WebSockets").ConfigureAwait(false);
                            SdkSuites.AssertEqual("ws-bytes", Encoding.UTF8.GetString((await client.ReadObjectAsync(container, "ws.txt", ct))!.Data), "nothing was written");
                        }
                    }, ct);
                }),

                VersionedCase("PerVersion", "Each version keeps its own attributes; a read and a metadata read by version ID return that version's", async ct =>
                {
                    await WithContainerAsync(async (client, container) =>
                    {
                        await client.SetContainerVersioningAsync(container, ContainerVersioningStateEnum.Enabled, ct);
                        ObjectWriteResponse first = await client.WriteObjectAsync(container, "k", Encoding.UTF8.GetBytes("one"), new WriteObjectRequest { UserMetadata = new Dictionary<string, string> { { "rev", "1" } }, ContentLanguage = "en" }, ct);
                        await client.WriteObjectAsync(container, "k", Encoding.UTF8.GetBytes("two"), new WriteObjectRequest { UserMetadata = new Dictionary<string, string> { { "rev", "2" } } }, ct);

                        ObjectReadResult old = (await client.ReadObjectAsync(container, "k", new ObjectReadOptions { VersionId = first.VersionId }, ct))!;
                        SdkSuites.AssertEqual("one", Encoding.UTF8.GetString(old.Data), "old data");
                        SdkSuites.AssertEqual("1", old.UserMetadata["rev"], "old user metadata");
                        SdkSuites.AssertEqual("en", old.ContentLanguage, "old content language");
                        ObjectMetadata oldMetadata = (await client.ReadObjectMetadataAsync(container, "k", first.VersionId, ct))!;
                        SdkSuites.AssertEqual("1", oldMetadata.UserMetadata["rev"], "old version metadata");

                        ObjectReadResult latest = (await client.ReadObjectAsync(container, "k", ct))!;
                        SdkSuites.AssertEqual("2", latest.UserMetadata["rev"], "current user metadata");
                        SdkSuites.Assert(latest.ContentLanguage == null, "the current version has no content language");

                        ObjectReadResult oldNotModified = (await client.ReadObjectAsync(container, "k", new ObjectReadOptions { VersionId = first.VersionId, IfNoneMatch = old.ETag }, ct))!;
                        SdkSuites.Assert(oldNotModified.NotModified, "a conditional read of a version");
                        SdkSuites.AssertEqual(first.VersionId, oldNotModified.VersionId, "the 304 names the version");
                    }, ct);
                })
            });
        }

        #endregion

        #region Private-Methods

        private static ValueEnvelope Hash()
        {
            return ValueEnvelope.Parse("{\"Type\":\"Hash\",\"Encoding\":\"Utf8\",\"Count\":1,\"Value\":{\"a\":\"1\"}}");
        }

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(U, caseId, displayName, _ => body());
        }

        private static TestCaseDescriptor VersionedCase(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!String.Equals(Environment.GetEnvironmentVariable("PEPPERX_VERSIONING"), "1", StringComparison.Ordinal))
            {
                return new TestCaseDescriptor(L, caseId, displayName, _ => Task.CompletedTask,
                    skip: true, skipReason: "Set PEPPERX_VERSIONING=1 to run against a node with the versioning engine");
            }

            return SdkSuites.Case(L, caseId, displayName, body);
        }

        private static async Task WithContainerAsync(Func<PepperXRestClient, string, Task> body, CancellationToken ct)
        {
            using (PepperXRestClient client = SdkSuites.Rest())
            {
                string container = SdkSuites.NewContainerName();
                await client.CreateContainerAsync(container, null, ct).ConfigureAwait(false);
                try
                {
                    await body(client, container).ConfigureAwait(false);
                }
                finally
                {
                    await client.DeleteContainerAsync(container, true, ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task<ObjectMetadata> ReadMetadataFixtureAsync(string name)
        {
            using (HttpClient http = new HttpClient(new FixtureExchangeHandler(200, null, FixtureExchangeHandler.FixtureText("objects", name))))
            using (PepperXRestClient client = new PepperXRestClient("http://test", http))
            {
                return (await client.ReadObjectMetadataAsync("fixtures", "k").ConfigureAwait(false))!;
            }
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
            catch (Exception ex)
            {
                throw new Exception("Assertion failed: " + what + " must throw " + typeof(T).Name + ", threw " + ex.GetType().Name + ": " + ex.Message);
            }

            throw new Exception("Assertion failed: " + what + " must throw " + typeof(T).Name);
        }

        private static JsonObject MetadataUpdateAnswer(JsonObject request)
        {
            string operation = request["Operation"]!.GetValue<string>();
            if (request["Key"]?.GetValue<string>() == "missing")
            {
                return new JsonObject
                {
                    ["RequestId"] = request["RequestId"]!.GetValue<string>(),
                    ["Operation"] = operation,
                    ["Success"] = false,
                    ["StatusCode"] = 404,
                    ["Error"] = new JsonObject { ["Error"] = "NoSuchVersion", ["Message"] = "No such version." }
                };
            }

            JsonObject recorded = JsonNode.Parse(FixtureExchangeHandler.FixtureText("objects", "ws-update-metadata.json"))!.AsObject();
            recorded["RequestId"] = request["RequestId"]!.GetValue<string>();
            recorded["Operation"] = operation;
            return recorded;
        }

        private static JsonObject WebsocketAnswer(JsonObject request)
        {
            string operation = request["Operation"]!.GetValue<string>();
            if (operation == "ObjectRead")
            {
                JsonObject recorded = JsonNode.Parse(FixtureExchangeHandler.FixtureText("objects", "ws-read-attributes.json"))!.AsObject();
                recorded["RequestId"] = request["RequestId"]!.GetValue<string>();
                recorded["Operation"] = operation;
                return recorded;
            }

            return new JsonObject
            {
                ["RequestId"] = request["RequestId"]!.GetValue<string>(),
                ["Operation"] = operation,
                ["Success"] = true,
                ["StatusCode"] = 201,
                ["Result"] = JsonNode.Parse(WriteResponse)
            };
        }

        #endregion
    }
}
