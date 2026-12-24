namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Events;
    using PepperX.Core.Helpers;
    using PepperX.Core.Services;
    using PepperX.Server.Api.Websockets;
    using Touchstone.Core;

    /// <summary>
    /// T-BIN-76 to T-BIN-90 (V020_PLAN.md Appendix A, M24-07 and M24-08): binary keys and the key conventions on the
    /// text protocols. JSON carries a key as <c>Key</c>, or as <c>Key</c> null plus <c>KeyBase64</c> when it is not
    /// valid UTF-8; requests name it in <c>Key</c> or <c>KeyBase64</c> (and, on REST, <c>?key=</c> as octets or
    /// <c>?keyBase64=</c>), every source given must agree, and S3 lists only the keys XML can carry. Binary keys are
    /// written and read back through the engine directly, so each case checks the bytes independently of the protocol
    /// under test.
    /// </summary>
    public static class BinaryKeyProtocolSuite
    {
        #region Public-Members

        /// <summary>
        /// Base suite identifier (the Memory target appends "Memory").
        /// </summary>
        public static string BaseId => _BaseId;

        #endregion

        #region Private-Members

        private static readonly string _BaseId = "BinaryKeyProtocols";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(10);

        // "bk/" then 0xFF, NUL, "z": not valid UTF-8, and its standard base64 differs from the URL-safe form.
        private static readonly byte[] _Key = new byte[] { 0x62, 0x6B, 0x2F, 0xFF, 0x01, 0x7A };

        // Bytes whose standard base64 has '+' and '/' (literal in a query string): "+/+/".
        private static readonly byte[] _PlusSlash = new byte[] { 0xFB, 0xFF, 0xBF };

        private static readonly string _EvictionName = "Memory top keys under memory pressure report a binary key as Key null plus KeyBase64, and its eviction notifies the exact bytes";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite for a target.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-BIN-76", "/command with KeyBase64 and ?keyBase64= writes and reads back the key bytes; \"KeyBase64\": \"\" is the empty key, refused at write (F15)", null, CommandKeyBase64Async));
            cases.Add(Case("T-BIN-77", "Disagreeing key sources and invalid base64 are 400 on REST, WebSocket, and MCP; agreeing sources are accepted", null, KeySourcesAsync));
            cases.Add(Case("T-BIN-78", "SCAN and KEYS replies holding binary keys come back with ReplyEncoding Base64", null, ScanReplyAsync));
            cases.Add(Case("T-BIN-79", "A transaction watching a KeyBase64 key commits when unchanged and aborts after another write", null, WatchAsync));
            cases.Add(Case("T-BIN-80", "REST object routes (write, read, head, metadata, expiry, delete) with ?keyBase64=, and Key null plus KeyBase64 in their results", null, ObjectRoutesAsync));
            cases.Add(Case("T-BIN-81", "REST ?key= is percent-decoded to octets: %FF addresses the byte 0xFF, UTF-8 escapes are text as before", null, OctetKeyAsync));
            cases.Add(Case("T-BIN-82", "Envelope read and write of a binary-keyed hash, and time series SourceKeyBase64 and DestinationKeyBase64", null, EnvelopeAsync));
            cases.Add(Case("T-BIN-83", "/objects, /objects/enumerate, /v1.0/objects/enumerate, and Memory top keys return Key null plus KeyBase64", null, ListingsAsync));
            cases.Add(Case("T-BIN-84", "WebSocket Command and object operations with KeyBase64", null, WebsocketAsync));
            cases.Add(Case("T-BIN-85", "A WebSocket subscription event for a binary key carries Key null plus KeyBase64", null, EventAsync));
            cases.Add(Case("T-BIN-86", "MCP pepperx_command, pepperx_transaction, and the object tools with keyBase64; \"key\": null passes the schemas", null, McpAsync));
            cases.Add(Case("T-BIN-87", "S3 ListObjects and ListObjectsV2 omit keys that are not text or hold XML-invalid characters, and stay valid XML", null, S3ListingAsync));
            cases.Add(Case("T-BIN-88", "S3 PutObject, CreateMultipartUpload, and CopyObject refuse a key containing NUL with 400 InvalidArgument", null, S3NulAsync));
            cases.Add(Case("T-BIN-89", "Parity rows P4, P9, and P13 with a binary key written over REST and read through the engine, and the reverse", null, ParityRowsAsync));
            cases.Add(Case("T-BIN-90", "/indexes/{name} reports PrefixesBase64 for a prefix that is not valid UTF-8", null, IndexPrefixesAsync));
            cases.Add(target == TestTargetEnum.Memory
                ? new TestCaseDescriptor(_BaseId, "T-BIN-75", "T-BIN-75: " + _EvictionName, EvictionAndTopKeysAsync)
                : new TestCaseDescriptor(_BaseId, "T-BIN-75", "T-BIN-75: " + _EvictionName, _ => Task.CompletedTask, skipReason: "Memory only"));

            return TestTarget.Retarget(new TestSuiteDescriptor(_BaseId, "Binary keys on the text protocols (T-BIN-75 to T-BIN-90)", cases), target);
        }

        #endregion

        #region Cases

        private static async Task CommandKeyBase64Async(string c, CancellationToken ct)
        {
            string path = "/v1.0/containers/" + c + "/command";
            Same("{\"Reply\":\"OK\"}", await PostAsync(path, "{\"KeyBase64\":\"" + B64(_Key) + "\",\"Command\":\"SET\",\"Arguments\":[\"v1\"]}", 200, ct), "SET through KeyBase64");
            Check.Equal("v1", await EngineTextAsync(c, ct, "GET", _Key), "the engine reads the value at the exact key bytes");
            Same("{\"Reply\":\"v1\"}", await PostAsync(path + "?keyBase64=" + UrlSafe(_Key), "{\"Command\":\"GET\"}", 200, ct), "GET through ?keyBase64= in the URL-safe alphabet without padding");
            Same("{\"Reply\":\"v1\"}", await PostAsync(path + "?keyBase64=" + Uri.EscapeDataString(B64(_Key)), "{\"Command\":\"GET\"}", 200, ct), "GET through ?keyBase64= percent-encoded");

            // A literal '+' in ?keyBase64= is base64, not a space.
            string plus = B64(_PlusSlash);
            Check.True(plus.Contains('+') && plus.Contains('/'), "the fixture has '+' and '/': " + plus);
            Same("{\"Reply\":\"OK\"}", await PostAsync(path + "?keyBase64=" + plus, "{\"Command\":\"SET\",\"Arguments\":[\"p\"]}", 200, ct), "SET through a literal + and / in ?keyBase64=");
            Check.Equal("p", await EngineTextAsync(c, ct, "GET", _PlusSlash), "the literal + stayed +");

            // "KeyBase64": "" and ?keyBase64= (empty) name the empty key on the command interface, which since 0.7.0 cannot be
            // written (F15) and reads as missing.
            string emptySet = (await PostAsync(path, "{\"KeyBase64\":\"\",\"Command\":\"SET\",\"Arguments\":[\"e\"]}", 400, ct)).GetRawText();
            // Durable answers with the command error, Memory with the InvalidKey error; both refuse.
            Check.True(emptySet.Contains("ERR invalid key ''", StringComparison.Ordinal) || emptySet.Contains("\"InvalidKey\"", StringComparison.Ordinal), "SET at the empty key through KeyBase64 \"\": " + emptySet);
            Same("{\"Reply\":null}", await PostAsync(path + "?keyBase64=", "{\"Command\":\"GET\"}", 200, ct), "an empty ?keyBase64= is the empty key");
            Same("{\"Reply\":null}", await PostAsync(path, "{\"Key\":\"\",\"KeyBase64\":\"\",\"Command\":\"GET\"}", 200, ct), "Key \"\" and KeyBase64 \"\" agree");
            Same("{\"Reply\":2}", await PostAsync(path, "{\"Command\":\"DBSIZE\"}", 200, ct), "two keys (the empty key was refused)");
        }

        private static async Task KeySourcesAsync(string c, CancellationToken ct)
        {
            string path = "/v1.0/containers/" + c + "/command";
            await PostAsync(path, "{\"Key\":\"same\",\"Command\":\"SET\",\"Arguments\":[\"s\"]}", 200, ct);

            Same("{\"Reply\":\"s\"}", await PostAsync(path, "{\"Key\":\"same\",\"KeyBase64\":\"" + B64("same") + "\",\"Command\":\"GET\"}", 200, ct), "Key and KeyBase64 naming the same bytes");
            Same("{\"Reply\":\"s\"}", await PostAsync(path + "?key=same&keyBase64=" + B64("same"), "{\"Key\":\"same\",\"Command\":\"GET\"}", 200, ct), "four sources naming the same bytes");
            BadRequest(await PostAsync(path, "{\"Key\":\"a\",\"KeyBase64\":\"" + B64("b") + "\",\"Command\":\"GET\"}", 400, ct), RequestKeys.DisagreeMessage, "Key and KeyBase64 differ");
            BadRequest(await PostAsync(path + "?key=a", "{\"KeyBase64\":\"" + B64("b") + "\",\"Command\":\"GET\"}", 400, ct), RequestKeys.DisagreeMessage, "?key= and KeyBase64 differ");
            BadRequest(await PostAsync(path + "?keyBase64=" + B64("a"), "{\"Key\":\"b\",\"Command\":\"GET\"}", 400, ct), RequestKeys.DisagreeMessage, "?keyBase64= and Key differ");
            BadRequest(await PostAsync(path + "?key=a&keyBase64=" + B64("b"), "{\"Command\":\"GET\"}", 400, ct), RequestKeys.DisagreeMessage, "?key= and ?keyBase64= differ");
            BadRequest(await PostAsync(path, "{\"KeyBase64\":\"not base64!\",\"Command\":\"GET\"}", 400, ct), "KeyBase64 is not valid base64", "invalid KeyBase64");
            BadRequest(await PostAsync(path + "?keyBase64=%21%21", "{\"Command\":\"GET\"}", 400, ct), "keyBase64 is not valid base64", "invalid ?keyBase64=");
            BadRequest(await PostAsync(path, "{\"KeyBase64\":\"" + B64("x") + "\",\"Command\":\"DBSIZE\"}", 400, ct), "takes no key", "a keyless command with KeyBase64");
            BadRequest(await PostAsync(path, "{\"Key\":\"\\udcff\",\"Command\":\"GET\"}", 400, ct), "Key", "a Key holding a lone surrogate is refused, so it can never alias the byte 0xFF");

            string tx = "/v1.0/containers/" + c + "/transaction";
            BadRequest(await PostAsync(tx, "{\"Watch\":[{\"Key\":\"a\",\"KeyBase64\":\"" + B64("b") + "\",\"Version\":0}],\"Commands\":[{\"Key\":\"a\",\"Command\":\"GET\"}]}", 400, ct), RequestKeys.DisagreeMessage, "a Watch entry with differing Key and KeyBase64");
            BadRequest(await PostAsync(tx, "{\"Commands\":[{\"Key\":\"a\",\"KeyBase64\":\"" + B64("b") + "\",\"Command\":\"GET\"}]}", 400, ct), RequestKeys.DisagreeMessage, "a transaction command with differing Key and KeyBase64");

            string o = "/v1.0/containers/" + c + "/object";
            BadRequest(await SendAsync(HttpMethod.Get, o + "?key=same&keyBase64=" + B64("other"), null, null, 400, ct), RequestKeys.DisagreeMessage, "object route: key and keyBase64 differ");
            Check.Equal("s", Encoding.UTF8.GetString((await SendRawAsync(HttpMethod.Get, o + "?key=same&keyBase64=" + B64("same"), null, null, ct)).Body), "object route: key and keyBase64 naming the same bytes");
            BadRequest(await SendAsync(HttpMethod.Get, o + "?keyBase64=%21%21%21", null, null, 400, ct), "keyBase64 is not valid base64", "object route: invalid keyBase64");
            BadRequest(await SendAsync(HttpMethod.Get, o + "?keyBase64=", null, null, 400, ct), ObjectWriteService.EmptyKeyMessage, "object route: an empty keyBase64 is the empty key, refused");
            BadRequest(await SendAsync(HttpMethod.Post, "/v1.0/containers/" + c + "/multipart-uploads?keyBase64=" + B64(_Key), null, null, 400, ct), "text keys only", "REST multipart refuses a key that is not text");

            using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
            {
                WsResponseEnvelope differ = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "1", Operation = "Command", Container = c, KeyBase64 = B64("a"), Body = new { Key = "b", Command = "GET" } }, ct);
                WsRefused(differ, RequestKeys.DisagreeMessage, "WebSocket: envelope KeyBase64 and body Key differ");
                WsResponseEnvelope agree = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "2", Operation = "Command", Container = c, KeyBase64 = B64("same"), Body = new { Key = "same", Command = "GET" } }, ct);
                Check.True(agree.Success, "WebSocket: agreeing sources run");
                Same("{\"Reply\":\"s\"}", CommandInterfaceSuite.Json(agree.Result), "WebSocket: agreeing sources read the key");
                WsResponseEnvelope invalid = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "3", Operation = "ObjectRead", Container = c, KeyBase64 = "@@" }, ct);
                WsRefused(invalid, "KeyBase64 is not valid base64", "WebSocket: invalid KeyBase64 on an object operation");
                WsResponseEnvelope both = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "4", Operation = "ObjectExists", Container = c, Key = "a", KeyBase64 = B64("b") }, ct);
                WsRefused(both, RequestKeys.DisagreeMessage, "WebSocket: Key and KeyBase64 differ on an object operation");
                WsResponseEnvelope empty = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "5", Operation = "ObjectExists", Container = c, KeyBase64 = "" }, ct);
                WsRefused(empty, ObjectWriteService.EmptyKeyMessage, "WebSocket: KeyBase64 \"\" on an object operation");
            }

            McpRefused(await McpProtocolSuite.CallToolAsync("pepperx_command", "{\"container\":\"" + c + "\",\"key\":\"a\",\"keyBase64\":\"" + B64("b") + "\",\"command\":\"GET\"}", ct), RequestKeys.DisagreeMessage, "MCP pepperx_command: key and keyBase64 differ");
            McpRefused(await McpProtocolSuite.CallToolAsync("pepperx_object_exists", "{\"container\":\"" + c + "\",\"keyBase64\":\"@@\"}", ct), "KeyBase64 is not valid base64", "MCP object tool: invalid keyBase64");
            McpRefused(await McpProtocolSuite.CallToolAsync("pepperx_object_exists", "{\"container\":\"" + c + "\",\"keyBase64\":\"\"}", ct), ObjectWriteService.EmptyKeyMessage, "MCP object tool: keyBase64 \"\"");
            McpRefused(await McpProtocolSuite.CallToolAsync("pepperx_object_exists", "{\"container\":\"" + c + "\"}", ct), "key or keyBase64 is required", "MCP object tool: no key");
        }

        private static async Task ScanReplyAsync(string c, CancellationToken ct)
        {
            byte[] second = new byte[] { 0x80, 0x81 };
            await EngineAsync(c, ct, "SET", _Key, "a");
            await EngineAsync(c, ct, "SET", second, "b");
            string path = "/v1.0/containers/" + c + "/command";
            JsonElement scan = await PostAsync(path, "{\"Command\":\"SCAN\",\"Arguments\":[\"0\",\"COUNT\",\"100\"]}", 200, ct);
            Check.Equal("Base64", scan.GetProperty("ReplyEncoding").GetString(), "SCAN reply is base64: " + scan.GetRawText());
            List<string> keys = scan.GetProperty("Reply")[1].EnumerateArray().Select(e => e.GetString()!).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Check.Equal(String.Join(",", new[] { B64(_Key), B64(second) }.OrderBy(x => x, StringComparer.Ordinal)), String.Join(",", keys), "SCAN names both keys' bytes");
            JsonElement all = await PostAsync(path, "{\"Command\":\"KEYS\",\"Arguments\":[\"*\"]}", 200, ct);
            Check.Equal("Base64", all.GetProperty("ReplyEncoding").GetString(), "KEYS reply is base64");
            Check.Equal(2, all.GetProperty("Reply").GetArrayLength(), "KEYS names both keys");
        }

        private static async Task WatchAsync(string c, CancellationToken ct)
        {
            await EngineAsync(c, ct, "SET", _Key, "v");
            string o = "/v1.0/containers/" + c + "/object?keyBase64=" + UrlSafe(_Key);
            RawReply head = await SendRawAsync(HttpMethod.Head, o, null, null, ct);
            Check.Equal(200, head.Status, "HEAD with ?keyBase64=");
            string version = head.Header("x-pepperx-version") ?? String.Empty;
            Check.True(Int64.TryParse(version, out long v) && v > 0, "a version: " + version);

            string tx = "/v1.0/containers/" + c + "/transaction";
            string body = "{\"Watch\":[{\"KeyBase64\":\"" + B64(_Key) + "\",\"Version\":" + version + "}],\"Commands\":[{\"KeyBase64\":\"" + B64(_Key) + "\",\"Command\":\"APPEND\",\"Arguments\":[\"x\"]}]}";
            Same("{\"Executed\":true,\"Replies\":[2]}", await PostAsync(tx, body, 200, ct), "unchanged: the transaction commits");
            Check.Equal("vx", await EngineTextAsync(c, ct, "GET", _Key), "APPEND ran at the key bytes");

            RawReply head2 = await SendRawAsync(HttpMethod.Head, o, null, null, ct);
            string current = head2.Header("x-pepperx-version") ?? String.Empty;
            await EngineAsync(c, ct, "SET", _Key, "other");
            string stale = "{\"Watch\":[{\"KeyBase64\":\"" + UrlSafe(_Key) + "\",\"Version\":" + current + "}],\"Commands\":[{\"KeyBase64\":\"" + B64(_Key) + "\",\"Command\":\"SET\",\"Arguments\":[\"lost\"]}]}";
            Same("{\"Executed\":false,\"Replies\":null}", await PostAsync(tx, stale, 200, ct), "changed by another write: the transaction aborts");
            Check.Equal("other", await EngineTextAsync(c, ct, "GET", _Key), "nothing ran");
        }

        private static async Task ObjectRoutesAsync(string c, CancellationToken ct)
        {
            string o = "/v1.0/containers/" + c + "/object";
            string q = "?keyBase64=" + Uri.EscapeDataString(B64(_Key));
            JsonElement put = await SendAsync(HttpMethod.Put, o + q, "hello", "text/plain", 201, ct);
            BinaryKeyJson(put, "PUT write result");
            Check.Equal("hello", await EngineTextAsync(c, ct, "GET", _Key), "the engine reads the written bytes at the key");

            RawReply get = await SendRawAsync(HttpMethod.Get, o + "?keyBase64=" + UrlSafe(_Key), null, null, ct);
            Check.Equal(200, get.Status, "GET with URL-safe ?keyBase64=");
            Check.Equal("hello", Encoding.UTF8.GetString(get.Body), "GET bytes");
            Check.Equal(200, (await SendRawAsync(HttpMethod.Head, o + q, null, null, ct)).Status, "HEAD");
            BinaryKeyJson(await SendAsync(HttpMethod.Get, o + "/metadata" + q, null, null, 200, ct), "metadata");
            BinaryKeyJson(await SendAsync(HttpMethod.Put, o + "/metadata" + q, "{\"Labels\":[\"bin\"]}", "application/json", 200, ct), "metadata update result");
            JsonElement expiry = await SendAsync(HttpMethod.Put, o + "/expiry" + q, "{\"TtlSeconds\":3600}", "application/json", 200, ct);
            BinaryKeyJson(expiry, "expiry result");
            Check.True(expiry.GetProperty("Applied").GetBoolean(), "expiry applied");
            BinaryKeyJson(await SendAsync(HttpMethod.Post, o + q, "{\"DataBase64\":\"aGk=\",\"ContentType\":\"text/plain\"}", "application/json", 201, ct), "POST write result");
            Check.Equal("hi", await EngineTextAsync(c, ct, "GET", _Key), "POST replaced the bytes");
            Check.Equal(204, (await SendRawAsync(HttpMethod.Delete, o + q, null, null, ct)).Status, "DELETE");
            Check.Equal(404, (await SendRawAsync(HttpMethod.Get, o + q, null, null, ct)).Status, "gone");
            Check.Equal(0L, (await DataTypeApi.EngineAsync(c, ct, "EXISTS", _Key)).Integer, "the engine agrees");
        }

        private static async Task OctetKeyAsync(string c, CancellationToken ct)
        {
            byte[] ff = new byte[] { 0x6F, 0x2F, 0xFF };
            await EngineAsync(c, ct, "SET", ff, "byte ff");
            await EngineAsync(c, ct, "SET", Encoding.UTF8.GetBytes("o/\uFFFD"), "replacement character");
            string o = "/v1.0/containers/" + c + "/object";
            Check.Equal("byte ff", Encoding.UTF8.GetString((await SendRawAsync(HttpMethod.Get, o + "?key=o%2F%FF", null, null, ct)).Body), "?key=o%2F%FF addresses o/ then the byte 0xFF");
            Check.Equal("replacement character", Encoding.UTF8.GetString((await SendRawAsync(HttpMethod.Get, o + "?key=o%2F%EF%BF%BD", null, null, ct)).Body), "?key=o%2F%EF%BF%BD is U+FFFD, a different key");

            await SendAsync(HttpMethod.Put, o + "?key=caf%C3%A9", "accent", "text/plain", 201, ct);
            Check.Equal("accent", await EngineTextAsync(c, ct, "GET", Encoding.UTF8.GetBytes("caf\u00e9")), "UTF-8 escapes are text as before");
            await SendAsync(HttpMethod.Put, o + "?key=a+b", "space", "text/plain", 201, ct);
            Check.Equal("space", await EngineTextAsync(c, ct, "GET", Encoding.ASCII.GetBytes("a b")), "+ in ?key= is a space, as before");
            await SendAsync(HttpMethod.Put, o + "?key=a%2Bb", "plus", "text/plain", 201, ct);
            Check.Equal("plus", await EngineTextAsync(c, ct, "GET", Encoding.ASCII.GetBytes("a+b")), "%2B in ?key= is +");

            JsonElement meta = await SendAsync(HttpMethod.Get, o + "/metadata?key=o%2F%FF", null, null, 200, ct);
            Check.Equal(JsonValueKind.Null, meta.GetProperty("Key").ValueKind, "metadata Key is null for the byte 0xFF");
            Check.Equal(B64(ff), meta.GetProperty("KeyBase64").GetString(), "metadata KeyBase64");
        }

        private static async Task EnvelopeAsync(string c, CancellationToken ct)
        {
            await EngineAsync(c, ct, "HSET", _Key, "f", "v");
            string o = "/v1.0/containers/" + c + "/object?keyBase64=" + UrlSafe(_Key);
            RawReply read = await SendRawAsync(HttpMethod.Get, o, null, null, ct);
            Check.Equal(200, read.Status, "envelope read");
            Check.Equal(DataTypeApi.EnvelopeType, read.ContentType, "envelope content type");
            JsonElement envelope = DataTypeApi.Parse(Encoding.UTF8.GetString(read.Body));
            Check.Equal("Hash", envelope.GetProperty("Type").GetString(), "Hash envelope");
            Same("{\"f\":\"v\"}", envelope.GetProperty("Value"), "envelope members");

            byte[] other = new byte[] { 0x68, 0xFE };
            await SendAsync(HttpMethod.Put, "/v1.0/containers/" + c + "/object?keyBase64=" + UrlSafe(other), "{\"Type\":\"Hash\",\"Value\":{\"g\":\"w\"}}", DataTypeApi.EnvelopeType, 201, ct);
            Check.Equal("w", await EngineTextAsync(c, ct, "HGET", other, "g"), "envelope write at a binary key");

            // Time series: a rule from one binary key to another.
            byte[] source = new byte[] { 0x74, 0x73, 0xFF, 0x01 };
            byte[] destination = new byte[] { 0x74, 0x73, 0xFF, 0x02 };
            await EngineAsync(c, ct, "TS.CREATE", source);
            await EngineAsync(c, ct, "TS.CREATE", destination);
            await EngineAsync(c, ct, "TS.CREATERULE", source, destination, "AGGREGATION", "avg", "1000");
            JsonElement src = DataTypeApi.Parse(Encoding.UTF8.GetString((await SendRawAsync(HttpMethod.Get, "/v1.0/containers/" + c + "/object?keyBase64=" + UrlSafe(source), null, null, ct)).Body));
            JsonElement rule = src.GetProperty("Rules")[0];
            Check.Equal(JsonValueKind.Null, rule.GetProperty("DestinationKey").ValueKind, "DestinationKey is null: " + rule.GetRawText());
            Check.Equal(B64(destination), rule.GetProperty("DestinationKeyBase64").GetString(), "DestinationKeyBase64");
            Check.Equal(JsonValueKind.Null, src.GetProperty("SourceKey").ValueKind, "no source");
            Check.False(src.TryGetProperty("SourceKeyBase64", out _), "no SourceKeyBase64 without a source");
            JsonElement dst = DataTypeApi.Parse(Encoding.UTF8.GetString((await SendRawAsync(HttpMethod.Get, "/v1.0/containers/" + c + "/object?keyBase64=" + UrlSafe(destination), null, null, ct)).Body));
            Check.Equal(JsonValueKind.Null, dst.GetProperty("SourceKey").ValueKind, "SourceKey is null: " + dst.GetRawText());
            Check.Equal(B64(source), dst.GetProperty("SourceKeyBase64").GetString(), "SourceKeyBase64");

            // Writes accept the base64 forms (and ignore the source, as for SourceKey); invalid base64 is refused.
            string ts = "{\"Type\":\"TimeSeries\",\"Retention\":0,\"Labels\":{},\"SourceKey\":null,\"SourceKeyBase64\":\"" + B64(source) + "\",\"Rules\":[],\"Value\":[[1,2]]}";
            await SendAsync(HttpMethod.Put, "/v1.0/containers/" + c + "/object?key=ts-copy", ts, DataTypeApi.EnvelopeType, 201, ct);
            JsonElement bad = await SendAsync(HttpMethod.Put, "/v1.0/containers/" + c + "/object?key=ts-bad", "{\"Type\":\"TimeSeries\",\"Rules\":[{\"DestinationKeyBase64\":\"@@\",\"Aggregation\":\"AVG\",\"BucketDuration\":1000}],\"Value\":[]}", DataTypeApi.EnvelopeType, 400, ct);
            Check.Equal("InvalidValueEnvelope", DataTypeApi.ErrorOf(bad), "invalid DestinationKeyBase64: " + bad.GetRawText());
            JsonElement differ = await SendAsync(HttpMethod.Put, "/v1.0/containers/" + c + "/object?key=ts-bad", "{\"Type\":\"TimeSeries\",\"SourceKey\":\"a\",\"SourceKeyBase64\":\"" + B64("b") + "\",\"Value\":[]}", DataTypeApi.EnvelopeType, 400, ct);
            Check.Equal("InvalidValueEnvelope", DataTypeApi.ErrorOf(differ), "differing SourceKey and SourceKeyBase64: " + differ.GetRawText());
        }

        private static async Task ListingsAsync(string c, CancellationToken ct)
        {
            await EngineAsync(c, ct, "SET", _Key, "b");
            await EngineAsync(c, ct, "SET", "plain", "p");

            JsonElement list = await SendAsync(HttpMethod.Get, "/v1.0/containers/" + c + "/objects?maxResults=100", null, null, 200, ct);
            CheckListing(list, "/objects");
            CheckListing(await SendAsync(HttpMethod.Post, "/v1.0/containers/" + c + "/objects/enumerate", "{}", "application/json", 200, ct), "/objects/enumerate");
            CheckListing(await SendAsync(HttpMethod.Post, "/v1.0/objects/enumerate", "{\"Containers\":[\"" + c + "\"]}", "application/json", 200, ct), "/v1.0/objects/enumerate");

            if (TestTarget.Current == TestTargetEnum.Memory)
            {
                JsonElement top = await SendAsync(HttpMethod.Get, "/v1.0/admin/memory/top-keys?count=100&container=" + c, null, null, 200, ct);
                JsonElement entry = top.GetProperty("Keys").EnumerateArray().First(k => k.TryGetProperty("KeyBase64", out JsonElement b) && b.GetString() == B64(_Key));
                Check.Equal(JsonValueKind.Null, entry.GetProperty("Key").ValueKind, "top keys: Key null for the binary key: " + entry.GetRawText());
                Check.True(top.GetProperty("Keys").EnumerateArray().Any(k => k.GetProperty("Key").ValueKind == JsonValueKind.String && k.GetProperty("Key").GetString() == "plain" && !k.TryGetProperty("KeyBase64", out _)), "top keys: a text key has no KeyBase64");
            }
        }

        private static async Task WebsocketAsync(string c, CancellationToken ct)
        {
            using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
            {
                WsResponseEnvelope set = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "1", Operation = "Command", Container = c, KeyBase64 = B64(_Key), Body = new { Command = "SET", Arguments = new object[] { "w" } } }, ct);
                Check.True(set.Success, "Command with the envelope KeyBase64");
                Check.Equal("w", await EngineTextAsync(c, ct, "GET", _Key), "the engine reads it at the key bytes");
                WsResponseEnvelope get = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "2", Operation = "Command", Container = c, Body = new { KeyBase64 = UrlSafe(_Key), Command = "GET" } }, ct);
                Same("{\"Reply\":\"w\"}", CommandInterfaceSuite.Json(get.Result), "Command with Body.KeyBase64");

                byte[] obj = new byte[] { 0x77, 0x73, 0xC3 };
                WsResponseEnvelope write = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "3", Operation = "ObjectWrite", Container = c, KeyBase64 = B64(obj), Body = new { DataBase64 = "aGVsbG8=", ContentType = "text/plain" } }, ct);
                Check.True(write.Success, "ObjectWrite with KeyBase64: " + CommandInterfaceSuite.Json(write.Error));
                BinaryKeyJson(Element(write.Result), "ObjectWrite result", obj);
                WsResponseEnvelope read = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "4", Operation = "ObjectRead", Container = c, KeyBase64 = B64(obj) }, ct);
                Check.True(read.Success, "ObjectRead");
                Check.Equal("aGVsbG8=", read.DataBase64, "ObjectRead bytes");
                BinaryKeyJson(Element(read.Result), "ObjectRead result", obj);
                WsResponseEnvelope meta = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "5", Operation = "ObjectReadMetadata", Container = c, KeyBase64 = B64(obj) }, ct);
                BinaryKeyJson(Element(meta.Result), "ObjectReadMetadata result", obj);
                WsResponseEnvelope exists = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "6", Operation = "ObjectExists", Container = c, KeyBase64 = B64(obj) }, ct);
                Same("{\"Exists\":true}", CommandInterfaceSuite.Json(exists.Result), "ObjectExists");
                WsResponseEnvelope expiry = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "7", Operation = "ObjectUpdateExpiry", Container = c, KeyBase64 = B64(obj), Body = new { TtlSeconds = 3600 } }, ct);
                BinaryKeyJson(Element(expiry.Result), "ObjectUpdateExpiry result", obj);

                byte[] hashKey = Concat(_Key, Encoding.ASCII.GetBytes("h"));
                await EngineAsync(c, ct, "HSET", hashKey, "f", "v");
                WsResponseEnvelope envelope = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "8", Operation = "ObjectRead", Container = c, KeyBase64 = B64(hashKey) }, ct);
                JsonElement value = Element(envelope.Result);
                BinaryKeyJson(value, "structured ObjectRead result", hashKey);
                Same("{\"f\":\"v\"}", value.GetProperty("Value").GetProperty("Value"), "structured members");

                WsResponseEnvelope delete = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "9", Operation = "ObjectDelete", Container = c, KeyBase64 = B64(obj) }, ct);
                Check.True(delete.Success, "ObjectDelete");
                Check.Equal(0L, (await DataTypeApi.EngineAsync(c, ct, "EXISTS", obj)).Integer, "deleted at the key bytes");
            }
        }

        private static async Task EvictionAndTopKeysAsync(CancellationToken ct)
        {
            // A 16 MiB Memory node with allkeys-lru: the binary key holds the largest value, so it heads the top keys,
            // and it is the least recently used when text keys fill the node.
            await using (RestTestServer server = await MemoryRespServer.StartAsync(16L * 1024 * 1024, "allkeys-lru", ct).ConfigureAwait(false))
            await using (KeyspaceProbe p = await KeyspaceProbe.StartAsync(server.RespPort, 13, "KEe", ct).ConfigureAwait(false))
            {
                byte[] big = new byte[2 * 1024 * 1024];
                Array.Fill(big, (byte)'b');
                Check.Equal("+OK\r\n", await p.Commands.CommandAsync(new byte[][] { Encoding.ASCII.GetBytes("SET"), _Key, big }).ConfigureAwait(false), "SET of the binary key");
                Check.Equal("+OK\r\n", await p.Commands.CommandAsync("SET", "small", "v").ConfigureAwait(false), "SET of a text key");

                using (HttpResponseMessage response = await server.Client.GetAsync("/v1.0/admin/memory/top-keys?count=5", ct).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)response.StatusCode, "top keys: " + body);
                    using (JsonDocument doc = JsonDocument.Parse(body))
                    {
                        JsonElement keys = doc.RootElement.GetProperty("Keys");
                        Check.True(keys.GetArrayLength() >= 2, "both keys listed: " + body);
                        JsonElement first = keys[0];
                        Check.Equal(JsonValueKind.Null, first.GetProperty("Key").ValueKind, "the binary key's Key is null: " + body);
                        Check.Equal(B64(_Key), first.GetProperty("KeyBase64").GetString(), "the binary key's KeyBase64: " + body);
                        Check.True(first.GetProperty("AccountedBytes").GetInt64() >= big.Length, "the binary key is the largest: " + body);
                        bool text = false;
                        foreach (JsonElement k in keys.EnumerateArray())
                        {
                            if (k.GetProperty("Key").ValueKind == JsonValueKind.String && k.GetProperty("Key").GetString() == "small") text = true;
                        }
                        Check.True(text, "the text key keeps Key: " + body);
                    }
                }

                // The probe decodes channels as UTF-8, so the exact bytes are read from raw frames: the keyevent message
                // and the keyspace channel name both hold the key's bulk string.
                using (RespPushClient raw = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await raw.CommandAsync("SUBSCRIBE", "__keyevent@13__:evicted").ConfigureAwait(false);
                    await raw.CommandAsync(new byte[][] { Encoding.ASCII.GetBytes("SUBSCRIBE"), Concat(Encoding.ASCII.GetBytes("__keyspace@13__:"), _Key) }).ConfigureAwait(false);
                    string mb = new string('x', 1024 * 1024);
                    for (int i = 0; i < 30; i++) await p.Commands.CommandAsync("SET", "k" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), mb).ConfigureAwait(false);

                    string bulk = "$" + _Key.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\r\n" + Encoding.Latin1.GetString(_Key) + "\r\n";
                    string channel = "$" + (16 + _Key.Length).ToString(System.Globalization.CultureInfo.InvariantCulture) + "\r\n__keyspace@13__:" + Encoding.Latin1.GetString(_Key) + "\r\n";
                    bool keyevent = false;
                    bool keyspace = false;
                    List<string> frames = new List<string>();
                    DateTime until = DateTime.UtcNow.AddSeconds(30);
                    while ((!keyevent || !keyspace) && DateTime.UtcNow < until)
                    {
                        string frame = await raw.ReadAsync(until - DateTime.UtcNow, ct).ConfigureAwait(false);
                        if (frame == RespPushClient.Nothing || frame == RespPushClient.Closed) break;
                        frames.Add(frame);
                        if (frame.Contains("__keyevent@13__:evicted\r\n" + bulk, StringComparison.Ordinal)) keyevent = true;
                        if (frame.Contains(channel + "$7\r\nevicted\r\n", StringComparison.Ordinal)) keyspace = true;
                    }

                    Check.True(keyevent, "the evicted keyevent message carries the exact key bytes: " + frames.Count + " frames");
                    Check.True(keyspace, "the keyspace channel carries the exact key bytes: " + frames.Count + " frames");
                }

                Check.Equal(":0\r\n", await p.Commands.CommandAsync(new byte[][] { Encoding.ASCII.GetBytes("EXISTS"), _Key }).ConfigureAwait(false), "the binary key was evicted");
                Check.True(MemoryRespServer.Store(server).Statistics.EvictedKeys >= 1, "evictions counted");
            }
        }

        private static async Task EventAsync(string c, CancellationToken ct)
        {
            using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
            {
                await SendTextAsync(ws, "{\"RequestId\":\"sub\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"" + c + "\"]}}", ct);
                using (JsonDocument doc = JsonDocument.Parse(await ReceiveTextAsync(ws, ct)))
                {
                    Check.True(doc.RootElement.GetProperty("Success").GetBoolean(), "subscribed: " + doc.RootElement.GetRawText());
                }
                await PostAsync("/v1.0/containers/" + c + "/command", "{\"KeyBase64\":\"" + B64(_Key) + "\",\"Command\":\"HSET\",\"Arguments\":[\"f\",\"v\"]}", 200, ct);
                JsonElement evt = await NextEventAsync(ws, ct);
                Check.True(evt.TryGetProperty("Key", out JsonElement key), "the event carries Key: " + evt.GetRawText());
                Check.Equal(JsonValueKind.Null, key.ValueKind, "Key is null: " + evt.GetRawText());
                Check.Equal(B64(_Key), evt.GetProperty("KeyBase64").GetString(), "KeyBase64");
            }
        }

        private static async Task McpAsync(string c, CancellationToken ct)
        {
            string k = B64(_Key);
            Same("{\"Reply\":\"OK\"}", CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_command", "{\"container\":\"" + c + "\",\"key\":null,\"keyBase64\":\"" + k + "\",\"command\":\"SET\",\"arguments\":[\"m\"]}", ct)), "pepperx_command with keyBase64 and key null");
            Check.Equal("m", await EngineTextAsync(c, ct, "GET", _Key), "the engine reads it at the key bytes");
            Same("{\"Reply\":1}", CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_command", "{\"container\":\"" + c + "\",\"key\":null,\"command\":\"DBSIZE\"}", ct)), "key null is keyless");
            JsonElement tx = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_transaction", "{\"container\":\"" + c + "\",\"watch\":[{\"keyBase64\":\"" + k + "\",\"version\":0}],\"commands\":[{\"keyBase64\":\"" + k + "\",\"command\":\"GET\"}]}", ct));
            Same("{\"Executed\":false,\"Replies\":null}", tx, "a watch item with keyBase64 (version 0 is stale for an existing key)");
            JsonElement tx2 = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_transaction", "{\"container\":\"" + c + "\",\"commands\":[{\"key\":null,\"keyBase64\":\"" + k + "\",\"command\":\"APPEND\",\"arguments\":[\"n\"]}]}", ct));
            Same("{\"Executed\":true,\"Replies\":[2]}", tx2, "a command item with keyBase64");

            byte[] obj = new byte[] { 0x6D, 0x63, 0xFF };
            string ob = B64(obj);
            BinaryKeyJson(CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_write", "{\"container\":\"" + c + "\",\"key\":null,\"keyBase64\":\"" + ob + "\",\"dataBase64\":\"aGk=\"}", ct)), "pepperx_object_write result", obj);
            JsonElement read = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_read", "{\"container\":\"" + c + "\",\"keyBase64\":\"" + ob + "\"}", ct));
            BinaryKeyJson(read, "pepperx_object_read result", obj);
            Check.Equal("aGk=", read.GetProperty("DataBase64").GetString(), "read bytes");
            BinaryKeyJson(CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_read_metadata", "{\"container\":\"" + c + "\",\"keyBase64\":\"" + ob + "\"}", ct)), "pepperx_object_read_metadata result", obj);
            BinaryKeyJson(CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_set_expiry", "{\"container\":\"" + c + "\",\"keyBase64\":\"" + ob + "\",\"ttlSeconds\":3600}", ct)), "pepperx_object_set_expiry result", obj);
            Same("{\"Exists\":true}", CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_exists", "{\"container\":\"" + c + "\",\"keyBase64\":\"" + ob + "\"}", ct)), "pepperx_object_exists");
            JsonElement deleted = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_object_delete", "{\"container\":\"" + c + "\",\"keyBase64\":\"" + ob + "\"}", ct));
            Check.True(deleted.GetProperty("Deleted").GetBoolean(), "pepperx_object_delete: Deleted");
            Check.False(deleted.GetProperty("DeleteMarkerCreated").GetBoolean(), "pepperx_object_delete: no marker in an unversioned container");
            Check.Equal(0L, (await DataTypeApi.EngineAsync(c, ct, "EXISTS", obj)).Integer, "deleted at the key bytes");
        }

        private static async Task S3ListingAsync(string c, CancellationToken ct)
        {
            // Text keys S3 can carry (tab is a character XML 1.0 allows), and keys it cannot: not UTF-8, NUL, other
            // C0 controls, U+FFFE and U+FFFF, and "". The SDK's XML reader refuses a listing holding any of them.
            string[] visible = new string[] { "a/plain", "b/tab\there", "c/caf\u00e9", "d/emoji\U0001F600" };
            foreach (string key in visible) await EngineAsync(c, ct, "SET", Encoding.UTF8.GetBytes(key), "v");
            byte[][] hidden = new byte[][]
            {
                _Key,
                new byte[] { 0x62, 0x2F, 0x01 },
                new byte[] { 0x62, 0x2F, 0x1F },
                new byte[] { 0x62, 0x2F, 0x0B },
                new byte[] { 0x62, 0x2F, 0xEF, 0xBF, 0xBE },
                new byte[] { 0x62, 0x2F, 0xEF, 0xBF, 0xBF }
            };
            foreach (byte[] key in hidden) await EngineAsync(c, ct, "SET", key, "h");

            string expected = String.Join("|", visible.OrderBy(x => x, StringComparer.Ordinal));
            using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
            {
                ListObjectsV2Response v2 = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = c }, ct);
                Check.Equal(expected, String.Join("|", v2.S3Objects.Select(x => x.Key)), "ListObjectsV2 lists only the keys XML can carry");
                ListObjectsResponse v1 = await s3.ListObjectsAsync(new ListObjectsRequest { BucketName = c }, ct);
                Check.Equal(expected, String.Join("|", v1.S3Objects.Select(x => x.Key)), "ListObjects lists only the keys XML can carry");

                // Paging still reaches every listable key when omitted keys fall inside a page.
                List<string> paged = new List<string>();
                string? token = null;
                do
                {
                    ListObjectsV2Response page = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = c, MaxKeys = 2, ContinuationToken = token }, ct);
                    paged.AddRange(page.S3Objects.Select(x => x.Key));
                    token = page.IsTruncated == true ? page.NextContinuationToken : null;
                }
                while (token != null);
                Check.Equal(expected, String.Join("|", paged), "paged ListObjectsV2");

                ListObjectsV2Response prefixed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = c, Prefix = "b/" }, ct);
                Check.Equal("b/tab\there", String.Join("|", prefixed.S3Objects.Select(x => x.Key)), "a prefix whose other keys are all omitted");
                ListObjectsV2Response delimited = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = c, Delimiter = "/" }, ct);
                Check.True(delimited.CommonPrefixes.Contains("a/") && delimited.CommonPrefixes.Contains("b/"), "common prefixes: " + String.Join(",", delimited.CommonPrefixes));
            }

        }

        private static async Task S3NulAsync(string c, CancellationToken ct)
        {
            using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
            {
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = c, Key = "source", ContentBody = "s" }, ct);
                AmazonS3Exception put = await ThrowsS3Async(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = c, Key = "nul\0key", ContentBody = "v" }, ct));
                Check.Equal(400, (int)put.StatusCode, "PutObject with NUL: " + put.Message);
                Check.Equal("InvalidArgument", put.ErrorCode, "PutObject error code");
                AmazonS3Exception multipart = await ThrowsS3Async(() => s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = c, Key = "nul\0mp" }, ct));
                Check.Equal(400, (int)multipart.StatusCode, "CreateMultipartUpload with NUL");
                Check.Equal("InvalidArgument", multipart.ErrorCode, "CreateMultipartUpload error code");
                AmazonS3Exception copy = await ThrowsS3Async(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = c, SourceKey = "source", DestinationBucket = c, DestinationKey = "nul\0copy" }, ct));
                Check.Equal(400, (int)copy.StatusCode, "CopyObject to a NUL key");
                Check.Equal("InvalidArgument", copy.ErrorCode, "CopyObject error code");
                ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = c }, ct);
                Check.Equal("source", String.Join("|", list.S3Objects.Select(x => x.Key)), "nothing was written");
            }
        }

        private static async Task ParityRowsAsync(string c, CancellationToken ct)
        {
            // P9: the MD5 of a string written through the engine equals what a REST read reports, and the reverse.
            byte[] value = Encoding.UTF8.GetBytes("parity value");
            await EngineAsync(c, ct, "SET", _Key, value);
            RawReply read = await SendRawAsync(HttpMethod.Get, "/v1.0/containers/" + c + "/object?keyBase64=" + UrlSafe(_Key), null, null, ct);
            Check.Equal(Md5Hex(value), read.Header("x-pepperx-md5"), "P9: x-pepperx-md5 of an engine write read over REST");
            byte[] other = new byte[] { 0x70, 0x39, 0xFF };
            JsonElement written = await SendAsync(HttpMethod.Put, "/v1.0/containers/" + c + "/object?keyBase64=" + UrlSafe(other), "rest bytes", "text/plain", 201, ct);
            Check.Equal(Md5Hex(Encoding.UTF8.GetBytes("rest bytes")), written.GetProperty("Md5").GetString(), "P9: the REST write's Md5");
            Check.Equal("rest bytes", await EngineTextAsync(c, ct, "GET", other), "P9: the engine reads the REST write at the key bytes");

            // P13: a structured value written as JSON over REST reads back identically through the engine, and the reverse.
            byte[] hash = new byte[] { 0x70, 0x31, 0x33, 0x80 };
            await SendAsync(HttpMethod.Put, "/v1.0/containers/" + c + "/object?keyBase64=" + UrlSafe(hash), "{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\",\"b\":\"2\"}}", DataTypeApi.EnvelopeType, 201, ct);
            Check.Equal("1", await EngineTextAsync(c, ct, "HGET", hash, "a"), "P13: REST to engine, field a");
            Check.Equal("2", await EngineTextAsync(c, ct, "HGET", hash, "b"), "P13: REST to engine, field b");
            await EngineAsync(c, ct, "HSET", hash, "c", "3");
            JsonElement envelope = DataTypeApi.Parse(Encoding.UTF8.GetString((await SendRawAsync(HttpMethod.Get, "/v1.0/containers/" + c + "/object?keyBase64=" + UrlSafe(hash), null, null, ct)).Body));
            Same("{\"a\":\"1\",\"b\":\"2\",\"c\":\"3\"}", envelope.GetProperty("Value"), "P13: engine to REST");

            // P4: object events name the binary key (P9 left a string there; the event case writes a hash).
            await EngineAsync(c, ct, "DEL", _Key);
            await EventAsync(c, ct);
        }

        private static async Task IndexPrefixesAsync(string c, CancellationToken ct)
        {
            string name = "idxbin" + Guid.NewGuid().ToString("N").Substring(0, 8);
            byte[] high = new byte[] { 0x70, 0xFF, 0x3A };
            JsonElement create = await PostAsync("/v1.0/containers/" + c + "/command", "{\"Command\":\"FT.CREATE\",\"ArgumentEncoding\":\"Base64\",\"Arguments\":[\"" + B64(name) + "\",\"" + B64("ON") + "\",\"" + B64("HASH") + "\",\"" + B64("PREFIX") + "\",\"" + B64("2") + "\",\"" + B64(high) + "\",\"" + B64("text:") + "\",\"" + B64("SCHEMA") + "\",\"" + B64("f") + "\",\"" + B64("TEXT") + "\"]}", 200, ct);
            Same("{\"Reply\":\"OK\"}", create, "FT.CREATE with a binary prefix");
            JsonElement info = await SendAsync(HttpMethod.Get, "/v1.0/containers/" + c + "/indexes/" + name, null, null, 200, ct);
            JsonElement prefixes = info.GetProperty("index_definition").GetProperty("prefixes");
            Check.Equal(2, prefixes.GetArrayLength(), "two prefixes: " + info.GetRawText());
            Check.Equal(JsonValueKind.Null, prefixes[0].ValueKind, "the binary prefix is null");
            Check.Equal("text:", prefixes[1].GetString(), "the text prefix as is");
            JsonElement base64 = info.GetProperty("PrefixesBase64");
            Check.Equal(B64(high), base64[0].GetString(), "PrefixesBase64[0]");
            Check.Equal(JsonValueKind.Null, base64[1].ValueKind, "PrefixesBase64[1] is null for the text prefix");

            string textName = name + "t";
            await PostAsync("/v1.0/containers/" + c + "/command", "{\"Command\":\"FT.CREATE\",\"Arguments\":[\"" + textName + "\",\"ON\",\"HASH\",\"PREFIX\",\"1\",\"plain:\",\"SCHEMA\",\"f\",\"TEXT\"]}", 200, ct);
            JsonElement textInfo = await SendAsync(HttpMethod.Get, "/v1.0/containers/" + c + "/indexes/" + textName, null, null, 200, ct);
            Check.False(textInfo.TryGetProperty("PrefixesBase64", out _), "no PrefixesBase64 when every prefix is text");
        }

        #endregion

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, string? skipReason, Func<string, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_BaseId, id, id + ": " + name, async ct =>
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
            }, skipReason: skipReason);
        }

        private static string B64(byte[] bytes)
        {
            return Convert.ToBase64String(bytes);
        }

        private static string B64(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        }

        private static string UrlSafe(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] result = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, result, 0, a.Length);
            Buffer.BlockCopy(b, 0, result, a.Length, b.Length);
            return result;
        }

        private static string Md5Hex(byte[] bytes)
        {
            return Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
        }

        private static Task EngineAsync(string container, CancellationToken ct, params object[] args)
        {
            return DataTypeApi.EngineAsync(container, ct, args);
        }

        private static async Task<string?> EngineTextAsync(string container, CancellationToken ct, params object[] args)
        {
            CommandReply reply = await DataTypeApi.EngineAsync(container, ct, args);
            return reply.Bytes == null ? null : Encoding.UTF8.GetString(reply.Bytes);
        }

        private static void Same(string expected, JsonElement actual, string what)
        {
            Check.Equal(expected, actual.GetRawText(), what);
        }

        private static void Same(string expected, string actual, string what)
        {
            Check.Equal(expected, actual, what);
        }

        private static JsonElement Element(object? result)
        {
            if (result is JsonElement e) return e;
            return DataTypeApi.Parse(JsonSerializer.Serialize(result));
        }

        private static void BinaryKeyJson(JsonElement body, string what)
        {
            BinaryKeyJson(body, what, _Key);
        }

        private static void BinaryKeyJson(JsonElement body, string what, byte[] key)
        {
            Check.True(body.TryGetProperty("Key", out JsonElement k), what + ": Key is present: " + body.GetRawText());
            Check.Equal(JsonValueKind.Null, k.ValueKind, what + ": Key is an explicit null: " + body.GetRawText());
            Check.True(body.TryGetProperty("KeyBase64", out JsonElement b), what + ": KeyBase64 is present: " + body.GetRawText());
            Check.Equal(B64(key), b.GetString(), what + ": KeyBase64 holds the key bytes");
        }

        private static void CheckListing(JsonElement listing, string what)
        {
            List<JsonElement> objects = listing.GetProperty("Objects").EnumerateArray().ToList();
            // The empty key cannot be written since 0.7.0 (F15), so two keys.
            Check.Equal(2, objects.Count, what + ": two keys: " + listing.GetRawText());
            JsonElement binary = objects.First(o => o.TryGetProperty("KeyBase64", out JsonElement b) && b.GetString() == B64(_Key));
            Check.Equal(JsonValueKind.Null, binary.GetProperty("Key").ValueKind, what + ": the binary key has Key null");
            JsonElement plain = objects.First(o => o.GetProperty("Key").ValueKind == JsonValueKind.String && o.GetProperty("Key").GetString() == "plain");
            Check.False(plain.TryGetProperty("KeyBase64", out _), what + ": a text key has no KeyBase64");
        }

        private static void BadRequest(JsonElement body, string messagePart, string what)
        {
            Check.Equal("BadRequest", DataTypeApi.ErrorOf(body), what + ": " + body.GetRawText());
            Check.True(DataTypeApi.MessageOf(body).Contains(messagePart, StringComparison.Ordinal), what + ": message names the problem: " + body.GetRawText());
            NoDotNetText(body.GetRawText());
        }

        private static void WsRefused(WsResponseEnvelope response, string messagePart, string what)
        {
            Check.False(response.Success, what + ": refused");
            Check.Equal(400, response.StatusCode, what + ": 400");
            string message = response.Error?.Message ?? String.Empty;
            Check.True(message.Contains(messagePart, StringComparison.Ordinal), what + ": message: " + message);
            NoDotNetText(message);
        }

        private static void McpRefused(string raw, string messagePart, string what)
        {
            Check.True(raw.Contains("\"isError\":true", StringComparison.Ordinal) || raw.Contains("\"error\":{", StringComparison.Ordinal), what + ": refused: " + raw);
            Check.True(raw.Contains(messagePart, StringComparison.Ordinal), what + ": message: " + raw);
            NoDotNetText(raw);
        }

        private static void NoDotNetText(string text)
        {
            Check.False(text.Contains("Value cannot be null", StringComparison.Ordinal), "no .NET null text: " + text);
            Check.False(text.Contains("(Parameter '", StringComparison.Ordinal), "no .NET parameter text: " + text);
        }

        private static async Task<AmazonS3Exception> ThrowsS3Async(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (AmazonS3Exception ex)
            {
                return ex;
            }
            throw new InvalidOperationException("Expected an S3 error.");
        }

        private static Task<JsonElement> PostAsync(string path, string json, int expectStatus, CancellationToken ct)
        {
            return SendAsync(HttpMethod.Post, path, json, "application/json", expectStatus, ct);
        }

        private static async Task<JsonElement> SendAsync(HttpMethod method, string path, string? body, string? contentType, int expectStatus, CancellationToken ct)
        {
            RawReply reply = await SendRawAsync(method, path, body, contentType, ct);
            string text = Encoding.UTF8.GetString(reply.Body);
            Check.Equal(expectStatus, reply.Status, method + " " + path + ": " + text);
            return DataTypeApi.Parse(text);
        }

        private static async Task<RawReply> SendRawAsync(HttpMethod method, string path, string? body, string? contentType, CancellationToken ct)
        {
            HttpClient client = await DataTypeApi.ClientAsync(ct);
            using (HttpRequestMessage request = new HttpRequestMessage(method, path))
            {
                if (body != null)
                {
                    request.Content = new StringContent(body, Encoding.UTF8);
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType ?? "application/octet-stream");
                }
                using (HttpResponseMessage response = await client.SendAsync(request, ct))
                {
                    byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct);
                    Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (KeyValuePair<string, IEnumerable<string>> h in response.Headers) headers[h.Key] = String.Join(",", h.Value);
                    foreach (KeyValuePair<string, IEnumerable<string>> h in response.Content.Headers) headers[h.Key] = String.Join(",", h.Value);
                    return new RawReply((int)response.StatusCode, bytes, headers, response.Content.Headers.ContentType?.MediaType);
                }
            }
        }

        private static async Task SendTextAsync(ClientWebSocket ws, string text, CancellationToken ct)
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }

        private static async Task<string> ReceiveTextAsync(ClientWebSocket ws, CancellationToken ct)
        {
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
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static async Task<JsonElement> NextEventAsync(ClientWebSocket ws, CancellationToken ct)
        {
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(_Wait);
                while (true)
                {
                    string text = await ReceiveTextAsync(ws, timeout.Token).ConfigureAwait(false);
                    using (JsonDocument doc = JsonDocument.Parse(text))
                    {
                        if (doc.RootElement.GetProperty("Type").GetString() != "Notification") continue;
                        return doc.RootElement.GetProperty("Event").Clone();
                    }
                }
            }
        }

        #endregion

        #region Nested

        private sealed class RawReply
        {
            public int Status { get; }

            public byte[] Body { get; }

            public string? ContentType { get; }

            private readonly Dictionary<string, string> _Headers;

            public RawReply(int status, byte[] body, Dictionary<string, string> headers, string? contentType)
            {
                Status = status;
                Body = body;
                _Headers = headers;
                ContentType = contentType;
            }

            public string? Header(string name)
            {
                return _Headers.TryGetValue(name, out string? value) ? value : null;
            }
        }

        #endregion
    }
}
