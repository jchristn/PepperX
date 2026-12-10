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
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using PepperX.Sdk.Warden;
    using Touchstone.Core;

    /// <summary>
    /// W18.1 unit tests for the authentication options: the cross-SDK signing vectors generated from Warden's own signer
    /// (<c>sdk/fixtures/auth/signing-vectors.json</c>), the headers each mode sends, session issue and refresh, the
    /// token helpers, and the WebSocket upgrade. No node is needed.
    /// </summary>
    public static class AuthSuites
    {
        #region Private-Members

        private const string S = "SdkAuth";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(S, "SDK: authentication (unit)", new List<TestCaseDescriptor>
            {
                Unit("SigningVectors", "Canonical strings, body hashes, and signatures match Warden's signer byte for byte", () =>
                {
                    using (JsonDocument doc = JsonDocument.Parse(FixtureText()))
                    {
                        int count = 0;
                        foreach (JsonElement v in doc.RootElement.GetProperty("vectors").EnumerateArray())
                        {
                            string name = v.GetProperty("name").GetString()!;
                            JsonElement expected = v.GetProperty("expected");
                            string? body = v.GetProperty("body").ValueKind == JsonValueKind.Null ? null : v.GetProperty("body").GetString();
                            bool unsigned = v.GetProperty("unsignedPayload").GetBoolean();
                            string sha = unsigned ? PepperXRequestSigner.UnsignedPayload : PepperXRequestSigner.Sha256Hex(body == null ? null : Encoding.UTF8.GetBytes(body));
                            SdkSuites.AssertEqual(expected.GetProperty("contentSha256").GetString(), sha, name + " body hash");

                            string canonical = PepperXRequestSigner.CanonicalForUrl(
                                v.GetProperty("method").GetString()!,
                                v.GetProperty("url").GetString()!,
                                v.GetProperty("host").GetString(),
                                v.GetProperty("date").GetString()!,
                                v.GetProperty("nonce").GetString()!,
                                v.GetProperty("tenantId").GetString()!,
                                sha);
                            SdkSuites.AssertEqual(expected.GetProperty("canonical").GetString(), canonical, name + " canonical");
                            SdkSuites.AssertEqual(expected.GetProperty("signature").GetString(), PepperXRequestSigner.Sign(canonical, v.GetProperty("secretKey").GetString()!), name + " signature");
                            count++;
                        }

                        SdkSuites.Assert(count >= 10, "fixture has vectors");
                    }

                    return Task.CompletedTask;
                }),

                Unit("DateAndNonce", "x-date is ISO 8601 UTC to the second and nonces are 32 hex characters", () =>
                {
                    SdkSuites.AssertEqual("2026-12-09T15:04:05Z", PepperXRequestSigner.FormatDate(new DateTime(2026, 12, 9, 15, 4, 5, 999, DateTimeKind.Utc)), "date");
                    string nonce = PepperXRequestSigner.NewNonce();
                    SdkSuites.AssertEqual(32, nonce.Length, "nonce length");
                    SdkSuites.Assert(nonce != PepperXRequestSigner.NewNonce(), "nonces differ");
                    return Task.CompletedTask;
                }),

                Unit("NoAuthByDefault", "Without options no credential header is sent (a bare PepperX node)", async () =>
                {
                    RecordingHandler handler = new RecordingHandler();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http, null))
                    {
                        await client.ReadContainerAsync("orders");
                        HttpRequestMessage sent = handler.Last("/v1.0/containers/orders");
                        foreach (string name in new string[] { "Authorization", "x-token", "x-access-key", "x-secret-key", "x-signature", "x-tenant-guid" })
                        {
                            SdkSuites.Assert(!sent.Headers.Contains(name), name + " absent");
                        }

                        SdkSuites.Assert(client.Authenticator == null, "no authenticator");
                    }
                }),

                Unit("BearerAndXToken", "A fixed token goes in Authorization or x-token, with x-tenant-guid when set", async () =>
                {
                    RecordingHandler handler = new RecordingHandler();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http, PepperXAuthOptions.FromToken("tok_1", "ten_1")))
                    {
                        await client.ReadContainerAsync("orders");
                        HttpRequestMessage sent = handler.Last("/v1.0/containers/orders");
                        SdkSuites.AssertEqual("Bearer tok_1", Header(sent, "Authorization"), "bearer");
                        SdkSuites.AssertEqual("ten_1", Header(sent, "x-tenant-guid"), "tenant");
                    }

                    PepperXAuthOptions xToken = PepperXAuthOptions.FromToken("tok_2");
                    xToken.UseXTokenHeader = true;
                    handler = new RecordingHandler();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http, xToken))
                    {
                        await client.ReadContainerAsync("orders");
                        HttpRequestMessage sent = handler.Last("/v1.0/containers/orders");
                        SdkSuites.AssertEqual("tok_2", Header(sent, "x-token"), "x-token");
                        SdkSuites.Assert(!sent.Headers.Contains("Authorization"), "no Authorization with x-token");
                        SdkSuites.Assert(!sent.Headers.Contains("x-tenant-guid"), "no tenant unless set");
                    }
                }),

                Unit("AccessKey", "Direct access keys send x-access-key and x-secret-key", async () =>
                {
                    RecordingHandler handler = new RecordingHandler();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http, PepperXAuthOptions.FromAccessKey("ak_1", "sk_1", "ten_1")))
                    {
                        await client.ReadContainerAsync("orders");
                        HttpRequestMessage sent = handler.Last("/v1.0/containers/orders");
                        SdkSuites.AssertEqual("ak_1", Header(sent, "x-access-key"), "access key");
                        SdkSuites.AssertEqual("sk_1", Header(sent, "x-secret-key"), "secret key");
                        SdkSuites.AssertEqual("ten_1", Header(sent, "x-tenant-guid"), "tenant");
                        SdkSuites.Assert(!sent.Headers.Contains("x-signature"), "no signature");
                    }
                }),

                Unit("SignedRequests", "Signed requests verify the way Warden verifies them, bodies included", async () =>
                {
                    RecordingHandler handler = new RecordingHandler();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://Pepper.Example:8000", http, PepperXAuthOptions.FromSignedRequests("ak_1", "sk_s3cret", "ten_1")))
                    {
                        await client.WriteObjectAsync("my orders", "a/b c✓", Encoding.UTF8.GetBytes("hello world"));
                        await client.EnumerateContainersAsync(new EnumerationQuery { MaxResults = 5 });
                        await client.ReadContainerAsync("orders");

                        int checkedCount = 0;
                        foreach (CapturedRequest sent in handler.Requests)
                        {
                            string sha = sent.Headers["x-content-sha256"];
                            SdkSuites.AssertEqual(PepperXRequestSigner.Sha256Hex(sent.Body), sha, sent.PathAndQuery + " body hash");
                            string canonical = PepperXRequestSigner.CanonicalForUrl(sent.Method, sent.PathAndQuery, "pepper.example:8000", sent.Headers["x-date"], sent.Headers["x-nonce"], sent.Headers["x-tenant-guid"], sha);
                            SdkSuites.AssertEqual(PepperXRequestSigner.Sign(canonical, "sk_s3cret"), sent.Headers["x-signature"], sent.PathAndQuery + " signature");
                            SdkSuites.AssertEqual("ak_1", sent.Headers["x-access-key"], "access key");
                            SdkSuites.AssertEqual("ten_1", sent.Headers["x-tenant-guid"], "tenant");
                            SdkSuites.Assert(!sent.Headers.ContainsKey("x-secret-key"), "secret never sent");
                            checkedCount++;
                        }

                        SdkSuites.AssertEqual(3, checkedCount, "every request signed");
                        SdkSuites.Assert(handler.Requests[0].PathAndQuery.Contains("%E2%9C%93", StringComparison.Ordinal), "signed the encoded key");
                    }

                    PepperXAuthOptions unsignedBody = PepperXAuthOptions.FromSignedRequests("ak_1", "sk_s3cret", "ten_1");
                    unsignedBody.SignPayload = false;
                    handler = new RecordingHandler();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http, unsignedBody))
                    {
                        await client.WriteObjectAsync("orders", "k", Encoding.UTF8.GetBytes("payload"));
                        SdkSuites.AssertEqual(PepperXRequestSigner.UnsignedPayload, handler.Requests[0].Headers["x-content-sha256"], "unsigned payload");
                        SdkSuites.AssertEqual("payload", Encoding.UTF8.GetString(handler.Requests[0].Body), "body still sent");
                    }
                }),

                Unit("SessionIssueAndRefresh", "A session signs in once, refreshes before expiry, and signs in again when refresh cannot extend it", async () =>
                {
                    RecordingHandler handler = new RecordingHandler();
                    handler.TokenLifetime = TimeSpan.FromSeconds(3);
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http, PepperXAuthOptions.FromLogin("ada@example.com", "pw", "ten_1")))
                    {
                        await client.ReadContainerAsync("a");
                        await client.ReadContainerAsync("b");
                        SdkSuites.AssertEqual(1, handler.Count("POST", "/v1.0/token"), "one sign-in");
                        CapturedRequest issue = handler.First("/v1.0/token");
                        SdkSuites.AssertEqual("ada@example.com", issue.Headers["x-email"], "email");
                        SdkSuites.AssertEqual("pw", issue.Headers["x-password"], "password");
                        SdkSuites.AssertEqual("ten_1", issue.Headers["x-tenant-guid"], "tenant on sign-in");
                        SdkSuites.AssertEqual("Bearer t1", handler.LastCaptured("/v1.0/containers/b").Headers["Authorization"], "token used");

                        // Past half the 3 second lifetime the token is refreshed before use.
                        await Task.Delay(1800);
                        await client.ReadContainerAsync("c");
                        SdkSuites.AssertEqual(1, handler.Count("POST", "/v1.0/token/refresh"), "refreshed before expiry");
                        SdkSuites.AssertEqual("Bearer t1", handler.LastCaptured("/v1.0/token/refresh").Headers["Authorization"], "refresh presents the old token");
                        SdkSuites.AssertEqual("Bearer t2", handler.LastCaptured("/v1.0/containers/c").Headers["Authorization"], "refreshed token used");

                        // The session reaches its maximum lifetime: refresh no longer extends the expiry, so it signs in again.
                        handler.CapRefresh = true;
                        await Task.Delay(1800);
                        await client.ReadContainerAsync("d");
                        SdkSuites.AssertEqual(2, handler.Count("POST", "/v1.0/token/refresh"), "tried refresh");
                        SdkSuites.AssertEqual(2, handler.Count("POST", "/v1.0/token"), "signed in again");
                        SdkSuites.AssertEqual("Bearer t4", handler.LastCaptured("/v1.0/containers/d").Headers["Authorization"], "new session token");

                        handler.CapRefresh = false;
                        TokenResponse manual = await client.Authenticator!.RefreshAsync();
                        SdkSuites.AssertEqual(manual.Token, client.Authenticator.Token, "manual refresh stored");
                        SdkSuites.AssertEqual(manual.ExpiresUtc, client.Authenticator.TokenExpiresUtc, "manual refresh expiry");
                    }
                }),

                Unit("SessionAfter401", "A 401 drops the token so the next request signs in again", async () =>
                {
                    RecordingHandler handler = new RecordingHandler();
                    handler.TokenLifetime = TimeSpan.FromMinutes(10);
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http, PepperXAuthOptions.FromCredentialSession("ak_1", "sk_1")))
                    {
                        await client.ReadContainerAsync("a");
                        CapturedRequest issue = handler.First("/v1.0/token");
                        SdkSuites.AssertEqual("ak_1", issue.Headers["x-access-key"], "access key exchange");
                        SdkSuites.AssertEqual("sk_1", issue.Headers["x-secret-key"], "secret exchange");
                        handler.RejectToken = "t1";
                        await ExpectStatusAsync(401, () => client.ReadContainerAsync("b"), "rejected token");
                        await client.ReadContainerAsync("c");
                        SdkSuites.AssertEqual(2, handler.Count("POST", "/v1.0/token"), "signed in again");
                        SdkSuites.AssertEqual("Bearer t2", handler.LastCaptured("/v1.0/containers/c").Headers["Authorization"], "new token");

                        await client.LogoutAsync();
                        SdkSuites.AssertEqual(1, handler.Count("DELETE", "/v1.0/token"), "logout revokes");
                        SdkSuites.Assert(client.Authenticator!.Token == null, "token forgotten");
                    }
                }),

                Unit("SeededSession", "A seeded session refreshes and keeps working until expiry without credentials", async () =>
                {
                    RecordingHandler handler = new RecordingHandler();
                    handler.TokenLifetime = TimeSpan.FromMinutes(10);
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http, PepperXAuthOptions.FromSession("seed", DateTime.UtcNow.AddMinutes(10))))
                    {
                        await client.ReadContainerAsync("a");
                        SdkSuites.AssertEqual("Bearer seed", handler.LastCaptured("/v1.0/containers/a").Headers["Authorization"], "seed used while fresh");
                        PepperXAuthOptions near = PepperXAuthOptions.FromSession("seed2", DateTime.UtcNow.AddSeconds(5));
                        near.RefreshBeforeExpiry = TimeSpan.FromSeconds(30);
                        using (PepperXRestClient second = new PepperXRestClient("http://127.0.0.1:8000", http, near))
                        {
                            await second.ReadContainerAsync("b");
                            SdkSuites.AssertEqual("Bearer seed2", handler.LastCaptured("/v1.0/token/refresh").Headers["Authorization"], "seed refreshed");
                            SdkSuites.AssertEqual("Bearer t1", handler.LastCaptured("/v1.0/containers/b").Headers["Authorization"], "refreshed token used");
                        }
                    }
                }),

                Unit("TokenHelpers", "Issue, refresh, validate, details, whoami, and revoke call Warden's token routes", async () =>
                {
                    RecordingHandler handler = new RecordingHandler();
                    handler.TokenLifetime = TimeSpan.FromMinutes(10);
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http))
                    {
                        TokenResponse issued = await client.IssueTokenAsync("root@example.com", "pw");
                        SdkSuites.AssertEqual("t1", issued.Token, "issued");
                        SdkSuites.AssertEqual(WardenPrincipalTypeEnum.User, issued.PrincipalType, "a PascalCase principal type reads too");
                        SdkSuites.AssertEqual(DateTimeKind.Utc, issued.ExpiresUtc.Kind, "expiry is UTC");
                        SdkSuites.Assert(!handler.First("/v1.0/token").Headers.ContainsKey("x-tenant-guid"), "administrator sign-in has no tenant");
                        TokenResponse exchanged = await client.IssueCredentialTokenAsync("ak", "sk", "ten_1");
                        SdkSuites.AssertEqual("ten_1", exchanged.TenantId, "tenant echoed");
                        TokenResponse refreshed = await client.RefreshTokenAsync(issued.Token);
                        SdkSuites.AssertEqual("t3", refreshed.Token, "refreshed");
                        SdkSuites.Assert(await client.ValidateTokenAsync("t3"), "valid");
                        handler.RejectToken = "bad";
                        SdkSuites.Assert(!await client.ValidateTokenAsync("bad"), "invalid");
                        TokenDetails details = await client.TokenDetailsAsync("t3");
                        SdkSuites.AssertEqual(WardenPrincipalTypeEnum.User, details.PrincipalType, "details principal");
                        SdkSuites.AssertEqual(DateTimeKind.Utc, details.ExpiresUtc!.Value.Kind, "details expiry is UTC");
                        await client.RevokeTokenAsync("t3");
                        SdkSuites.AssertEqual("Bearer t3", handler.LastCaptured("/v1.0/token").Headers["Authorization"], "revoke presents the token");
                    }

                    handler = new RecordingHandler();
                    using (HttpClient http = new HttpClient(handler))
                    using (PepperXRestClient client = new PepperXRestClient("http://127.0.0.1:8000", http, PepperXAuthOptions.FromAccessKey("ak", "sk")))
                    {
                        TokenDetails me = await client.WhoAmIAsync();
                        SdkSuites.AssertEqual("ak", handler.LastCaptured("/v1.0/whoami").Headers["x-access-key"], "whoami authenticates");
                        SdkSuites.AssertEqual("ten_1", me.TenantId, "whoami tenant");
                        SdkSuites.AssertEqual(1, me.Permissions.Count, "permissions");
                        SdkSuites.AssertEqual(WardenPrincipalTypeEnum.Credential, me.PrincipalType, "whoami principal");
                        SdkSuites.AssertEqual(WardenAuthSchemeEnum.AccessKeySecret, me.Scheme, "whoami scheme");
                        SdkSuites.AssertEqual(WardenPermissionTypeEnum.Permit, me.Permissions[0].Type, "permission type");
                        SdkSuites.AssertEqual(WardenResourceScopeEnum.Tenant, me.Permissions[0].Scope, "permission scope");
                        SdkSuites.AssertEqual(WardenResourceTypeEnum.Object, me.Permissions[0].ResourceTypes[0], "resource types");
                        SdkSuites.AssertEqual(WardenOperationTypeEnum.Read, me.Permissions[0].OperationTypes[0], "operation types");
                        SdkSuites.AssertEqual("reader", me.Roles[0], "roles");
                    }
                }),

                Unit("OptionValidation", "Incomplete options are refused up front", () =>
                {
                    ExpectThrows<ArgumentException>(() => new PepperXRestClient("http://127.0.0.1:8000", new PepperXAuthOptions { Mode = PepperXAuthModeEnum.SignedRequest, AccessKey = "a", SecretKey = "s" }), "signed without tenant");
                    ExpectThrows<ArgumentException>(() => new PepperXRestClient("http://127.0.0.1:8000", new PepperXAuthOptions { Mode = PepperXAuthModeEnum.SessionToken }), "session without anything");
                    ExpectThrows<ArgumentNullException>(() => PepperXAuthOptions.FromToken(""), "empty token");
                    using (PepperXRestClient none = new PepperXRestClient("http://127.0.0.1:8000", new PepperXAuthOptions()))
                    {
                        SdkSuites.Assert(none.Authenticator == null, "None mode has no authenticator");
                    }

                    return Task.CompletedTask;
                }),

                Unit("WebsocketUpgrade", "The WebSocket upgrade carries the same credentials, signed for its path and host", async () =>
                {
                    using (UpgradeRecorder recorder = new UpgradeRecorder())
                    {
                        await using (PepperXWebsocketClient ws = new PepperXWebsocketClient(recorder.Url + "?x=1", PepperXAuthOptions.FromSignedRequests("ak_ws", "sk_ws", "ten_ws")))
                        {
                            await ExpectConnectFailsAsync(ws);
                        }

                        NameValueHeaders seen = recorder.Next();
                        string canonical = PepperXRequestSigner.CanonicalForUrl("GET", seen.PathAndQuery, seen.Get("Host"), seen.Get("x-date")!, seen.Get("x-nonce")!, seen.Get("x-tenant-guid")!, seen.Get("x-content-sha256")!);
                        SdkSuites.AssertEqual(PepperXRequestSigner.Sign(canonical, "sk_ws"), seen.Get("x-signature"), "upgrade signature verifies");
                        SdkSuites.AssertEqual("ak_ws", seen.Get("x-access-key"), "upgrade access key");

                        await using (PepperXWebsocketClient ws = new PepperXWebsocketClient(recorder.Url, PepperXAuthOptions.FromToken("tok_ws", "ten_ws")))
                        {
                            await ExpectConnectFailsAsync(ws);
                        }

                        seen = recorder.Next();
                        SdkSuites.AssertEqual("Bearer tok_ws", seen.Get("Authorization"), "upgrade bearer");
                        SdkSuites.AssertEqual("ten_ws", seen.Get("x-tenant-guid"), "upgrade tenant");

                        await using (PepperXWebsocketClient ws = new PepperXWebsocketClient(recorder.Url))
                        {
                            await ExpectConnectFailsAsync(ws);
                        }

                        seen = recorder.Next();
                        SdkSuites.Assert(seen.Get("Authorization") == null && seen.Get("x-access-key") == null, "no credentials by default");
                    }
                })
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(S, caseId, displayName, _ => body());
        }

        private static string FixtureText()
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "sdk", "fixtures", "auth", "signing-vectors.json");
                if (File.Exists(candidate)) return File.ReadAllText(candidate);
                candidate = Path.Combine(dir.FullName, "fixtures", "auth", "signing-vectors.json");
                if (File.Exists(candidate)) return File.ReadAllText(candidate);
                dir = dir.Parent;
            }

            throw new FileNotFoundException("Signing fixture not found.");
        }

        private static string? Header(HttpRequestMessage request, string name)
        {
            IEnumerable<string>? values;
            if (!request.Headers.TryGetValues(name, out values)) return null;
            foreach (string value in values) return value;
            return null;
        }

        private static async Task ExpectStatusAsync(int status, Func<Task> action, string message)
        {
            try
            {
                await action();
            }
            catch (PepperXException e)
            {
                SdkSuites.AssertEqual(status, e.StatusCode, message);
                return;
            }

            throw new Exception("Assertion failed: " + message + " (no exception)");
        }

        private static void ExpectThrows<T>(Action action, string message) where T : Exception
        {
            try
            {
                action();
            }
            catch (T)
            {
                return;
            }

            throw new Exception("Assertion failed: " + message + " (expected " + typeof(T).Name + ")");
        }

        private static async Task ExpectConnectFailsAsync(PepperXWebsocketClient ws)
        {
            try
            {
                await ws.ConnectAsync();
            }
            catch (WebSocketException)
            {
                return;
            }

            throw new Exception("Assertion failed: the recorder should refuse the upgrade");
        }

        #endregion

        #region Private-Types

        private sealed class CapturedRequest
        {
            internal string Method { get; set; } = "GET";

            internal string PathAndQuery { get; set; } = "/";

            internal Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            internal byte[] Body { get; set; } = Array.Empty<byte>();
        }

        private sealed class RecordingHandler : HttpMessageHandler
        {
            private readonly List<HttpRequestMessage> _Messages = new List<HttpRequestMessage>();
            private int _Issued;
            private DateTime _LastExpiry = DateTime.UtcNow;

            internal List<CapturedRequest> Requests { get; } = new List<CapturedRequest>();

            internal TimeSpan TokenLifetime { get; set; } = TimeSpan.FromMinutes(10);

            internal string? RejectToken { get; set; }

            internal bool CapRefresh { get; set; }

            internal HttpRequestMessage Last(string path)
            {
                for (int i = _Messages.Count - 1; i >= 0; i--)
                {
                    if (_Messages[i].RequestUri!.AbsolutePath == path) return _Messages[i];
                }

                throw new Exception("No request to " + path);
            }

            internal CapturedRequest LastCaptured(string path)
            {
                for (int i = Requests.Count - 1; i >= 0; i--)
                {
                    if (Requests[i].PathAndQuery.Split('?')[0] == path) return Requests[i];
                }

                throw new Exception("No request to " + path);
            }

            internal CapturedRequest First(string path)
            {
                foreach (CapturedRequest r in Requests)
                {
                    if (r.PathAndQuery.Split('?')[0] == path) return r;
                }

                throw new Exception("No request to " + path);
            }

            internal int Count(string method, string path)
            {
                int n = 0;
                foreach (CapturedRequest r in Requests)
                {
                    if (r.Method == method && r.PathAndQuery.Split('?')[0] == path) n++;
                }

                return n;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                CapturedRequest captured = new CapturedRequest();
                captured.Method = request.Method.Method;
                captured.PathAndQuery = request.RequestUri!.PathAndQuery;
                foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers) captured.Headers[header.Key] = String.Join(",", header.Value);
                if (request.Content != null) captured.Body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                Requests.Add(captured);
                _Messages.Add(request);

                string path = request.RequestUri.AbsolutePath;
                string? presented = null;
                if (captured.Headers.TryGetValue("Authorization", out string? auth) && auth.StartsWith("Bearer ", StringComparison.Ordinal)) presented = auth.Substring(7);
                if (presented == null && captured.Headers.TryGetValue("x-token", out string? xToken)) presented = xToken;
                if (presented != null && presented == RejectToken) return Json(HttpStatusCode.Unauthorized, "{\"error\":\"NotAuthorized\",\"message\":\"Authentication failed.\"}");

                if (path == "/v1.0/token" && request.Method == HttpMethod.Post) return IssueResponse(captured.Headers.TryGetValue("x-tenant-guid", out string? tenant) ? tenant : null, null);
                if (path == "/v1.0/token/refresh") return IssueResponse(null, CapRefresh ? _LastExpiry : null);
                if (path == "/v1.0/token" && request.Method == HttpMethod.Delete) return new HttpResponseMessage(HttpStatusCode.NoContent);
                if (path == "/v1.0/token") return Json(HttpStatusCode.OK, "{\"valid\":true}");
                if (path == "/v1.0/token/details") return Json(HttpStatusCode.OK, "{\"principalType\":\"user\",\"principalId\":\"usr_1\",\"tenantId\":\"ten_1\",\"expiresUtc\":\"2026-12-09T16:00:00\",\"isAdmin\":false}");
                if (path == "/v1.0/whoami")
                {
                    return Json(HttpStatusCode.OK, "{\"principalType\":\"credential\",\"scheme\":\"accessKeySecret\",\"tenantId\":\"ten_1\",\"roles\":[\"reader\"],\"permissions\":[{\"name\":\"read\",\"type\":\"permit\",\"resourceTypes\":[\"object\"],\"operationTypes\":[\"read\"],\"scope\":\"tenant\",\"role\":\"reader\"}]}");
                }

                if (path == "/v1.0/containers/enumerate") return Json(HttpStatusCode.OK, "{\"Objects\":[],\"TotalRecords\":0}");
                if (path.EndsWith("/object", StringComparison.Ordinal)) return Json(HttpStatusCode.OK, "{\"Key\":\"k\",\"Version\":1}");
                return Json(HttpStatusCode.NotFound, "{\"Error\":\"NotFound\",\"Message\":\"missing\"}");
            }

            private HttpResponseMessage IssueResponse(string? tenant, DateTime? fixedExpiry)
            {
                _Issued++;
                _LastExpiry = fixedExpiry ?? DateTime.UtcNow.Add(TokenLifetime);
                string expires = _LastExpiry.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture);
                string tenantJson = tenant == null ? "null" : "\"" + tenant + "\"";
                return Json(HttpStatusCode.OK, "{\"token\":\"t" + _Issued + "\",\"expiresUtc\":\"" + expires + "\",\"sessionId\":\"ses_1\",\"principalType\":\"User\",\"tenantId\":" + tenantJson + "}");
            }

            private static HttpResponseMessage Json(HttpStatusCode status, string body)
            {
                return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            }
        }

        private sealed class NameValueHeaders
        {
            internal string PathAndQuery { get; set; } = "/";

            internal Dictionary<string, string> Values { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            internal string? Get(string name)
            {
                string? value;
                return Values.TryGetValue(name, out value) ? value : null;
            }
        }

        private sealed class UpgradeRecorder : IDisposable
        {
            private readonly HttpListener _Listener = new HttpListener();
            private readonly BlockingCollection<NameValueHeaders> _Seen = new BlockingCollection<NameValueHeaders>();
            private readonly CancellationTokenSource _Cts = new CancellationTokenSource();

            internal string Url { get; }

            internal UpgradeRecorder()
            {
                TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                _Listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                _Listener.Start();
                Url = "ws://127.0.0.1:" + port + "/";
                _ = Task.Run(AcceptAsync);
            }

            internal NameValueHeaders Next()
            {
                NameValueHeaders? seen;
                if (!_Seen.TryTake(out seen, TimeSpan.FromSeconds(10))) throw new Exception("No upgrade request arrived.");
                return seen;
            }

            public void Dispose()
            {
                _Cts.Cancel();
                try { _Listener.Stop(); } catch (ObjectDisposedException) { }
                _Listener.Close();
                _Cts.Dispose();
                _Seen.Dispose();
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

                    NameValueHeaders seen = new NameValueHeaders();
                    seen.PathAndQuery = context.Request.RawUrl ?? "/";
                    foreach (string? key in context.Request.Headers.AllKeys)
                    {
                        if (key != null) seen.Values[key] = context.Request.Headers[key] ?? String.Empty;
                    }

                    _Seen.Add(seen);
                    context.Response.StatusCode = 401;
                    context.Response.Close();
                }
            }
        }

        #endregion
    }
}
