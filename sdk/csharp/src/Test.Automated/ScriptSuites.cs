namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;

    /// <summary>
    /// Lua script helpers: the requests they send, checked against <c>sdk/fixtures/scripts</c> without a node, and live over REST and
    /// WebSockets. The live case turns <c>Resp.Scripting.AllowOnCommandInterface</c> on through the settings API and puts it back.
    /// </summary>
    public static class ScriptSuites
    {
        #region Public-Methods

        /// <summary>
        /// Tests that need no node.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            JsonElement fixtures = JsonDocument.Parse(FixtureExchangeHandler.FixtureText("scripts", "scripts.json")).RootElement.GetProperty("Cases");
            foreach (JsonElement one in fixtures.EnumerateArray())
            {
                cases.Add(new TestCaseDescriptor("SdkScriptUnit", "Case" + cases.Count, "Script helper: " + one.GetProperty("Name").GetString(), _ => FixtureAsync(one)));
            }
            return new TestSuiteDescriptor("SdkScriptUnit", "SDK: script helpers (no node)", cases);
        }

        /// <summary>
        /// Tests that need a node and its settings API.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor("SdkScripts", "SDK: scripts on a node", new List<TestCaseDescriptor>
            {
                SdkSuites.AdminCase("SdkScripts", "Scripts", "Scripts are refused until the setting is on, then run over REST and WebSockets", LiveAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static async Task FixtureAsync(JsonElement one)
        {
            ScriptExchangeHandler handler = new ScriptExchangeHandler(one.GetProperty("Exchanges"));
            using (HttpClient http = new HttpClient(handler))
            using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http))
            {
                List<string> keys = new List<string>();
                foreach (JsonElement key in one.GetProperty("Keys").EnumerateArray()) keys.Add(key.GetString()!);
                List<object?> arguments = new List<object?>();
                foreach (JsonElement argument in one.GetProperty("Arguments").EnumerateArray()) arguments.Add(argument.ValueKind == JsonValueKind.Number ? argument.GetInt64() : argument.GetString());
                bool readOnly = one.GetProperty("ReadOnly").GetBoolean();
                string? error = one.TryGetProperty("Error", out JsonElement code) ? code.GetString() : null;
                try
                {
                    CommandReply reply;
                    switch (one.GetProperty("Helper").GetString())
                    {
                        case "Eval":
                            reply = await client.EvalAsync("box", one.GetProperty("Script").GetString()!, keys, arguments, readOnly);
                            break;
                        case "EvalSha":
                            reply = await client.EvalShaAsync("box", one.GetProperty("Sha1").GetString()!, keys, arguments, readOnly);
                            break;
                        default:
                            reply = await client.FCallAsync("box", one.GetProperty("Function").GetString()!, keys, arguments, readOnly);
                            break;
                    }
                    SdkSuites.Assert(error == null, "expected the error " + error);
                    JsonElement expected = one.GetProperty("Exchanges")[handler.Count - 1].GetProperty("Body").GetProperty("Reply");
                    if (expected.ValueKind == JsonValueKind.Array) SdkSuites.AssertEqual(expected.GetArrayLength(), reply.AsArray().Count, "reply");
                    else SdkSuites.AssertEqual(expected.ToString(), reply.AsString() ?? String.Empty, "reply");
                }
                catch (CommandErrorException ex) when (error != null)
                {
                    SdkSuites.AssertEqual(error, ex.ErrorCode, "error code");
                    SdkSuites.AssertEqual(error == "NOSCRIPT", ex.IsNoScript, "IsNoScript");
                }
                SdkSuites.AssertEqual(one.GetProperty("Exchanges").GetArrayLength(), handler.Count, "requests sent");
            }
        }

        private static async Task LiveAsync(CancellationToken ct)
        {
            using (PepperXRestClient rest = SdkSuites.Rest(TimeSpan.FromSeconds(60)))
            {
                string container = SdkSuites.NewContainerName();
                await rest.CreateContainerAsync(container, null, ct);
                bool before = (await rest.ReadSettingsAsync(ct)).Scripting.AllowOnCommandInterface;
                try
                {
                    await rest.UpdateSettingsAsync(new SettingsUpdateRequest { ScriptingAllowOnCommandInterface = false }, ct);
                    try
                    {
                        await rest.EvalAsync(container, "return 1", token: ct);
                        throw new Exception("Assertion failed: a script ran while the setting was off");
                    }
                    catch (CommandNotAllowedException)
                    {
                    }
                    ServerSettings updated = await rest.UpdateSettingsAsync(new SettingsUpdateRequest { ScriptingAllowOnCommandInterface = true }, ct);
                    SdkSuites.Assert(updated.Scripting.AllowOnCommandInterface && updated.AppliedLive.Contains("Resp.Scripting.AllowOnCommandInterface"), "applied live");

                    await using (PepperXWebsocketClient ws = SdkSuites.Websocket())
                    {
                        await ws.ConnectAsync(ct);
                        foreach (IPepperXCommandClient client in new IPepperXCommandClient[] { rest, ws })
                        {
                            string script = "return {redis.call('incrby', KEYS[1], ARGV[1]), 'é'} -- " + container + client.GetType().Name;
                            string key = client.GetType().Name;
                            try
                            {
                                await client.EvalShaAsync(container, PepperXScriptExtensions.ScriptSha1(script), new string[] { key }, new object?[] { 2 }, token: ct);
                                throw new Exception("Assertion failed: an unknown script ran");
                            }
                            catch (CommandErrorException ex)
                            {
                                SdkSuites.Assert(ex.IsNoScript, "NOSCRIPT: " + ex.Message);
                            }
                            List<CommandReply> reply = (await client.EvalAsync(container, script, new string[] { key }, new object?[] { 2 }, token: ct)).AsArray();
                            SdkSuites.AssertEqual(2L, reply[0].AsInteger(), "EVAL");
                            SdkSuites.AssertEqual("é", reply[1].AsString() ?? String.Empty, "text");
                            reply = (await client.EvalShaAsync(container, PepperXScriptExtensions.ScriptSha1(script), new string[] { key }, new object?[] { 2 }, token: ct)).AsArray();
                            SdkSuites.AssertEqual(4L, reply[0].AsInteger(), "EVALSHA");
                            try
                            {
                                await client.FCallAsync(container, "nosuchfunction", token: ct);
                                throw new Exception("Assertion failed: an unknown function ran");
                            }
                            catch (CommandErrorException ex)
                            {
                                SdkSuites.AssertEqual("ERR Function not found", ex.RedisMessage, "FCALL");
                            }
                        }
                    }
                }
                finally
                {
                    await rest.UpdateSettingsAsync(new SettingsUpdateRequest { ScriptingAllowOnCommandInterface = before }, ct);
                    await rest.DeleteContainerAsync(container, true, ct);
                }
            }
        }

        #endregion
    }
}
