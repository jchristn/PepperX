namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.Websockets;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using Touchstone.Core;

    /// <summary>
    /// W11 unit tests: envelope reading and canonicalization, request ID handling, the classifier rows, the
    /// <c>access_token</c> redaction, and the WebSocket settings' bounds.
    /// </summary>
    public static class WardenWebsocketSuite
    {
        private const string _SuiteId = "WardenWebsocket";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden WebSocket data plane",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Envelope", "Envelopes are read, refused, and rebuilt canonically", ct => Run(Envelope)),
                    new TestCaseDescriptor(_SuiteId, "Classifier", "Every WebSocket operation has a classifier row", ct => Run(Classifier)),
                    new TestCaseDescriptor(_SuiteId, "Redaction", "access_token is redacted for audit and history", ct => Run(Redaction)),
                    new TestCaseDescriptor(_SuiteId, "Settings", "WebSocket settings bounds", ct => Run(Settings))
                });
        }

        private static Task Run(Action test)
        {
            test();
            return Task.CompletedTask;
        }

        private static WebsocketRequest Read(string json, out string? problem)
        {
            JsonObject? obj = WebsocketEnvelope.ParseObject(Encoding.UTF8.GetBytes(json));
            Check.NotNull(obj, "parses: " + json);
            return WebsocketEnvelope.ReadRequest(obj!, out problem);
        }

        private static void Envelope()
        {
            string? problem;
            WebsocketRequest request = Read("{\"requestid\":\"r1\",\"operation\":\"objectREAD\",\"container\":\"images\",\"Key\":\"a\",\"Extra\":1}", out problem);
            Check.True(problem == null, "a lower-case envelope reads: " + problem);
            Check.Equal("r1", request.ClientRequestId, "request ID");
            Check.Equal("ObjectRead", request.Operation, "the operation is canonical");
            Check.Equal("images", request.Container, "container");
            Check.True(request.Scope.IsMapped, "ObjectRead is mapped");

            JsonObject canonical = WebsocketEnvelope.Canonical(request, "wx-backend");
            string text = Encoding.UTF8.GetString(WebsocketEnvelope.ToBytes(canonical, "wd1"));
            Check.True(text.StartsWith("{\"RequestId\":\"wd1\"", StringComparison.Ordinal), "Warden's request ID leads: " + text);
            Check.True(text.Contains("\"Container\":\"wx-backend\"", StringComparison.Ordinal), "the backend container: " + text);
            Check.False(text.Contains("Extra", StringComparison.Ordinal), "unknown fields are not forwarded: " + text);
            Check.False(text.Contains("images", StringComparison.Ordinal), "the frontend name is not forwarded: " + text);

            request =Read("{\"RequestId\":\"r2\",\"Operation\":\"Bogus\"}", out problem);
            Check.True(problem == null, "an unknown operation reads");
            Check.False(request.Scope.IsMapped, "an unknown operation is unmapped");

            request = Read("{\"RequestId\":\"r3\",\"Container\":\"a\"}", out problem);
            Check.NotNull(problem, "Operation is required");
            Check.Equal("r3", request.ClientRequestId, "the request ID survives a refusal");
            string twice = "{\"RequestId\":\"r4\",\"Operation\":\"ObjectRead\",\"Container\":\"a\",\"CONTAINER\":\"b\"}";
            Check.True(WebsocketEnvelope.ParseObject(Encoding.UTF8.GetBytes(twice)) == null, "two spellings of one field do not parse");
            Check.Equal("r4", WebsocketEnvelope.LooseRequestId(Encoding.UTF8.GetBytes(twice)), "and the refusal carries the request ID");
            WebsocketEnvelope.ReadRequest((JsonObject)JsonNode.Parse(twice)!, out problem);
            Check.NotNull(problem, "two spellings of one field are refused by the reader too");
            Read("{\"RequestId\":5,\"Operation\":\"Health\"}", out problem);
            Check.NotNull(problem, "a numeric request ID is refused");
            Read("{\"RequestId\":\"r6\",\"Operation\":\"ObjectRead\",\"Container\":[\"a\"]}", out problem);
            Check.NotNull(problem, "a container that is not a string is refused");

            Check.True(WebsocketEnvelope.ParseObject(Encoding.UTF8.GetBytes("[1,2]")) == null, "an array is not an envelope");
            Check.True(WebsocketEnvelope.ParseObject(Encoding.UTF8.GetBytes("{\"a\":")) == null, "broken JSON is not an envelope");
            Check.Equal("x9", WebsocketEnvelope.LooseRequestId(Encoding.UTF8.GetBytes("{\"requestId\":\"x9\",\"Operation\":5}")), "the request ID of a bad envelope");

            JsonObject body = new JsonObject();
            body["command"] = "GET";
            body["Arguments"] = new JsonArray();
            WebsocketEnvelope.Canonicalize(body, "Command", "Arguments");
            Check.Equal("GET", WebsocketEnvelope.StringOf(body["Command"]), "canonical body field");
            Check.False(body.ContainsKey("command"), "the other spelling is gone");
        }

        private static void Classifier()
        {
            foreach (string operation in new string[]
            {
                "Health", "ContainerCreate", "ContainerRead", "ContainerExists", "ContainerList", "ContainerEnumerate", "ContainerUpdateTags",
                "ContainerDelete", "ObjectWrite", "ObjectRead", "ObjectExists", "ObjectReadMetadata", "ObjectUpdateMetadata", "ObjectDelete",
                "ObjectUpdateExpiry", "ObjectList", "ObjectEnumerate", "SearchEnumerate", "Command", "Transaction", "BackupCreate", "BackupList",
                "BackupRead", "BackupDelete", "BackupRestore", "AdminStats", "AdminNodes", "Memory", "MemoryTopKeys", "MemoryUpdate", "Analytics",
                "Subscribe", "Unsubscribe"
            })
            {
                Check.True(OperationScopeMap.ClassifyWebSocket(operation).IsMapped, operation + " has a row");
            }

            Check.False(OperationScopeMap.ClassifyWebSocket("Authenticate").IsMapped, "an operation PepperX does not have is unmapped");
        }

        private static void Redaction()
        {
            Check.Equal("/", WebsocketSurface.Redacted("/", null), "no query");
            Check.Equal("/?access_token=REDACTED", WebsocketSurface.Redacted("/", "?access_token=abc"), "token alone");
            Check.Equal("/?x=1&access_token=REDACTED&y=2", WebsocketSurface.Redacted("/", "x=1&access_token=abc&y=2"), "token among others");
            Check.Equal("/?access_token=REDACTED", WebsocketSurface.Redacted("/", "access%5Ftoken=abc"), "an encoded name is redacted too");
        }

        private static void Settings()
        {
            WebsocketProtocolSettings settings = new WebsocketProtocolSettings();
            Check.Equal(128 * 1024 * 1024, settings.MaxMessageBytes, "default message limit: PepperX's 128 MiB (SB-5)");
            Check.Equal(0, settings.CloseAfterDenials, "denials never close by default");
            Check.Throws<ArgumentOutOfRangeException>(() => settings.MaxMessageBytes = 512, "below 1 KiB");
            Check.Throws<ArgumentOutOfRangeException>(() => settings.MaxMessageBytes = 128 * 1024 * 1024 + 1, "above PepperX's largest message");
            WardenSettings warden = new WardenSettings();
            ApiEndpoint? endpoint = null;
            foreach (ApiEndpoint candidate in SwitchboardSettingsBuilder.Configuration(warden).Endpoints)
            {
                if (candidate.Identifier == DataPlaneIds.WebsocketEndpoint) endpoint = candidate;
            }

            Check.Equal(128 * 1024 * 1024, endpoint!.Hooks.WebSocketMaxMessageBytes, "Switchboard keeps 128 MiB rather than clamping to its old 64 MiB");
            Check.Throws<ArgumentOutOfRangeException>(() => settings.RecheckIntervalSeconds = 1, "rechecks too often");
            Check.Throws<ArgumentOutOfRangeException>(() => settings.CloseAfterDenials = -1, "negative denials");
        }
    }
}
