namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;

    /// <summary>
    /// Binary keys and the empty key (M24). <see cref="UnitSuite"/> checks the key encoding offline, including the
    /// requests the REST client builds (through a recording HTTP handler). <see cref="LiveSuite"/> runs against a node
    /// and is skipped unless <c>PEPPERX_M24=1</c>, because servers before M24 do not implement the contract.
    /// </summary>
    public static class KeySuites
    {
        #region Public-Members

        /// <summary>
        /// Whether the live binary and empty key cases run: <c>PEPPERX_M24=1</c> and a reachable node.
        /// </summary>
        public static bool LiveEnabled
        {
            get
            {
                return String.Equals(Environment.GetEnvironmentVariable("PEPPERX_M24"), "1", StringComparison.Ordinal);
            }
        }

        #endregion

        #region Private-Members

        private const string EmptyKeyMessage = "The empty key is reachable only over RESP and the command interface.";

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private static readonly byte[][] _NastyKeys = new byte[][]
        {
            new byte[] { 0x00, 0x61 },
            new byte[] { 0x61, 0x00, 0x62 },
            new byte[] { 0x80 },
            new byte[] { 0xff },
            new byte[] { 0xef, 0xbf, 0xbd },
            new byte[] { 0xc0, 0x80 },
            new byte[] { 0xed, 0xa0, 0x80 },
            new byte[] { 0xe2, 0x82 },
            new byte[] { 0xc3, 0xa9 },
            new byte[] { 0xe2, 0x82, 0xac },
            new byte[] { 0xf0, 0x9f, 0x98, 0x80 },
            new byte[] { 0x0d, 0x0a, 0x09, 0x20 },
            new byte[] { 0xff, 0xff, 0xff, 0xff }
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Offline cases: the key helper, model mapping, and the requests the REST client sends.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor("SdkKeys", "SDK: binary keys and the empty key (no node)", new List<TestCaseDescriptor>
            {
                Unit("IsText", "Valid UTF-8 is text; lone, overlong, surrogate, and truncated sequences are not", () =>
                {
                    SdkSuites.Assert(PepperXKey.IsText(Array.Empty<byte>()), "empty key is text");
                    SdkSuites.Assert(PepperXKey.IsText(new byte[] { 0x00, 0x61 }), "NUL is text");
                    SdkSuites.Assert(PepperXKey.IsText(new byte[] { 0xef, 0xbf, 0xbd }), "U+FFFD encoded is text");
                    SdkSuites.Assert(PepperXKey.IsText(new byte[] { 0xf0, 0x9f, 0x98, 0x80 }), "four-byte character is text");
                    SdkSuites.Assert(!PepperXKey.IsText(new byte[] { 0xff }), "0xff is binary");
                    SdkSuites.Assert(!PepperXKey.IsText(new byte[] { 0x80 }), "0x80 is binary");
                    SdkSuites.Assert(!PepperXKey.IsText(new byte[] { 0xc0, 0x80 }), "overlong is binary");
                    SdkSuites.Assert(!PepperXKey.IsText(new byte[] { 0xed, 0xa0, 0x80 }), "encoded surrogate is binary");
                    SdkSuites.Assert(!PepperXKey.IsText(new byte[] { 0xe2, 0x82 }), "truncated sequence is binary");
                    SdkSuites.AssertEqual<string?>("café", PepperXKey.ToText(new byte[] { 0x63, 0x61, 0x66, 0xc3, 0xa9 }), "text decodes");
                    SdkSuites.AssertEqual<string?>(null, PepperXKey.ToText(new byte[] { 0xff }), "binary has no text");
                    return Task.CompletedTask;
                }),

                Unit("WireRoundTrip", "Every key of the nasty set round-trips through Key or KeyBase64", () =>
                {
                    foreach (byte[] key in _NastyKeys)
                    {
                        PepperXKey.ToWire(key, out string? text, out string? base64);
                        SdkSuites.Assert((text == null) != (base64 == null), "exactly one field set for " + PepperXKey.Display(key));
                        SdkSuites.AssertEqual(PepperXKey.IsText(key), text != null, "text exactly when valid UTF-8 for " + PepperXKey.Display(key));
                        AssertBytes(key, PepperXKey.FromWire(text, base64), "round trip of " + PepperXKey.Display(key));
                    }

                    PepperXKey.ToWire(Array.Empty<byte>(), out string? emptyText, out string? emptyBase64);
                    SdkSuites.AssertEqual<string?>(String.Empty, emptyText, "empty key travels as Key \"\"");
                    SdkSuites.AssertEqual<string?>(null, emptyBase64, "empty key has no KeyBase64");
                    PepperXKey.ToWire(null, out string? nullText, out string? nullBase64);
                    SdkSuites.Assert(nullText == null && nullBase64 == null, "null key sets neither field");
                    SdkSuites.Assert(PepperXKey.FromWire(null, null) == null, "neither field is no key");
                    AssertBytes(new byte[] { 0xff }, PepperXKey.FromWire("ignored", "/w=="), "KeyBase64 wins over Key");
                    return Task.CompletedTask;
                }),

                Unit("Base64Alphabets", "KeyBase64 decodes standard and URL-safe base64 with or without padding", () =>
                {
                    byte[] expected = new byte[] { 0xfb, 0xff, 0xbf };
                    AssertBytes(expected, PepperXKey.FromBase64("+/+/"), "standard");
                    AssertBytes(expected, PepperXKey.FromBase64("-_-_"), "URL-safe");
                    AssertBytes(new byte[] { 0xff }, PepperXKey.FromBase64("/w"), "unpadded");
                    AssertBytes(Array.Empty<byte>(), PepperXKey.FromBase64(""), "empty");
                    SdkSuites.AssertEqual("/w==", PepperXKey.ToBase64(new byte[] { 0xff }), "writes standard padded base64");
                    bool threw = false;
                    try
                    {
                        PepperXKey.FromBase64("abcde");
                    }
                    catch (FormatException)
                    {
                        threw = true;
                    }
                    SdkSuites.Assert(threw, "invalid base64 refused");
                    return Task.CompletedTask;
                }),

                Unit("Display", "Binary keys display in redis-cli quoted form and the empty key as \"\"", () =>
                {
                    SdkSuites.AssertEqual("\"\\xff\\x00abc\"", PepperXKey.Display(new byte[] { 0xff, 0x00, 0x61, 0x62, 0x63 }), "binary display");
                    SdkSuites.AssertEqual("\"\"", PepperXKey.Display(Array.Empty<byte>()), "empty display");
                    SdkSuites.AssertEqual("café", PepperXKey.Display(Encoding.UTF8.GetBytes("café")), "text displays as is");
                    SdkSuites.AssertEqual("\"a\\\"b\\\\c\\r\\n\\t\\a\\b\"", PepperXKey.Quote(Encoding.ASCII.GetBytes("a\"b\\c\r\n\t\a\b")), "escapes");
                    SdkSuites.AssertEqual("\"\\xc0\\x80\"", PepperXKey.Display(null, "wIA="), "display of the JSON pair");
                    SdkSuites.AssertEqual("\"\"", PepperXKey.Display("", null), "display of Key \"\"");
                    return Task.CompletedTask;
                }),

                Unit("QueryParameter", "Text keys use key=, other bytes keyBase64=, both escaped", () =>
                {
                    SdkSuites.AssertEqual("key=caf%C3%A9%2Fx", PepperXKey.QueryParameter("café/x"), "text key");
                    SdkSuites.AssertEqual("key=caf%C3%A9%2Fx", PepperXKey.QueryParameter(Encoding.UTF8.GetBytes("café/x")), "text bytes use key=");
                    SdkSuites.AssertEqual("keyBase64=%2Fw%3D%3D", PepperXKey.QueryParameter(new byte[] { 0xff }), "binary key");
                    SdkSuites.AssertEqual("key=", PepperXKey.QueryParameter(Array.Empty<byte>()), "empty key is sent, for the server to refuse");
                    return Task.CompletedTask;
                }),

                Unit("ResponseModels", "Key null plus KeyBase64 maps to KeyBytes on every response model", () =>
                {
                    string binary = "{\"Key\":null,\"KeyBase64\":\"/wBh\"}";
                    string empty = "{\"Key\":\"\"}";
                    byte[] expected = new byte[] { 0xff, 0x00, 0x61 };

                    ObjectMetadata meta = Deserialize<ObjectMetadata>(binary);
                    SdkSuites.Assert(meta.Key == null, "metadata Key null");
                    AssertBytes(expected, meta.KeyBytes, "metadata KeyBytes");
                    AssertBytes(Array.Empty<byte>(), Deserialize<ObjectMetadata>(empty).KeyBytes, "metadata empty key");
                    AssertBytes(Encoding.UTF8.GetBytes("café"), Deserialize<ObjectMetadata>("{\"Key\":\"café\"}").KeyBytes, "metadata text key");

                    AssertBytes(expected, Deserialize<ObjectEvent>(binary).KeyBytes, "event KeyBytes");
                    AssertBytes(Array.Empty<byte>(), Deserialize<ObjectEvent>(empty).KeyBytes, "event empty key");
                    AssertBytes(expected, Deserialize<TopKeyEntry>(binary).KeyBytes, "top key KeyBytes");
                    AssertBytes(expected, Deserialize<ObjectWriteResponse>(binary).KeyBytes, "write response KeyBytes");
                    AssertBytes(expected, Deserialize<ObjectExpiryResponse>(binary).KeyBytes, "expiry response KeyBytes");

                    TopKeysResponse top = Deserialize<TopKeysResponse>("{\"Keys\":[{\"Key\":null,\"KeyBase64\":\"/w==\"},{\"Key\":\"\"}]}");
                    AssertBytes(new byte[] { 0xff }, top.Keys[0].KeyBytes, "top keys list binary");
                    AssertBytes(Array.Empty<byte>(), top.Keys[1].KeyBytes, "top keys list empty");

                    EnumerationResult<ObjectMetadata> page = Deserialize<EnumerationResult<ObjectMetadata>>("{\"Objects\":[{\"Key\":null,\"KeyBase64\":\"gA==\"},{\"Key\":\"\"},{\"Key\":\"a\"}]}");
                    AssertBytes(new byte[] { 0x80 }, page.Objects[0].KeyBytes, "listing binary key");
                    SdkSuites.AssertEqual<string?>(String.Empty, page.Objects[1].Key, "listing empty key");
                    SdkSuites.Assert(Deserialize<ObjectEvent>("{\"EventId\":\"evt_1\"}").KeyBytes!.Length == 0, "an event without a key field has the default empty Key");
                    return Task.CompletedTask;
                }),

                Unit("CommandRequestJson", "CommandRequest sends Key for text and \"\", KeyBase64 for binary, nothing when keyless", () =>
                {
                    string binary = JsonSerializer.Serialize(CommandRequest.ForKeyBytes(new byte[] { 0xff }, "GET"), _Json);
                    SdkSuites.Assert(binary.Contains("\"KeyBase64\":\"/w==\"") && !binary.Contains("\"Key\":"), "binary key: " + binary);

                    string empty = JsonSerializer.Serialize(new CommandRequest("", "GET"), _Json);
                    SdkSuites.Assert(empty.Contains("\"Key\":\"\"") && !empty.Contains("KeyBase64"), "empty key: " + empty);

                    string keyless = JsonSerializer.Serialize(new CommandRequest(null, "DBSIZE"), _Json);
                    SdkSuites.Assert(!keyless.Contains("\"Key\"") && !keyless.Contains("KeyBase64"), "keyless: " + keyless);

                    CommandRequest text = CommandRequest.ForKeyBytes(Encoding.UTF8.GetBytes("café"), "GET");
                    SdkSuites.AssertEqual<string?>("café", text.Key, "text bytes become Key");
                    SdkSuites.Assert(!JsonSerializer.Serialize(text, _Json).Contains("KeyBytes"), "KeyBytes is not serialized");

                    CommandRequest switched = CommandRequest.ForKeyBytes(new byte[] { 0x80 }, "GET");
                    switched.KeyBytes = Encoding.UTF8.GetBytes("a");
                    SdkSuites.Assert(switched.Key == "a" && switched.KeyBase64 == null, "setting text bytes clears KeyBase64");
                    switched.KeyBytes = null;
                    SdkSuites.Assert(switched.Key == null && switched.KeyBase64 == null, "null KeyBytes makes the command keyless");
                    return Task.CompletedTask;
                }),

                Unit("TransactionJson", "Transactions carry KeyBase64 on commands and watches", () =>
                {
                    TransactionRequest tx = new TransactionRequest()
                        .WatchKey(new byte[] { 0xff, 0x01 }, 3)
                        .WatchKey("", 0)
                        .AddKeyBytes(new byte[] { 0xff, 0x01 }, "SET", "v")
                        .Add("", "INCR");
                    string json = JsonSerializer.Serialize(tx, _Json);
                    using (JsonDocument doc = JsonDocument.Parse(json))
                    {
                        JsonElement watch = doc.RootElement.GetProperty("Watch");
                        SdkSuites.AssertEqual("/wE=", watch[0].GetProperty("KeyBase64").GetString(), "binary watch");
                        SdkSuites.Assert(!watch[0].TryGetProperty("Key", out _), "binary watch has no Key");
                        SdkSuites.AssertEqual("", watch[1].GetProperty("Key").GetString(), "empty-key watch");
                        JsonElement commands = doc.RootElement.GetProperty("Commands");
                        SdkSuites.AssertEqual("/wE=", commands[0].GetProperty("KeyBase64").GetString(), "binary command");
                        SdkSuites.AssertEqual("", commands[1].GetProperty("Key").GetString(), "empty-key command");
                    }
                    return Task.CompletedTask;
                }),

                Unit("TimeSeriesKeys", "Time series envelopes read and write SourceKeyBase64 and DestinationKeyBase64", () =>
                {
                    TimeSeriesValue ts = (TimeSeriesValue)ValueEnvelope.Parse("{\"Type\":\"TimeSeries\",\"Retention\":0,\"Labels\":{},\"SourceKey\":null,\"SourceKeyBase64\":\"/w==\",\"Rules\":[{\"DestinationKey\":null,\"DestinationKeyBase64\":\"gA==\",\"Aggregation\":\"AVG\",\"BucketDuration\":1000,\"AlignTimestamp\":0},{\"DestinationKey\":\"\",\"Aggregation\":\"SUM\",\"BucketDuration\":1000,\"AlignTimestamp\":0}],\"Count\":0,\"Value\":[]}");
                    AssertBytes(new byte[] { 0xff }, ts.SourceKeyBytes, "source key bytes");
                    AssertBytes(new byte[] { 0x80 }, ts.Rules[0].DestinationKeyBytes, "destination key bytes");
                    AssertBytes(Array.Empty<byte>(), ts.Rules[1].DestinationKeyBytes, "empty destination key");
                    string written = ts.ToJsonString();
                    SdkSuites.Assert(written.Contains("\"SourceKeyBase64\":\"/w==\"") && !written.Contains("\"SourceKey\":"), "source key written as base64: " + written);
                    SdkSuites.Assert(written.Contains("\"DestinationKeyBase64\":\"gA==\""), "destination written as base64");
                    SdkSuites.Assert(written.Contains("\"DestinationKey\":\"\""), "empty destination written as text");
                    return Task.CompletedTask;
                }),

                Unit("ReplyKeys", "Base64 replies give exact key bytes; index prefixes keep their bytes", () =>
                {
                    using (JsonDocument doc = JsonDocument.Parse("{\"Reply\":[\"/w==\",\"\",\"YQ==\"],\"ReplyEncoding\":\"Base64\"}"))
                    {
                        List<byte[]?> keys = CommandReply.FromResponse(doc.RootElement).AsBytesList();
                        AssertBytes(new byte[] { 0xff }, keys[0], "binary key from KEYS");
                        AssertBytes(Array.Empty<byte>(), keys[1], "empty key from KEYS");
                        AssertBytes(new byte[] { 0x61 }, keys[2], "text key from KEYS");
                    }

                    using (JsonDocument doc = JsonDocument.Parse("{\"index_name\":\"i\",\"index_definition\":{\"key_type\":\"HASH\",\"prefixes\":[null,\"doc:\"]},\"PrefixesBase64\":[\"/w==\",null]}"))
                    {
                        SearchIndexInfo info = SearchIndexInfo.Parse(doc.RootElement);
                        AssertBytes(new byte[] { 0xff }, info.PrefixBytes[0], "binary prefix from PrefixesBase64");
                        AssertBytes(Encoding.UTF8.GetBytes("doc:"), info.PrefixBytes[1], "text prefix");
                    }

                    using (JsonDocument doc = JsonDocument.Parse("{\"aW5kZXhfbmFtZQ==\":\"aQ==\",\"aW5kZXhfZGVmaW5pdGlvbg==\":{\"a2V5X3R5cGU=\":\"SEFTSA==\",\"cHJlZml4ZXM=\":[\"/w==\"]}}"))
                    {
                        SearchIndexInfo info = SearchIndexInfo.Parse(new CommandReply(doc.RootElement, "Base64"));
                        AssertBytes(new byte[] { 0xff }, info.PrefixBytes[0], "binary prefix from a base64 reply");
                    }
                    return Task.CompletedTask;
                }),

                Unit("RestRequests", "The REST client addresses object routes with key= or keyBase64= and sends command keys in the body", async () =>
                {
                    RecordingHandler handler = new RecordingHandler();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://node.test", http))
                    {
                        handler.Respond(HttpStatusCode.OK, "{\"Key\":null,\"KeyBase64\":\"/wA=\",\"ExtentId\":\"x\"}");
                        ObjectWriteResponse write = await client.WriteObjectAsync("c", new byte[] { 0xff, 0x00 }, Encoding.UTF8.GetBytes("v"));
                        SdkSuites.AssertEqual("/v1.0/containers/c/object?keyBase64=%2FwA%3D", handler.LastPathAndQuery, "binary write route");
                        AssertBytes(new byte[] { 0xff, 0x00 }, write.KeyBytes, "write response key");

                        handler.Respond(HttpStatusCode.OK, "{\"Key\":\"café\"}");
                        await client.WriteObjectAsync("c", "café", Encoding.UTF8.GetBytes("v"), new WriteObjectRequest { NoOverwrite = true });
                        SdkSuites.AssertEqual("/v1.0/containers/c/object?key=caf%C3%A9&nooverwrite=true", handler.LastPathAndQuery, "text write route");

                        handler.Respond(HttpStatusCode.OK, "{\"Key\":null,\"KeyBase64\":\"gA==\"}");
                        ObjectMetadata? meta = await client.ReadObjectMetadataAsync("c", new byte[] { 0x80 });
                        SdkSuites.AssertEqual("/v1.0/containers/c/object/metadata?keyBase64=gA%3D%3D", handler.LastPathAndQuery, "metadata route");
                        AssertBytes(new byte[] { 0x80 }, meta!.KeyBytes, "metadata key");

                        handler.Respond(HttpStatusCode.OK, "{\"Key\":null,\"KeyBase64\":\"gA==\",\"Applied\":true}");
                        await client.UpdateExpiryAsync("c", new byte[] { 0x80 }, new UpdateExpiryRequest { TtlSeconds = 60 });
                        SdkSuites.AssertEqual("/v1.0/containers/c/object/expiry?keyBase64=gA%3D%3D", handler.LastPathAndQuery, "expiry route");

                        handler.Respond(HttpStatusCode.NoContent, "");
                        SdkSuites.Assert(await client.DeleteObjectAsync("c", new byte[] { 0x80 }), "delete");
                        SdkSuites.AssertEqual(HttpMethod.Delete, handler.LastMethod, "delete method");
                        SdkSuites.AssertEqual("/v1.0/containers/c/object?keyBase64=gA%3D%3D", handler.LastPathAndQuery, "delete route");

                        handler.Respond(HttpStatusCode.OK, "");
                        SdkSuites.Assert(await client.ObjectExistsAsync("c", new byte[] { 0x80 }), "head");
                        SdkSuites.AssertEqual(HttpMethod.Head, handler.LastMethod, "head method");

                        handler.Respond(HttpStatusCode.OK, "v", "text/plain");
                        ValueReadResult? value = await client.ReadValueAsync("c", new byte[] { 0xff }, 0, 10);
                        SdkSuites.AssertEqual("/v1.0/containers/c/object?keyBase64=%2Fw%3D%3D&offset=0&count=10", handler.LastPathAndQuery, "value read route");
                        SdkSuites.Assert(value!.Key == null, "value result Key null for a binary key");
                        AssertBytes(new byte[] { 0xff }, value.KeyBytes, "value result key bytes");

                        handler.Respond(HttpStatusCode.OK, "{\"Reply\":\"OK\"}");
                        await client.ExecuteCommandAsync("c", new CommandRequest("", "SET", "v"));
                        SdkSuites.AssertEqual("/v1.0/containers/c/command", handler.LastPathAndQuery, "command route has no key query");
                        SdkSuites.Assert(handler.LastBody.Contains("\"Key\":\"\""), "empty key in the body: " + handler.LastBody);

                        handler.Respond(HttpStatusCode.OK, "{\"Reply\":\"OK\"}");
                        await client.ExecuteKeyBytesCommandAsync("c", new byte[] { 0xff }, "SET", "v");
                        SdkSuites.Assert(handler.LastBody.Contains("\"KeyBase64\":\"/w==\"") && !handler.LastBody.Contains("\"Key\":"), "binary key in the body: " + handler.LastBody);

                        handler.Respond(HttpStatusCode.OK, "{\"Reply\":0}");
                        await client.ExecuteCommandAsync("c", null, "DBSIZE");
                        SdkSuites.Assert(!handler.LastBody.Contains("\"Key\""), "keyless command sends no key: " + handler.LastBody);

                        handler.Respond(HttpStatusCode.BadRequest, "{\"Error\":\"BadRequest\",\"Message\":\"" + EmptyKeyMessage + "\"}");
                        bool refused = false;
                        try
                        {
                            await client.WriteObjectAsync("c", "", Encoding.UTF8.GetBytes("v"));
                        }
                        catch (PepperXException ex)
                        {
                            refused = ex.Message.Contains(EmptyKeyMessage, StringComparison.Ordinal);
                        }
                        SdkSuites.AssertEqual("/v1.0/containers/c/object?key=", handler.LastPathAndQuery, "empty key sent as is");
                        SdkSuites.Assert(refused, "the server's empty-key refusal surfaces with its message");

                        // Key and KeyBase64 may both be sent; the server checks that they name the same bytes (M24.6).
                        handler.Respond(HttpStatusCode.OK, "{\"Reply\":\"v\"}");
                        await client.ExecuteCommandAsync("c", new CommandRequest { Key = "a", KeyBase64 = "YQ==", Command = "GET" });
                        SdkSuites.Assert(handler.LastBody.Contains("\"Key\":\"a\"") && handler.LastBody.Contains("\"KeyBase64\":\"YQ==\""), "both key fields sent as given: " + handler.LastBody);
                    }
                }),

                Unit("InterfaceDefaults", "The interface's byte[] members default to the text members for text keys", async () =>
                {
                    TextOnlyClient client = new TextOnlyClient();
                    await ((IPepperXCommandClient)client).ReadValueAsync("c", Encoding.UTF8.GetBytes("café"));
                    SdkSuites.AssertEqual<string?>("café", client.LastKey, "text bytes delegate to the text overload");
                    bool refused = false;
                    try
                    {
                        await ((IPepperXCommandClient)client).ReadValueAsync("c", new byte[] { 0xff });
                    }
                    catch (NotSupportedException)
                    {
                        refused = true;
                    }
                    SdkSuites.Assert(refused, "a binary key on a text-only client is refused");
                })
            });
        }

        /// <summary>
        /// Live cases against a node implementing M24. Skipped unless <c>PEPPERX_M24=1</c> and the node is reachable.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor("SdkKeysLive", "SDK: binary keys and the empty key (node with M24)", new List<TestCaseDescriptor>
            {
                Live("RestObjects", "REST object routes write, read, list, expire, and delete binary keys", async ct =>
                {
                    using (PepperXRestClient client = new PepperXRestClient(SdkSuites.RestUrl))
                    {
                        string container = SdkSuites.NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            byte[] a = new byte[] { 0xff };
                            byte[] b = new byte[] { 0x80 };
                            byte[] c = new byte[] { 0xef, 0xbf, 0xbd };
                            await client.WriteObjectAsync(container, a, Encoding.UTF8.GetBytes("a"), null, ct);
                            await client.WriteObjectAsync(container, b, Encoding.UTF8.GetBytes("b"), null, ct);
                            await client.WriteObjectAsync(container, c, Encoding.UTF8.GetBytes("c"), null, ct);

                            SdkSuites.AssertEqual("a", Encoding.UTF8.GetString((await client.ReadObjectAsync(container, a, ct))!.Data), "0xff is its own key");
                            SdkSuites.AssertEqual("b", Encoding.UTF8.GetString((await client.ReadObjectAsync(container, b, ct))!.Data), "0x80 is its own key");
                            SdkSuites.AssertEqual("c", Encoding.UTF8.GetString((await client.ReadObjectAsync(container, "�", ct))!.Data), "U+FFFD is a text key");

                            ObjectMetadata? meta = await client.ReadObjectMetadataAsync(container, a, ct);
                            SdkSuites.Assert(meta!.Key == null, "metadata Key null for a binary key");
                            AssertBytes(a, meta.KeyBytes, "metadata KeyBytes");

                            ObjectExpiryResponse expiry = await client.UpdateExpiryAsync(container, a, new UpdateExpiryRequest { TtlSeconds = 600 }, ct);
                            AssertBytes(a, expiry.KeyBytes, "expiry response KeyBytes");

                            EnumerationResult<ObjectMetadata> page = await client.EnumerateObjectsAsync(container, new EnumerationQuery { MaxResults = 100 }, ct);
                            SdkSuites.AssertEqual(3, page.Objects.Count, "three keys listed");
                            int binaryListed = 0;
                            foreach (ObjectMetadata item in page.Objects) if (item.Key == null && item.KeyBase64 != null) binaryListed++;
                            SdkSuites.AssertEqual(2, binaryListed, "binary keys listed with KeyBase64");

                            SdkSuites.Assert(await client.DeleteObjectAsync(container, a, ct), "binary key deleted");
                            SdkSuites.Assert(!await client.ObjectExistsAsync(container, a, ct), "binary key gone");
                            SdkSuites.Assert(await client.ObjectExistsAsync(container, b, ct), "other binary key kept");
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Live("RestEmptyKey", "REST object routes refuse the empty key; the command interface and listings reach it", async ct =>
                {
                    using (PepperXRestClient client = new PepperXRestClient(SdkSuites.RestUrl))
                    {
                        string container = SdkSuites.NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            await AssertEmptyKeyRefusedAsync(() => client.WriteObjectAsync(container, "", Encoding.UTF8.GetBytes("v"), null, ct), "write");
                            await AssertEmptyKeyRefusedAsync(() => client.ReadObjectMetadataAsync(container, Array.Empty<byte>(), ct), "metadata");
                            await AssertEmptyKeyRefusedAsync(() => client.DeleteObjectAsync(container, "", ct), "delete");

                            await client.ExecuteCommandAsync(container, "", "SET", "empty");
                            SdkSuites.AssertEqual<string?>("empty", (await client.ExecuteCommandAsync(container, "", "GET")).AsString(), "GET of the empty key");
                            SdkSuites.AssertEqual("string", await client.KeyTypeAsync(container, Array.Empty<byte>(), ct), "TYPE of the empty key");

                            EnumerationResult<ObjectMetadata> page = await client.EnumerateObjectsAsync(container, new EnumerationQuery { MaxResults = 100 }, ct);
                            SdkSuites.AssertEqual(1, page.Objects.Count, "the empty key is listed");
                            SdkSuites.AssertEqual<string?>(String.Empty, page.Objects[0].Key, "listed as Key \"\"");

                            CommandReply keys = await client.ExecuteCommandAsync(container, null, "KEYS", "*");
                            AssertBytes(Array.Empty<byte>(), keys.AsBytesList()[0], "KEYS returns the empty key");
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Live("TypedHelpers", "The typed helpers take byte[] keys, including the empty key (clarification 13)", async ct =>
                {
                    using (PepperXRestClient client = new PepperXRestClient(SdkSuites.RestUrl))
                    {
                        string container = SdkSuites.NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            byte[] hash = new byte[] { 0x68, 0x3a, 0xff };
                            SdkSuites.AssertEqual(1L, await client.HashSetAsync(container, hash, new Dictionary<string, string> { { "f", "v" } }, ct), "HSET on a binary key");
                            SdkSuites.AssertEqual<string?>("v", await client.HashGetAsync(container, hash, "f", ct), "HGET on a binary key");
                            SdkSuites.AssertEqual("hash", await client.KeyTypeAsync(container, hash, ct), "TYPE of the binary hash");

                            byte[] list = new byte[] { 0x00, 0x80 };
                            SdkSuites.AssertEqual(2L, await client.ListPushAsync(container, list, new[] { "a", "b" }, false, ct), "RPUSH on a binary key");
                            SdkSuites.AssertEqual(2L, await client.ListLengthAsync(container, list, ct), "LLEN on a binary key");

                            SdkSuites.AssertEqual(5L, await client.IncrementAsync(container, Array.Empty<byte>(), 5, ct), "INCRBY on the empty key");
                            SdkSuites.AssertEqual(1L, await client.SetAddAsync(container, new byte[] { 0xfe }, new[] { "m" }, ct), "SADD on a binary key");
                            SdkSuites.Assert(await client.SetIsMemberAsync(container, new byte[] { 0xfe }, "m", ct), "SISMEMBER on a binary key");

                            CommandReply keys = await client.ExecuteCommandAsync(container, null, "KEYS", "*");
                            SdkSuites.AssertEqual(4, keys.AsBytesList().Count, "four keys, byte-exact");
                        }
                        finally
                        {
                            await client.ExecuteCommandAsync(container, "", "DEL");
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Live("CommandInterface", "Commands and transactions address binary keys with KeyBase64", async ct =>
                {
                    using (PepperXRestClient client = new PepperXRestClient(SdkSuites.RestUrl))
                    {
                        string container = SdkSuites.NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        try
                        {
                            byte[] key = new byte[] { 0x00, 0xff, 0x61 };
                            await client.ExecuteKeyBytesCommandAsync(container, key, "HSET", "f", "1");
                            HashValue? hash = await client.ReadValueAsync<HashValue>(container, key, null, null, ct);
                            SdkSuites.AssertEqual("1", hash!.Fields["f"], "hash at a binary key");

                            CommandReply keys = await client.ExecuteCommandAsync(container, null, "KEYS", "*");
                            SdkSuites.AssertEqual("Base64", keys.ReplyEncoding, "KEYS with a binary key replies in base64");
                            AssertBytes(key, keys.AsBytesList()[0], "KEYS returns the exact bytes");

                            ValueReadResult? read = await client.ReadValueAsync(container, key, null, null, ct);
                            TransactionResult stale = await client.ExecuteTransactionAsync(container, new TransactionRequest()
                                .WatchKey(key, read!.Version + 1)
                                .AddKeyBytes(key, "HSET", "f", "2"), ct);
                            SdkSuites.Assert(!stale.Executed, "watch on a binary key at a stale version aborts");

                            TransactionResult ok = await client.ExecuteTransactionAsync(container, new TransactionRequest()
                                .WatchKey(key, read.Version)
                                .AddKeyBytes(key, "HSET", "f", "2"), ct);
                            SdkSuites.Assert(ok.Executed, "watch on a binary key at its version runs");
                        }
                        finally
                        {
                            await client.DeleteContainerAsync(container, true, ct);
                        }
                    }
                }),

                Live("Websocket", "WebSocket object operations, commands, and events carry binary and empty keys", async ct =>
                {
                    await using (PepperXWebsocketClient client = new PepperXWebsocketClient(SdkSuites.WebsocketUrl))
                    {
                        await client.ConnectAsync(ct);
                        string container = SdkSuites.NewContainerName();
                        await client.CreateContainerAsync(container, null, ct);
                        List<ObjectEvent> events = new List<ObjectEvent>();
                        object eventsLock = new object();
                        client.NotificationReceived += (sender, args) =>
                        {
                            lock (eventsLock) events.Add(args.Event);
                        };
                        try
                        {
                            await client.SubscribeAsync(new ObjectEventFilter { Containers = new List<string> { container } }, ct);
                            byte[] key = new byte[] { 0xfe, 0x01 };
                            ObjectWriteResponse write = await client.WriteObjectAsync(container, key, Encoding.UTF8.GetBytes("x"), null, ct);
                            AssertBytes(key, write.KeyBytes, "write response key");
                            byte[]? data = await client.ReadObjectAsync(container, key, ct);
                            SdkSuites.AssertEqual("x", Encoding.UTF8.GetString(data!), "read by KeyBase64");
                            ObjectMetadata? meta = await client.ReadObjectMetadataAsync(container, key, ct);
                            AssertBytes(key, meta!.KeyBytes, "metadata key");

                            await client.ExecuteCommandAsync(container, "", "SET", "e");
                            SdkSuites.AssertEqual<string?>("e", (await client.ExecuteCommandAsync(container, "", "GET")).AsString(), "the empty key over Command");

                            await AssertEmptyKeyRefusedAsync(() => client.ReadObjectMetadataAsync(container, "", ct), "WebSocket metadata");

                            await SdkSuites.WaitUntilAsync(() => { lock (eventsLock) return events.Count >= 2; }, TimeSpan.FromSeconds(10), "two events", ct);
                            bool sawBinary = false;
                            bool sawEmpty = false;
                            lock (eventsLock)
                            {
                                foreach (ObjectEvent e in events)
                                {
                                    if (e.Key == null && e.KeyBytes != null && e.KeyBytes.AsSpan().SequenceEqual(key)) sawBinary = true;
                                    if (e.Key == "") sawEmpty = true;
                                }
                            }
                            SdkSuites.Assert(sawBinary, "event for the binary key carries KeyBase64");
                            SdkSuites.Assert(sawEmpty, "event for the empty key carries Key \"\"");
                            SdkSuites.Assert(await client.DeleteObjectAsync(container, key, ct), "binary key deleted");
                        }
                        finally
                        {
                            // The empty key is reachable only through Command, so it is deleted there before the container.
                            await client.ExecuteCommandAsync(container, "", "DEL");
                            await client.DeleteContainerAsync(container, ct);
                        }
                    }
                })
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor("SdkKeys", caseId, displayName, _ => body());
        }

        private static TestCaseDescriptor Live(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!LiveEnabled)
            {
                return new TestCaseDescriptor("SdkKeysLive", caseId, displayName, _ => Task.CompletedTask,
                    skip: true, skipReason: "Set PEPPERX_M24=1 to run against a node that implements binary and empty keys (M24)");
            }
            return SdkSuites.Case("SdkKeysLive", caseId, displayName, body);
        }

        private static async Task AssertEmptyKeyRefusedAsync(Func<Task> action, string what)
        {
            try
            {
                await action();
            }
            catch (PepperXException ex)
            {
                SdkSuites.Assert(ex.Message.Contains("command interface", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("Command", StringComparison.Ordinal),
                    what + ": refusal points to the command interface (" + ex.Message + ")");
                return;
            }
            throw new Exception("Assertion failed: " + what + ": the empty key was not refused");
        }

        private static T Deserialize<T>(string json)
        {
            return JsonSerializer.Deserialize<T>(json, _Json)!;
        }

        private static void AssertBytes(byte[] expected, byte[]? actual, string message)
        {
            if (actual == null || !actual.AsSpan().SequenceEqual(expected))
                throw new Exception("Assertion failed: " + message + " (expected " + PepperXKey.Quote(expected) + ", got " + (actual == null ? "null" : PepperXKey.Quote(actual)) + ")");
        }

        #endregion

        #region Private-Types

        private sealed class RecordingHandler : HttpMessageHandler
        {
            internal string LastPathAndQuery { get; private set; } = String.Empty;

            internal HttpMethod LastMethod { get; private set; } = HttpMethod.Get;

            internal string LastBody { get; private set; } = String.Empty;

            private HttpStatusCode _Status = HttpStatusCode.OK;
            private string _Body = String.Empty;
            private string _ContentType = "application/json";

            internal void Respond(HttpStatusCode status, string body, string contentType = "application/json")
            {
                _Status = status;
                _Body = body;
                _ContentType = contentType;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                LastPathAndQuery = request.RequestUri!.PathAndQuery;
                LastMethod = request.Method;
                LastBody = request.Content == null ? String.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                HttpResponseMessage response = new HttpResponseMessage(_Status);
                response.Content = new StringContent(_Body, Encoding.UTF8, _ContentType);
                return response;
            }
        }

        private sealed class TextOnlyClient : IPepperXCommandClient
        {
            internal string? LastKey { get; private set; } = null;

            public Task<CommandReply> ExecuteCommandAsync(string container, CommandRequest request, CancellationToken token = default)
            {
                throw new NotSupportedException();
            }

            public Task<TransactionResult> ExecuteTransactionAsync(string container, TransactionRequest request, CancellationToken token = default)
            {
                throw new NotSupportedException();
            }

            public Task<ValueReadResult?> ReadValueAsync(string container, string key, long? offset = null, long? count = null, CancellationToken token = default)
            {
                LastKey = key;
                return Task.FromResult<ValueReadResult?>(null);
            }

            public Task<ObjectWriteResponse> WriteValueAsync(string container, string key, ValueEnvelope value, WriteObjectRequest? options = null, CancellationToken token = default)
            {
                throw new NotSupportedException();
            }
        }

        #endregion
    }
}
