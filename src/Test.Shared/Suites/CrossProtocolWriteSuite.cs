namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using Touchstone.Core;

    /// <summary>
    /// A key written on one protocol and changed on another behaves the same in Durable and Memory mode: what an in-place
    /// RESP change keeps, the event a whole structured write publishes, the versions the telemetry counters see, and the
    /// version a REST multipart completion reports.
    /// </summary>
    public static class CrossProtocolWriteSuite
    {
        private const string SuiteId = "CrossProtocolWrites";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestSuiteDescriptor(SuiteId, "Writes of one key across protocols", new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "InPlaceChangeKeepsMetadata", "APPEND, SETRANGE, and SETBIT on an object keep its labels, tags, metadata object, and content type; SET replaces them", InPlaceAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "StructuredWriteEvents", "A whole structured write publishes Written with Created and no command; a command that changes it publishes Modified", EventsAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "VersioningCounters", "versions_created and delete_markers_created count RESP writes and deletes and expiry, once each, like REST", CountersAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "MultipartVersionId", "A REST multipart completion returns VersionId and x-pepperx-version-id", MultipartAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "WriteRouteOpenApi", "The OpenAPI document gives POST /object the conditional headers and their statuses", OpenApiAsync, skipReason: skip)
            });
        }

        private static async Task InPlaceAsync(CancellationToken ct)
        {
            await WithAsync(false, async (server, http, resp, name) =>
            {
                string body = "{\"Key\":\"k\",\"DataBase64\":\"aGVsbG8=\",\"ContentType\":\"text/plain\",\"Labels\":[\"red\"],\"Tags\":{\"team\":\"a\"},\"Object\":{\"owner\":\"ada\"}}";
                foreach (string[] command in new[] { new[] { "APPEND", "k", "!" }, new[] { "SETRANGE", "k", "0", "J" }, new[] { "SETBIT", "k", "7", "1" } })
                {
                    Check.Equal(HttpStatusCode.Created, (await http.PostAsync("/v1.0/containers/" + name + "/object?key=k", Json(body), ct)).StatusCode, "REST write");
                    string before = await MetadataAsync(http, name, ct);
                    Check.True(before.Contains("ada") && before.Contains("red"), "the write stored them: " + before);
                    string reply = await resp.CommandAsync(command);
                    Check.False(reply.StartsWith('-'), command[0] + ": " + reply);
                    Check.Equal(before, await MetadataAsync(http, name, ct), command[0] + " keeps the metadata");
                }

                Check.True((await resp.CommandAsync("SET", "k", "v")).StartsWith("+OK"), "SET");
                string after = await MetadataAsync(http, name, ct);
                Check.False(after.Contains("ada") || after.Contains("red"), "SET writes a new value without them: " + after);
            }, ct);
        }

        private static async Task EventsAsync(CancellationToken ct)
        {
            await WithAsync(false, async (server, http, resp, name) =>
            {
                using (ObjectEventSubscription events = server.Server.Events!.Subscribe(new ObjectEventFilter { Containers = new List<string> { name } }))
                {
                    foreach (bool created in new[] { true, false })
                    {
                        using (StringContent envelope = new StringContent("{\"Type\":\"Hash\",\"Value\":{\"f\":\"1\"}}", Encoding.UTF8))
                        {
                            envelope.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(DataTypeApi.EnvelopeType);
                            HttpResponseMessage put = await http.PutAsync("/v1.0/containers/" + name + "/object?key=h", envelope, ct);
                            Check.Equal(HttpStatusCode.Created, put.StatusCode, "structured write: " + await put.Content.ReadAsStringAsync(ct));
                        }

                        ObjectEvent written = (await ExpiryTestHelper.NextAsync(events))!;
                        Check.Equal(ObjectEventTypeEnum.Written, written.EventType, "a whole write is Written");
                        Check.Equal(created, written.Created, "Created");
                        Check.Equal(ValueTypeEnum.Hash, written.ValueType, "value type");
                        Check.True(written.Command == null, "no command: " + written.Command);
                    }

                    await resp.CommandAsync("HSET", "h", "g", "2");
                    ObjectEvent changed = (await ExpiryTestHelper.NextAsync(events))!;
                    Check.Equal(ObjectEventTypeEnum.Modified, changed.EventType, "HSET is Modified");
                    Check.Equal("hset", changed.Command?.ToLowerInvariant(), "its command");
                }
            }, ct);
        }

        private static async Task CountersAsync(CancellationToken ct)
        {
            await WithAsync(true, async (server, http, resp, name) =>
            {
                // Versions counted are those kept as noncurrent: none for a new key, one when a write or delete supersedes one.
                async Task Expect(string label, int versions, int markers, Func<string, Task>? setup, Func<string, Task> body)
                {
                    // Every attempt repeats the whole scenario on a new key, so a miss or a double count fails all of them;
                    // only counts another suite records meanwhile are retried.
                    string seen = String.Empty;
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        string key = label.Replace(' ', '-') + "-" + attempt;
                        if (setup != null) await setup(key);
                        using (TelemetryCapture capture = new TelemetryCapture())
                        {
                            await body(key);
                            double v = capture.Sum("pepperx.versioning.versions_created", "pepperx.versioning", "enabled");
                            double m = capture.Sum("pepperx.versioning.delete_markers_created", "pepperx.versioning", "enabled");
                            if (v == versions && m == markers) return;
                            seen += " (" + v + " versions, " + m + " markers)";
                        }
                    }

                    throw new Exception(label + ": expected " + versions + " versions and " + markers + " markers, got" + seen);
                }

                string path = "/v1.0/containers/" + name + "/object?key=";
                async Task Put(string key) => Check.Equal(201, (int)(await http.PutAsync(path + key, new StringContent("x"), ct)).StatusCode, "PUT");
                Task Set(string key) => Ok(resp, "SET", key, "v");
                await Expect("rest new", 0, 0, null, Put);
                await Expect("rest overwrite", 1, 0, Put, Put);
                await Expect("rest delete", 1, 1, Put, async key => Check.True((await http.DeleteAsync(path + key, ct)).IsSuccessStatusCode, "DELETE"));
                await Expect("resp new", 0, 0, null, Set);
                await Expect("resp set", 1, 0, Set, Set);
                await Expect("resp append", 1, 0, Set, key => Ok(resp, "APPEND", key, "w"));
                await Expect("resp hset", 1, 0, key => Ok(resp, "HSET", key, "f", "1"), key => Ok(resp, "HSET", key, "f", "2"));
                await Expect("resp del", 1, 1, Set, key => Ok(resp, "DEL", key));
                await Expect("expiry", 1, 1, null, async key =>
                {
                    await Ok(resp, "SET", key, "v", "PX", "50");
                    string listing = String.Empty;
                    for (int i = 0; i < 150; i++)
                    {
                        await Task.Delay(100, ct);
                        listing = await http.GetStringAsync("/v1.0/containers/" + name + "/versions?prefix=" + key, ct);
                        if (listing.Contains("\"IsDeleteMarker\":true", StringComparison.Ordinal)) return;
                    }

                    throw new Exception("the key did not expire: " + listing);
                });
            }, ct);
        }

        private static async Task MultipartAsync(CancellationToken ct)
        {
            foreach (bool versioned in new[] { true, false })
            {
                await WithAsync(versioned, async (server, http, resp, name) =>
                {
                    string root = "/v1.0/containers/" + name + "/multipart-uploads";
                    JsonElement upload = DataTypeApi.Parse(await (await http.PostAsync(root + "?key=m", Json("{}"), ct)).Content.ReadAsStringAsync(ct));
                    string id = upload.GetProperty("UploadId").GetString()!;
                    JsonElement part = DataTypeApi.Parse(await (await http.PutAsync(root + "/" + id + "/parts/1", new StringContent("part"), ct)).Content.ReadAsStringAsync(ct));
                    HttpResponseMessage done = await http.PostAsync(root + "/" + id + "/complete", Json("{\"Parts\":[{\"PartNumber\":1,\"ETag\":\"" + part.GetProperty("ETag").GetString() + "\"}]}"), ct);
                    string text = await done.Content.ReadAsStringAsync(ct);
                    Check.Equal(HttpStatusCode.OK, done.StatusCode, "complete: " + text);
                    string version = DataTypeApi.Parse(text).GetProperty("VersionId").GetString()!;
                    Check.Equal(versioned, version != "null", "VersionId: " + version);
                    Check.Equal(version, done.Headers.GetValues("x-pepperx-version-id").Single(), "the header");
                    HttpResponseMessage read = await http.GetAsync("/v1.0/containers/" + name + "/object?key=m&versionId=" + version, ct);
                    Check.Equal("part", await read.Content.ReadAsStringAsync(ct), "the version reads back");
                }, ct);
            }
        }

        private static async Task OpenApiAsync(CancellationToken ct)
        {
            string text = await (await DataTypeApi.ClientAsync(ct)).GetStringAsync("/openapi.json", ct);
            JsonElement post = DataTypeApi.Parse(text).GetProperty("paths").GetProperty("/v1.0/containers/{container}/object").GetProperty("post");
            List<string?> names = post.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList();
            Check.True(names.Contains("If-Match") && names.Contains("If-None-Match"), "headers: " + String.Join(",", names));
            foreach (string status in new[] { "404", "409", "412" }) Check.True(post.GetProperty("responses").TryGetProperty(status, out _), "status " + status);
        }

        private static async Task WithAsync(bool versioned, Func<RestTestServer, HttpClient, RawResp, string, Task> body, CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s =>
            {
                s.Expiry.SweepIntervalSeconds = 1;
                s.Resp.DatabaseCount = 256;
            }, ct))
            {
                string name = DbTest.NewContainerName();
                Check.Equal(HttpStatusCode.Created, (await server.Client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct)).StatusCode, "container");
                int index = 64 + Random.Shared.Next(190);
                HttpResponseMessage mapped = await server.Client.PutAsync("/v1.0/containers/" + name + "/resp-index", Json("{\"Index\":" + index + "}"), ct);
                Check.True(mapped.IsSuccessStatusCode, "RESP index: " + await mapped.Content.ReadAsStringAsync(ct));
                try
                {
                    if (versioned) Check.Equal(HttpStatusCode.OK, (await server.Client.PutAsync("/v1.0/containers/" + name + "/versioning", Json("{\"State\":\"Enabled\"}"), ct)).StatusCode, "versioning");
                    using (RawResp resp = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
                    {
                        await Ok(resp, "SELECT", index.ToString());
                        await body(server, server.Client, resp, name);
                    }
                }
                finally
                {
                    await server.Client.DeleteAsync("/v1.0/containers/" + name + "?force=true", CancellationToken.None);
                }
            }
        }

        private static async Task Ok(RawResp resp, params string[] command)
        {
            string reply = await resp.CommandAsync(command);
            Check.False(reply.StartsWith('-'), String.Join(" ", command) + ": " + reply);
        }

        private static async Task<string> MetadataAsync(HttpClient http, string name, CancellationToken ct)
        {
            JsonElement meta = DataTypeApi.Parse(await http.GetStringAsync("/v1.0/containers/" + name + "/object/metadata?key=k", ct));
            return String.Join("|", new[] { "Labels", "Tags", "Object", "ContentType" }.Select(p => p + "=" + (meta.TryGetProperty(p, out JsonElement v) ? v.GetRawText() : "")));
        }

        private static StringContent Json(string text)
        {
            return new StringContent(text, Encoding.UTF8, "application/json");
        }
    }
}
