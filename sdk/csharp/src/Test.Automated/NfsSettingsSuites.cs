namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;

    /// <summary>
    /// The NFS settings: unit tests that run <c>sdk/fixtures/settings/nfs-settings.json</c> through a fake HTTP handler.
    /// </summary>
    public static class NfsSettingsSuites
    {
        #region Private-Members

        private const string U = "SdkNfsSettingsUnit";

        private static readonly JsonObject _Fixture = JsonNode.Parse(FixtureExchangeHandler.FixtureText("settings", "nfs-settings.json"))!.AsObject();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(U, "SDK: NFS settings (unit)", new List<TestCaseDescriptor>
            {
                Unit("Read", "The settings response maps every field of the Nfs block and the NFS protocol", ReadAsync),
                Unit("Defaults", "A server without the Nfs block reads as the defaults", DefaultsAsync),
                Unit("Update", "An update sends the Nfs fields that are set, 0 and an empty string included", UpdateAsync),
                Unit("Files", "The settings response and an update carry every field of the Files block", FilesAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(U, caseId, displayName, _ => body());
        }

        private static async Task<ServerSettings> ReadSettingsAsync(string answer)
        {
            using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:1", new HttpClient(new FakeHandler(_ => 200, _ => answer))))
            {
                return await client.ReadSettingsAsync().ConfigureAwait(false);
            }
        }

        private static async Task ReadAsync()
        {
            JsonObject settings = _Fixture["Settings"]!.AsObject();
            ServerSettings read = await ReadSettingsAsync(settings.ToJsonString()).ConfigureAwait(false);
            ProtocolSettings? entry = read.Protocols.Find(p => p.Name == "NFS");
            SdkSuites.Assert(entry != null, "NFS protocol entry");
            SdkSuites.AssertEqual("nfs", entry!.Scheme, "scheme");
            SdkSuites.AssertEqual(12049, entry.Port, "port");
            JsonNode mapped = JsonSerializer.SerializeToNode(read.Nfs)!;
            SdkSuites.Assert(JsonNode.DeepEquals(settings["Nfs"], mapped), "Nfs: " + mapped.ToJsonString());
        }

        private static async Task DefaultsAsync()
        {
            ServerSettings read = await ReadSettingsAsync("{}").ConfigureAwait(false);
            SdkSuites.AssertEqual(false, read.Nfs.Enabled, "enabled");
            SdkSuites.AssertEqual(2049, read.Nfs.Port, "port");
            SdkSuites.AssertEqual(111, read.Nfs.RpcBindPort, "rpcbind port");
            SdkSuites.Assert(read.Nfs.Tls.PemCertificateFile == null, "certificate");
            SdkSuites.AssertEqual(0, read.Nfs.ProxyProtocol.TrustedProxies.Count, "trusted proxies");
            SdkSuites.AssertEqual(5000, read.Nfs.ProxyProtocol.HeaderTimeoutMs, "header timeout");
        }

        private static async Task UpdateAsync()
        {
            JsonObject update = _Fixture["SettingsUpdate"]!.AsObject();
            FakeHandler handler = new FakeHandler(_ => 200, _ => "{}");
            using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:1", new HttpClient(handler)))
            {
                await client.UpdateSettingsAsync(update.Deserialize<SettingsUpdateRequest>()!).ConfigureAwait(false);
                SdkSuites.Assert(JsonNode.DeepEquals(update, handler.Bodies[0]), "update body: " + handler.Bodies[0]);
                await client.UpdateSettingsAsync(new SettingsUpdateRequest { NfsRpcBindPort = 0 }).ConfigureAwait(false);
                SdkSuites.Assert(JsonNode.DeepEquals(new JsonObject { ["NfsRpcBindPort"] = 0 }, handler.Bodies[1]), "one field: " + handler.Bodies[1]);
                await client.UpdateSettingsAsync(new SettingsUpdateRequest { FilesEnforceModeBits = false }).ConfigureAwait(false);
                SdkSuites.Assert(JsonNode.DeepEquals(new JsonObject { ["FilesEnforceModeBits"] = false }, handler.Bodies[2]), "mode bits: " + handler.Bodies[2]);
            }
        }

        private static async Task FilesAsync()
        {
            JsonObject fixture = JsonNode.Parse(FixtureExchangeHandler.FixtureText("settings", "files-settings.json"))!.AsObject();
            JsonNode mapped = JsonSerializer.SerializeToNode((await ReadSettingsAsync(fixture["Settings"]!.ToJsonString()).ConfigureAwait(false)).Files)!;
            SdkSuites.Assert(JsonNode.DeepEquals(fixture["Settings"]!["Files"], mapped), "Files: " + mapped.ToJsonString());
            SdkSuites.AssertEqual(4194304, (await ReadSettingsAsync("{}").ConfigureAwait(false)).Files.PieceBytes, "default piece size");

            FakeHandler handler = new FakeHandler(_ => 200, _ => "{}");
            using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:1", new HttpClient(handler)))
            {
                await client.UpdateSettingsAsync(fixture["SettingsUpdate"]!.Deserialize<SettingsUpdateRequest>()!).ConfigureAwait(false);
                SdkSuites.Assert(JsonNode.DeepEquals(fixture["SettingsUpdate"], handler.Bodies[0]), "update body: " + handler.Bodies[0]);
            }
        }

        #endregion

        #region Private-Classes

        private sealed class FakeHandler : HttpMessageHandler
        {
            internal List<string> Lines { get; } = new List<string>();

            internal List<JsonNode?> Bodies { get; } = new List<JsonNode?>();

            private readonly Func<int, int> _Status;
            private readonly Func<int, string> _Body;

            internal FakeHandler(Func<int, int> status, Func<int, string> body)
            {
                _Status = status;
                _Body = body;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                int index = Lines.Count;
                Lines.Add(request.Method.Method + " " + request.RequestUri!.PathAndQuery);
                Bodies.Add(request.Content == null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)));
                return new HttpResponseMessage((HttpStatusCode)_Status(index))
                {
                    RequestMessage = request,
                    Content = new StringContent(_Body(index), Encoding.UTF8, "application/json")
                };
            }
        }

        #endregion
    }
}
