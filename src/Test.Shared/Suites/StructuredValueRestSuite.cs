namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// Structured values on the REST object routes (M13-01, D12): envelope reads with headers and paging,
    /// envelope writes, replacing across types, filters, versions, OpenAPI and CORS (T-API), and the
    /// envelope cases T-ENV-45 to 50 through the routes. Built for Durable and retargeted to Memory.
    /// </summary>
    public static class StructuredValueRestSuite
    {
        private const string Suite = "StructuredValueRest";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // T-API-28 to 32: GET, HEAD, and metadata of each type.
            int n = 28;
            foreach (StructuredSample sample in StructuredSample.All)
            {
                StructuredSample s = sample;
                cases.Add(Case("T-API-" + n++, "GET, HEAD, and metadata of a " + s.Type, skip, async (c, ct) =>
                {
                    await s.CreateAsync(c, "v", ct);
                    string etag;
                    long length;
                    using (HttpResponseMessage get = await DataTypeApi.GetObjectAsync(c, "v", String.Empty, ct))
                    {
                        string body = await get.Content.ReadAsStringAsync(ct);
                        Check.Equal(200, (int)get.StatusCode, "GET 200: " + body);
                        Check.Equal(DataTypeApi.EnvelopeType, get.Content.Headers.ContentType?.MediaType, "content type");
                        JsonElement env = DataTypeApi.Parse(body);
                        Check.Equal(s.Type, env.GetProperty("Type").GetString(), "Type");
                        Check.Equal("Utf8", env.GetProperty("Encoding").GetString(), "Encoding");
                        Check.Equal(s.Count, env.GetProperty("Count").GetInt64(), "Count");
                        Check.Equal(s.ValueJson, Normalize(s, env.GetProperty("Value")), "Value");
                        Check.Equal(s.Type, Header(get, "x-pepperx-value-type"), "value-type header");
                        Check.Equal(s.Count.ToString(), Header(get, "x-pepperx-member-count"), "member-count header");
                        Check.True(Int64.Parse(Header(get, "x-pepperx-version")) > 0, "version header");
                        etag = get.Headers.ETag?.Tag ?? String.Empty;
                        Check.Equal("\"" + Md5(Encoding.UTF8.GetBytes(body)) + "\"", etag, "ETag is the body MD5");
                        length = Encoding.UTF8.GetByteCount(body);
                    }

                    using (HttpResponseMessage head = await Send(HttpMethod.Head, "/v1.0/containers/" + c + "/object?key=v", ct))
                    {
                        Check.Equal(200, (int)head.StatusCode, "HEAD 200");
                        Check.Equal(s.Type, Header(head, "x-pepperx-value-type"), "HEAD value-type");
                        Check.Equal(s.Count.ToString(), Header(head, "x-pepperx-member-count"), "HEAD member-count");
                        Check.Equal(DataTypeApi.EnvelopeType, head.Content.Headers.ContentType?.MediaType, "HEAD content type");
                    }

                    JsonElement meta = await GetJsonAsync("/v1.0/containers/" + c + "/object/metadata?key=v", ct);
                    Check.Equal(s.Type, meta.GetProperty("ValueType").GetString(), "metadata ValueType");
                    Check.Equal(s.Count, meta.GetProperty("MemberCount").GetInt64(), "metadata MemberCount");
                    Check.True(meta.GetProperty("Version").GetInt64() > 0, "metadata Version");
                    Check.True(meta.GetProperty("MemberBytes").GetInt64() > 0, "metadata MemberBytes");
                }));
            }

            // T-API-33 to 37: envelope PUT of each type.
            foreach (StructuredSample sample in StructuredSample.All)
            {
                StructuredSample s = sample;
                cases.Add(Case("T-API-" + n++, "Envelope PUT of a " + s.Type, skip, async (c, ct) =>
                {
                    JsonElement created = await DataTypeApi.PutEnvelopeAsync(c, "v", s.EnvelopeJson, 201, ct);
                    Check.Equal(s.Type, created.GetProperty("ValueType").GetString(), "ValueType");
                    Check.Equal(s.Count, created.GetProperty("MemberCount").GetInt64(), "MemberCount");
                    Check.False(created.GetProperty("Replaced").GetBoolean(), "new key");
                    Check.Equal(s.RedisType, (await DataTypeApi.ReplyAsync(c, "v", "TYPE", Array.Empty<object?>(), ct)).GetString(), "TYPE");
                    Check.Equal(s.ReadReplyJson, await s.ReadAsync(c, "v", ct), "read back with a command");
                    JsonElement again = await DataTypeApi.PutEnvelopeAsync(c, "v", s.EnvelopeJson, 201, ct);
                    Check.True(again.GetProperty("Replaced").GetBoolean(), "replaced");
                    Check.True(again.GetProperty("Version").GetInt64() > created.GetProperty("Version").GetInt64(), "version advances");
                    Check.Equal(s.ReadReplyJson, await s.ReadAsync(c, "v", ct), "the replacement holds exactly the envelope");
                }));
            }

            // T-API-38 to 42: replacing across types.
            cases.Add(Case("T-API-38", "An envelope PUT replaces a string", skip, async (c, ct) =>
            {
                await PutTextAsync(c, "k", "plain", "text/plain", ct);
                await DataTypeApi.PutEnvelopeAsync(c, "k", StructuredSample.All[0].EnvelopeJson, 201, ct);
                Check.Equal("hash", (await DataTypeApi.ReplyAsync(c, "k", "TYPE", Array.Empty<object?>(), ct)).GetString(), "now a hash");
            }));
            cases.Add(Case("T-API-39", "A plain PUT replaces a structured value with a string (D12)", skip, async (c, ct) =>
            {
                await StructuredSample.All[1].CreateAsync(c, "k", ct);
                await PutTextAsync(c, "k", "plain", "text/plain", ct);
                Check.Equal("string", (await DataTypeApi.ReplyAsync(c, "k", "TYPE", Array.Empty<object?>(), ct)).GetString(), "now a string");
                using (HttpResponseMessage get = await DataTypeApi.GetObjectAsync(c, "k", String.Empty, ct))
                {
                    Check.Equal("plain", await get.Content.ReadAsStringAsync(ct), "bytes");
                    Check.Equal("String", Header(get, "x-pepperx-value-type"), "String value type");
                }
            }));
            cases.Add(Case("T-API-40", "An envelope PUT replaces one structured type with another", skip, async (c, ct) =>
            {
                await StructuredSample.All[0].CreateAsync(c, "k", ct);
                await DataTypeApi.PutEnvelopeAsync(c, "k", StructuredSample.All[1].EnvelopeJson, 201, ct);
                Check.Equal("list", (await DataTypeApi.ReplyAsync(c, "k", "TYPE", Array.Empty<object?>(), ct)).GetString(), "hash to list");
                await DataTypeApi.PutEnvelopeAsync(c, "k", StructuredSample.All[3].EnvelopeJson, 201, ct);
                Check.Equal("zset", (await DataTypeApi.ReplyAsync(c, "k", "TYPE", Array.Empty<object?>(), ct)).GetString(), "list to sorted set");
                await DataTypeApi.PutEnvelopeAsync(c, "k", StructuredSample.All[4].EnvelopeJson, 201, ct);
                Check.Equal("stream", (await DataTypeApi.ReplyAsync(c, "k", "TYPE", Array.Empty<object?>(), ct)).GetString(), "sorted set to stream");
            }));
            cases.Add(Case("T-API-41", "Base64 envelopes round trip binary members", skip, async (c, ct) =>
            {
                string bin = Convert.ToBase64String(new byte[] { 0xff, 0x00, 0x7f });
                await DataTypeApi.PutEnvelopeAsync(c, "b", "{\"Type\":\"Set\",\"Encoding\":\"Base64\",\"Value\":[\"" + bin + "\",\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("t")) + "\"]}", 201, ct);
                JsonElement env = await DataTypeApi.ReadEnvelopeAsync(c, "b", String.Empty, ct);
                Check.Equal("Base64", env.GetProperty("Encoding").GetString(), "Base64 on read");
                Check.True(env.GetProperty("Value").EnumerateArray().Any(e => e.GetString() == bin), "binary member kept");
            }));
            cases.Add(Case("T-API-42", "POST /object with ValueType and Value, or a whole envelope in Value", skip, async (c, ct) =>
            {
                JsonElement inner = await DataTypeApi.PostAsync("/v1.0/containers/" + c + "/object?key=p1", "{\"ValueType\":\"Hash\",\"Value\":{\"f\":\"v\"},\"Labels\":[\"x\"]}", 201, ct);
                Check.Equal("Hash", inner.GetProperty("ValueType").GetString(), "inner value");
                Check.Equal("{\"f\":\"v\"}", (await DataTypeApi.ReplyAsync(c, "p1", "HGETALL", Array.Empty<object?>(), ct)).GetRawText(), "hash written");
                await DataTypeApi.PostAsync("/v1.0/containers/" + c + "/object?key=p2", "{\"Value\":{\"Type\":\"List\",\"Value\":[\"a\"]}}", 201, ct);
                Check.Equal("[\"a\"]", (await DataTypeApi.ReplyAsync(c, "p2", "LRANGE", new object?[] { 0, -1 }, ct)).GetRawText(), "whole envelope");
                JsonElement meta = await GetJsonAsync("/v1.0/containers/" + c + "/object/metadata?key=p1", ct);
                Check.Equal("[\"x\"]", meta.GetProperty("Labels").GetRawText(), "labels kept on a structured value");
            }));

            // T-API-43 to 45: member paging.
            cases.Add(Case("T-API-43", "offset and count page the members; Count stays the total", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "l", "RPUSH", new object?[] { "a", "b", "c", "d", "e" }, ct);
                JsonElement page = await DataTypeApi.ReadEnvelopeAsync(c, "l", "&offset=1&count=2", ct);
                Check.Equal("[\"b\",\"c\"]", page.GetProperty("Value").GetRawText(), "slice");
                Check.Equal(5L, page.GetProperty("Count").GetInt64(), "total");
                JsonElement tail = await DataTypeApi.ReadEnvelopeAsync(c, "l", "&offset=4", ct);
                Check.Equal("[\"e\"]", tail.GetProperty("Value").GetRawText(), "offset only");
                JsonElement none = await DataTypeApi.ReadEnvelopeAsync(c, "l", "&offset=9", ct);
                Check.Equal("[]", none.GetProperty("Value").GetRawText(), "past the end");
            }));
            cases.Add(Case("T-API-44", "Invalid offset and count are refused", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "l", "RPUSH", new object?[] { "a" }, ct);
                foreach (string q in new string[] { "&offset=-1", "&count=-2", "&offset=x", "&count=1.5" })
                {
                    using (HttpResponseMessage r = await DataTypeApi.GetObjectAsync(c, "l", q, ct))
                    {
                        Check.Equal(400, (int)r.StatusCode, "refused: " + q);
                    }
                }
            }));
            cases.Add(Case("T-API-45", "A string ignores member paging", skip, async (c, ct) =>
            {
                await PutTextAsync(c, "s", "hello", "text/plain", ct);
                using (HttpResponseMessage r = await DataTypeApi.GetObjectAsync(c, "s", "&offset=1&count=1", ct))
                {
                    Check.Equal("hello", await r.Content.ReadAsStringAsync(ct), "whole string");
                }
            }));

            // T-API-46 to 49: valueType filters and listing fields.
            cases.Add(Case("T-API-46", "valueType filters the listing (query string)", skip, async (c, ct) =>
            {
                await SeedMixedAsync(c, ct);
                JsonElement hashes = await GetJsonAsync("/v1.0/containers/" + c + "/objects?valueType=Hash", ct);
                Check.Equal("h", string.Join(",", Keys(hashes)), "hash only");
                JsonElement two = await GetJsonAsync("/v1.0/containers/" + c + "/objects?valueTypes=list,String", ct);
                Check.Equal("l,s", string.Join(",", Keys(two).OrderBy(k => k, StringComparer.Ordinal)), "list and string, case-insensitive");
                using (HttpResponseMessage bad = await (await DataTypeApi.ClientAsync(ct)).GetAsync("/v1.0/containers/" + c + "/objects?valueType=Nope", ct))
                {
                    Check.Equal(400, (int)bad.StatusCode, "unknown type refused");
                }
            }));
            cases.Add(Case("T-API-47", "ValueTypes filters container enumeration and search (body)", skip, async (c, ct) =>
            {
                await SeedMixedAsync(c, ct);
                JsonElement page = await DataTypeApi.PostAsync("/v1.0/containers/" + c + "/objects/enumerate", "{\"ValueTypes\":[\"SortedSet\"]}", 200, ct);
                Check.Equal("z", string.Join(",", Keys(page)), "sorted set only");
                JsonElement search = await DataTypeApi.PostAsync("/v1.0/objects/enumerate", "{\"Containers\":[\"" + c + "\"],\"ValueTypes\":[\"List\",\"Hash\"]}", 200, ct);
                Check.Equal("h,l", string.Join(",", Keys(search).OrderBy(k => k, StringComparer.Ordinal)), "cross-container search");
            }));
            cases.Add(Case("T-API-48", "Listing entries carry ValueType, Version, MemberCount, MemberBytes, and EncodingHint", skip, async (c, ct) =>
            {
                await SeedMixedAsync(c, ct);
                await DataTypeApi.CommandAsync(c, "p", "PFADD", new object?[] { "a" }, ct);
                JsonElement list = await GetJsonAsync("/v1.0/containers/" + c + "/objects", ct);
                foreach (JsonElement o in Objects(list))
                {
                    string key = o.GetProperty("Key").GetString()!;
                    Check.True(o.TryGetProperty("ValueType", out JsonElement vt), key + " ValueType");
                    Check.True(o.GetProperty("Version").GetInt64() > 0, key + " Version");
                    // EncodingHint names a string's variant (a HyperLogLog here) and is absent otherwise. The Memory
                    // engine recognizes a HyperLogLog on read and does not record the hint in key metadata.
                    if (key == "p" && TestTarget.Current == TestTargetEnum.Durable) Check.Equal("hyperloglog", o.TryGetProperty("EncodingHint", out JsonElement hint) ? hint.GetString() : null, "HyperLogLog hint");
                    if (key == "l")
                    {
                        Check.Equal("List", vt.GetString(), "list type");
                        Check.Equal(3L, o.GetProperty("MemberCount").GetInt64(), "member count");
                        // Durable counts member payload bytes; Memory counts the bytes the value occupies in memory.
                        long memberBytes = o.GetProperty("MemberBytes").GetInt64();
                        Check.True(TestTarget.Current == TestTargetEnum.Durable ? memberBytes == 6 : memberBytes >= 6, "member bytes " + memberBytes);
                        Check.Equal(memberBytes, o.GetProperty("SizeBytes").GetInt64(), "SizeBytes is the member bytes");
                    }
                }
            }));
            cases.Add(Case("T-API-49", "x-pepperx-version advances on every change", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "f", "1" }, ct);
                long v1 = await VersionAsync(c, "h", ct);
                await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "g", "2" }, ct);
                long v2 = await VersionAsync(c, "h", ct);
                await DataTypeApi.PutEnvelopeAsync(c, "h", "{\"Type\":\"Hash\",\"Value\":{\"z\":\"9\"}}", 201, ct);
                long v3 = await VersionAsync(c, "h", ct);
                Check.True(v1 > 0 && v2 > v1 && v3 > v2, "versions " + v1 + " < " + v2 + " < " + v3);
                await DataTypeApi.CommandAsync(c, "h", "HGET", new object?[] { "z" }, ct);
                Check.Equal(v3, await VersionAsync(c, "h", ct), "a read does not change the version");
                await PutTextAsync(c, "s", "x", "text/plain", ct);
                Check.True(await VersionAsync(c, "s", ct) > 0, "strings carry a version too");
            }));

            cases.Add(Case("T-API-50", "OpenAPI documents the command, transaction, and envelope surface", skip, async (c, ct) =>
            {
                string spec = await (await (await DataTypeApi.ClientAsync(ct)).GetAsync("/openapi.json", ct)).Content.ReadAsStringAsync(ct);
                JsonElement doc = DataTypeApi.Parse(spec);
                JsonElement paths = doc.GetProperty("paths");
                Check.True(paths.TryGetProperty("/v1.0/containers/{container}/command", out JsonElement cmd) && cmd.TryGetProperty("post", out _), "POST /command");
                Check.True(paths.TryGetProperty("/v1.0/containers/{container}/transaction", out JsonElement tx) && tx.TryGetProperty("post", out _), "POST /transaction");
                JsonElement schemas = doc.GetProperty("components").GetProperty("schemas");
                foreach (string name in new string[] { "ValueEnvelope", "HashEnvelope", "ListEnvelope", "SetEnvelope", "SortedSetEnvelope", "StreamEnvelope", "JsonEnvelope", "CommandRequest", "CommandResponse", "TransactionRequest", "TransactionWatch", "TransactionResponse", "ObjectWriteResponse", "ApiErrorResponse" })
                {
                    Check.True(schemas.TryGetProperty(name, out _), "schema " + name);
                }
                Check.True(spec.Contains("\"Data Types\"", StringComparison.Ordinal), "Data Types tag");
                string put = paths.GetProperty("/v1.0/containers/{container}/object").GetProperty("put").GetRawText();
                Check.True(put.Contains("application/vnd.pepperx.value", StringComparison.Ordinal), "PUT /object documents the envelope content type");
                string get = paths.GetProperty("/v1.0/containers/{container}/object").GetProperty("get").GetRawText();
                Check.True(get.Contains("x-pepperx-version", StringComparison.Ordinal) && get.Contains("offset", StringComparison.Ordinal), "GET /object documents version and paging");
                Check.True(cmd.GetRawText().Contains("CommandNotAllowed", StringComparison.Ordinal), "command errors documented");
            }));
            cases.Add(Case("T-API-51", "CORS allows and exposes the new headers", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "f", "1" }, ct);
                using (HttpResponseMessage get = await DataTypeApi.GetObjectAsync(c, "h", String.Empty, ct))
                {
                    string expose = Header(get, "Access-Control-Expose-Headers");
                    foreach (string h in new string[] { "x-pepperx-value-type", "x-pepperx-member-count", "x-pepperx-version", "x-pepperx-version-id", "x-pepperx-delete-marker" })
                    {
                        Check.True(expose.Contains(h, StringComparison.OrdinalIgnoreCase), "exposes " + h);
                    }
                }
                using (HttpResponseMessage options = await Send(HttpMethod.Options, "/v1.0/containers/" + c + "/command", ct))
                {
                    Check.True(Header(options, "Access-Control-Allow-Methods").Contains("POST", StringComparison.Ordinal), "POST allowed");
                }
            }));
            cases.Add(Case("T-API-52", "A stream envelope with consumer groups round trips", skip, async (c, ct) =>
            {
                string env = "{\"Type\":\"Stream\",\"Value\":[{\"Id\":\"1-1\",\"Fields\":[\"a\",\"1\"]},{\"Id\":\"2-1\",\"Fields\":[\"b\",\"2\"]}],\"Groups\":[{\"Name\":\"workers\",\"LastDeliveredId\":\"1-1\",\"EntriesRead\":1,\"Consumers\":[\"w1\"]}]}";
                await DataTypeApi.PutEnvelopeAsync(c, "s", env, 201, ct);
                JsonElement groups = await DataTypeApi.ReplyAsync(c, "s", "XINFO", new object?[] { "GROUPS" }, ct);
                Check.Equal("workers", groups[0].GetProperty("name").GetString(), "group restored");
                Check.Equal("1-1", groups[0].GetProperty("last-delivered-id").GetString(), "last delivered id");
                JsonElement read = await DataTypeApi.ReplyAsync(c, null, "XREADGROUP", new object?[] { "GROUP", "workers", "w2", "STREAMS", "s", ">" }, ct);
                Check.Equal("[[\"2-1\",[\"b\",\"2\"]]]", read.GetProperty("s").GetRawText(), "the group continues after its last delivered id");
                JsonElement back = await DataTypeApi.ReadEnvelopeAsync(c, "s", String.Empty, ct);
                Check.Equal("workers", back.GetProperty("Groups")[0].GetProperty("Name").GetString(), "groups in the envelope");
                Check.Equal("2-1", back.GetProperty("LastId").GetString(), "LastId");
            }));
            cases.Add(Case("T-API-53", "An envelope over Storage.MaxStructuredWriteBytes is refused with 413", skip, async (c, ct) =>
            {
                await using (RestTestServer small = await RestTestServer.StartAsync(TestTarget.Current, false, false, false, false, s => s.Storage.MaxStructuredWriteBytes = 1024, ct))
                {
                    await small.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + c + "\"}", Encoding.UTF8, "application/json"), ct);
                    StringBuilder sb = new StringBuilder("{\"Type\":\"List\",\"Value\":[");
                    for (int i = 0; i < 200; i++) sb.Append(i == 0 ? String.Empty : ",").Append("\"element-").Append(i).Append('"');
                    sb.Append("]}");
                    StringContent content = new StringContent(sb.ToString(), Encoding.UTF8);
                    content.Headers.ContentType = new MediaTypeHeaderValue(DataTypeApi.EnvelopeType);
                    using (HttpResponseMessage r = await small.Client.PutAsync("/v1.0/containers/" + c + "/object?key=big", content, ct))
                    {
                        Check.Equal(413, (int)r.StatusCode, "413: " + await r.Content.ReadAsStringAsync(ct));
                    }
                    using (HttpResponseMessage get = await small.Client.GetAsync("/v1.0/containers/" + c + "/object?key=big", ct))
                    {
                        Check.Equal(404, (int)get.StatusCode, "nothing written");
                    }
                    await small.Client.DeleteAsync("/v1.0/containers/" + c + "?force=true", ct);
                }
            }));
            cases.Add(Case("T-API-54", "A range request applies to the envelope's JSON body", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "l", "RPUSH", new object?[] { "a", "b" }, ct);
                string whole = await (await DataTypeApi.GetObjectAsync(c, "l", String.Empty, ct)).Content.ReadAsStringAsync(ct);
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, "/v1.0/containers/" + c + "/object?key=l"))
                {
                    req.Headers.Range = new RangeHeaderValue(0, 9);
                    using (HttpResponseMessage r = await (await DataTypeApi.ClientAsync(ct)).SendAsync(req, ct))
                    {
                        Check.Equal(206, (int)r.StatusCode, "206");
                        Check.Equal(whole.Substring(0, 10), await r.Content.ReadAsStringAsync(ct), "first ten bytes");
                        Check.Equal("bytes 0-9/" + Encoding.UTF8.GetByteCount(whole), r.Content.Headers.ContentRange?.ToString(), "Content-Range");
                    }
                }
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, "/v1.0/containers/" + c + "/object?key=l"))
                {
                    req.Headers.Range = new RangeHeaderValue(100000, null);
                    using (HttpResponseMessage r = await (await DataTypeApi.ClientAsync(ct)).SendAsync(req, ct))
                    {
                        Check.Equal(416, (int)r.StatusCode, "416 past the end");
                    }
                }
            }));
            cases.Add(Case("T-API-55", "A concurrent envelope PUT and command mutation leave one complete value", skip, async (c, ct) =>
            {
                StringBuilder sb = new StringBuilder("{\"Type\":\"Set\",\"Value\":[");
                for (int i = 0; i < 500; i++) sb.Append(i == 0 ? String.Empty : ",").Append("\"m").Append(i).Append('"');
                sb.Append("]}");
                string env = sb.ToString();
                for (int round = 0; round < 5; round++)
                {
                    Task put = DataTypeApi.PutEnvelopeAsync(c, "s", env, 201, ct);
                    Task add = DataTypeApi.CommandAsync(c, "s", "SADD", new object?[] { "extra" }, 200, ct);
                    await Task.WhenAll(put, add);
                    long card = (await DataTypeApi.ReplyAsync(c, "s", "SCARD", Array.Empty<object?>(), ct)).GetInt64();
                    Check.True(card == 500 || card == 501, "either the envelope alone or the envelope plus the command: " + card);
                }
            }));
            cases.Add(Case("T-API-56", "A malformed envelope is 400 InvalidValueEnvelope and changes nothing", skip, async (c, ct) =>
            {
                await DataTypeApi.CommandAsync(c, "k", "SET", new object?[] { "keep" }, ct);
                foreach (string bad in new string[] { "{\"Type\":\"Hash\",\"Value\":[1]}", "{\"Value\":[]}", "{\"Type\":\"Nope\",\"Value\":[]}", "not json", "{\"Type\":\"SortedSet\",\"Value\":[{\"Member\":\"a\",\"Score\":\"x\"}]}" })
                {
                    JsonElement e = await DataTypeApi.PutEnvelopeAsync(c, "k", bad, 400, ct);
                    Check.Equal("InvalidValueEnvelope", DataTypeApi.ErrorOf(e), "code for " + bad);
                }
                Check.Equal("keep", (await DataTypeApi.ReplyAsync(c, "k", "GET", Array.Empty<object?>(), ct)).GetString(), "unchanged");
            }));
            cases.Add(Case("T-API-57", "Expiry headers apply to an envelope PUT; no header means no expiry", skip, async (c, ct) =>
            {
                StringContent content = new StringContent(StructuredSample.All[0].EnvelopeJson, Encoding.UTF8);
                content.Headers.ContentType = new MediaTypeHeaderValue(DataTypeApi.EnvelopeType);
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + c + "/object?key=t") { Content = content })
                {
                    req.Headers.TryAddWithoutValidation("x-pepperx-ttl-seconds", "300");
                    using (HttpResponseMessage r = await (await DataTypeApi.ClientAsync(ct)).SendAsync(req, ct))
                    {
                        Check.Equal(201, (int)r.StatusCode, "written");
                    }
                }
                long ttl = (await DataTypeApi.ReplyAsync(c, "t", "TTL", Array.Empty<object?>(), ct)).GetInt64();
                Check.True(ttl > 290 && ttl <= 300, "ttl " + ttl);
                await DataTypeApi.PutEnvelopeAsync(c, "t", StructuredSample.All[0].EnvelopeJson, 201, ct);
                Check.Equal(-1L, (await DataTypeApi.ReplyAsync(c, "t", "TTL", Array.Empty<object?>(), ct)).GetInt64(), "a replace without a header has no expiry, as SET");
            }));

            // T-ENV-45 to 50 through the object routes on this target.
            string[][] empties = new string[][]
            {
                new string[] { "T-ENV-45", "Hash", "{}", "HSET", "f", "v" },
                new string[] { "T-ENV-46", "List", "[]", "RPUSH", "a" },
                new string[] { "T-ENV-47", "Set", "[]", "SADD", "a" },
                new string[] { "T-ENV-48", "SortedSet", "[]", "ZADD", "1", "a" }
            };
            foreach (string[] e in empties)
            {
                string[] row = e;
                cases.Add(Case(row[0], "An empty " + row[1] + " envelope PUT deletes the key", skip, async (c, ct) =>
                {
                    object?[] rest = row.Skip(4).Cast<object?>().ToArray();
                    await DataTypeApi.CommandAsync(c, "k", row[3], rest, ct);
                    JsonElement r = await DataTypeApi.PutEnvelopeAsync(c, "k", "{\"Type\":\"" + row[1] + "\",\"Value\":" + row[2] + "}", 200, ct);
                    Check.True(r.GetProperty("Deleted").GetBoolean(), "Deleted");
                    Check.Equal(0L, (await DataTypeApi.ReplyAsync(c, "k", "EXISTS", Array.Empty<object?>(), ct)).GetInt64(), "gone");
                    using (HttpResponseMessage get = await DataTypeApi.GetObjectAsync(c, "k", String.Empty, ct))
                    {
                        Check.Equal(404, (int)get.StatusCode, "404 over REST");
                    }
                }));
            }
            cases.Add(Case("T-ENV-49", "A stream envelope with groups and no entries is kept", skip, async (c, ct) =>
            {
                await DataTypeApi.PutEnvelopeAsync(c, "s", "{\"Type\":\"Stream\",\"Value\":[],\"Groups\":[{\"Name\":\"g\",\"LastDeliveredId\":\"0-0\"}]}", 201, ct);
                Check.Equal("stream", (await DataTypeApi.ReplyAsync(c, "s", "TYPE", Array.Empty<object?>(), ct)).GetString(), "kept");
                Check.Equal(1, (await DataTypeApi.ReplyAsync(c, "s", "XINFO", new object?[] { "GROUPS" }, ct)).GetArrayLength(), "group survives");
                JsonElement bare = await DataTypeApi.PutEnvelopeAsync(c, "s", "{\"Type\":\"Stream\",\"Value\":[]}", 200, ct);
                Check.True(bare.GetProperty("Deleted").GetBoolean(), "an empty stream without groups deletes the key");
            }));
            cases.Add(Case("T-ENV-50", "Plain application/json stores a string", skip, async (c, ct) =>
            {
                string document = "{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\"}}";
                await PutTextAsync(c, "doc", document, "application/json", ct);
                Check.Equal("string", (await DataTypeApi.ReplyAsync(c, "doc", "TYPE", Array.Empty<object?>(), ct)).GetString(), "a string, even when it looks like an envelope");
                Check.Equal(document, (await DataTypeApi.ReplyAsync(c, "doc", "GET", Array.Empty<object?>(), ct)).GetString(), "bytes kept");
            }));

            return new TestSuiteDescriptor(Suite, "Structured values on REST", cases);
        }

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<string, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + " " + name, async ct =>
            {
                string container = await DataTypeApi.NewContainerAsync(ct);
                try
                {
                    await body(container, ct);
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(container, ct);
                }
            }, skipReason: skip);
        }

        /// <summary>
        /// Normalize a read Value for comparison with a sample (sorted set scores print as written).
        /// </summary>
        /// <param name="sample">Sample.</param>
        /// <param name="value">Value element.</param>
        /// <returns>Compact JSON.</returns>
        internal static string Normalize(StructuredSample sample, JsonElement value)
        {
            if (sample.Type == "Set")
            {
                return "[" + string.Join(",", value.EnumerateArray().Select(e => "\"" + e.GetString() + "\"").OrderBy(x => x, StringComparer.Ordinal)) + "]";
            }
            return value.GetRawText();
        }

        private static async Task SeedMixedAsync(string c, CancellationToken ct)
        {
            await DataTypeApi.CommandAsync(c, "h", "HSET", new object?[] { "f", "v" }, ct);
            await DataTypeApi.CommandAsync(c, "l", "RPUSH", new object?[] { "ab", "cde", "f" }, ct);
            await DataTypeApi.CommandAsync(c, "z", "ZADD", new object?[] { 1, "m" }, ct);
            await PutTextAsync(c, "s", "text", "text/plain", ct);
        }

        private static IEnumerable<JsonElement> Objects(JsonElement page)
        {
            if (page.TryGetProperty("Objects", out JsonElement objects)) return objects.EnumerateArray().ToList();
            return Enumerable.Empty<JsonElement>();
        }

        private static List<string> Keys(JsonElement page)
        {
            return Objects(page).Select(o => o.GetProperty("Key").GetString()!).ToList();
        }

        private static async Task PutTextAsync(string c, string key, string text, string contentType, CancellationToken ct)
        {
            using (HttpResponseMessage r = await (await DataTypeApi.ClientAsync(ct)).PutAsync("/v1.0/containers/" + c + "/object?key=" + key, new StringContent(text, Encoding.UTF8, contentType), ct))
            {
                Check.True(r.IsSuccessStatusCode, "string written: " + (int)r.StatusCode);
            }
        }

        private static async Task<JsonElement> GetJsonAsync(string path, CancellationToken ct)
        {
            using (HttpResponseMessage r = await (await DataTypeApi.ClientAsync(ct)).GetAsync(path, ct))
            {
                string text = await r.Content.ReadAsStringAsync(ct);
                Check.Equal(200, (int)r.StatusCode, "GET " + path + ": " + text);
                return DataTypeApi.Parse(text);
            }
        }

        private static async Task<HttpResponseMessage> Send(HttpMethod method, string path, CancellationToken ct)
        {
            using (HttpRequestMessage req = new HttpRequestMessage(method, path))
            {
                return await (await DataTypeApi.ClientAsync(ct)).SendAsync(req, ct);
            }
        }

        private static async Task<long> VersionAsync(string c, string key, CancellationToken ct)
        {
            using (HttpResponseMessage head = await Send(HttpMethod.Head, "/v1.0/containers/" + c + "/object?key=" + key, ct))
            {
                string v = Header(head, "x-pepperx-version");
                return v.Length == 0 ? -1 : Int64.Parse(v);
            }
        }

        /// <summary>
        /// A response header from the headers or the content headers, or empty.
        /// </summary>
        /// <param name="r">Response.</param>
        /// <param name="name">Header name.</param>
        /// <returns>Value.</returns>
        internal static string Header(HttpResponseMessage r, string name)
        {
            if (r.Headers.TryGetValues(name, out IEnumerable<string>? v)) return string.Join(",", v);
            if (r.Content.Headers.TryGetValues(name, out IEnumerable<string>? cv)) return string.Join(",", cv);
            return String.Empty;
        }

        /// <summary>
        /// Lowercase hex MD5.
        /// </summary>
        /// <param name="data">Bytes.</param>
        /// <returns>Hex.</returns>
        internal static string Md5(byte[] data)
        {
            return Convert.ToHexString(System.Security.Cryptography.MD5.HashData(data)).ToLowerInvariant();
        }
    }
}
