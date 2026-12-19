namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// The limit of requests in progress for each WebSocket connection: a client that sends and does not read holds a bounded number of
    /// responses, and everything else on the connection goes on once it reads.
    /// </summary>
    public static class WebsocketLimitSuite
    {
        #region Private-Members

        private const string SuiteId = "WebsocketLimit";
        private const int Limit = 4;
        private const int Requests = 200;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            Add(cases, "T-WSL-01", "A client that reads nothing has a bounded number of requests in progress, and gets every response once it reads", UnreadAsync);
            Add(cases, "T-WSL-02", "Subscriptions and refused blocking commands work on a connection that sends more requests than the limit", SubscribedAsync);
            Add(cases, "T-WSL-03", "A stalled connection that closes is noticed, and its subscriptions end", ClosedAsync);
            Add(cases, "T-WSL-04", "Many stalled connections do not keep others from being served", ManyAsync);
            return new TestSuiteDescriptor(SuiteId, "Requests in progress for each WebSocket connection", cases);
        }

        #endregion

        #region Private-Methods

        private static void Add(List<TestCaseDescriptor> cases, string id, string name, Func<RestTestServer, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            cases.Add(new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, false, true, false, s => s.Websocket.MaxConcurrentRequests = Limit, ct).ConfigureAwait(false);
                HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", Json("{\"Name\":\"limit\"}"), ct).ConfigureAwait(false);
                Check.Equal(201, (int)created.StatusCode, "container created");
                await CommandAsync(server, "SET", new string[] { "big", new string('x', 4000000) }, ct).ConfigureAwait(false);
                await body(server, ct).ConfigureAwait(false);
                await SettledAsync(server, ct).ConfigureAwait(false);
            }, skipReason: skip));
        }

        // The node still handles what it has received from a connection that closed. Suites that measure the process must not see that.
        private static async Task SettledAsync(RestTestServer server, CancellationToken ct)
        {
            long before;
            long after = await CountAsync(server, ct).ConfigureAwait(false);
            do
            {
                before = after;
                await Task.Delay(500, ct).ConfigureAwait(false);
                after = await CountAsync(server, ct).ConfigureAwait(false);
            }
            while (after != before);
        }

        private static async Task UnreadAsync(RestTestServer server, CancellationToken ct)
        {
            using ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false);
            for (int i = 0; i < Requests; i++) await SendAsync(ws, Large(i), ct).ConfigureAwait(false);
            await Task.Delay(3000, ct).ConfigureAwait(false);
            long started = await CountAsync(server, ct).ConfigureAwait(false);
            // Those in progress, and as many responses as the buffers of both ends take.
            Check.True(started >= Limit && started <= Limit + 8, "requests started: " + started.ToString(CultureInfo.InvariantCulture));

            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < Requests; i++)
            {
                using JsonDocument response = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                Check.True(response.RootElement.GetProperty("Success").GetBoolean(), "success");
                ids.Add(response.RootElement.GetProperty("RequestId").GetString()!);
            }
            Check.Equal(Requests, ids.Count, "every request has its response");
            Check.Equal((long)Requests, await CountAsync(server, ct).ConfigureAwait(false), "every request ran once");
        }

        private static async Task SubscribedAsync(RestTestServer server, CancellationToken ct)
        {
            using ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false);
            await SendAsync(ws, "{\"RequestId\":\"s\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"limit\"],\"EventTypes\":[\"Written\"]}}", ct).ConfigureAwait(false);
            string subscription;
            using (JsonDocument subscribed = await ReceiveAsync(ws, ct).ConfigureAwait(false))
            {
                subscription = subscribed.RootElement.GetProperty("Result").GetProperty("SubscriptionId").GetString()!;
            }

            for (int i = 0; i < 40; i++)
            {
                await SendAsync(ws, Large(i), ct).ConfigureAwait(false);
                await SendAsync(ws, "{\"RequestId\":\"b" + i.ToString(CultureInfo.InvariantCulture) + "\",\"Operation\":\"Command\",\"Container\":\"limit\",\"Body\":{\"Command\":\"BLPOP\",\"Arguments\":[\"nothing\",\"0\"]}}", ct).ConfigureAwait(false);
            }
            HttpResponseMessage put = await server.Client.PutAsync("/v1.0/containers/limit/object?key=hello", new StringContent("world"), ct).ConfigureAwait(false);
            Check.Equal(201, (int)put.StatusCode, "written over REST");
            await SendAsync(ws, "{\"RequestId\":\"u\",\"Operation\":\"Unsubscribe\",\"Body\":{\"SubscriptionId\":\"" + subscription + "\"}}", ct).ConfigureAwait(false);

            int large = 0;
            int refused = 0;
            bool isNotified = false;
            bool isUnsubscribed = false;
            while (large < 40 || refused < 40 || !isUnsubscribed || !isNotified)
            {
                using JsonDocument message = await ReceiveAsync(ws, ct).ConfigureAwait(false);
                JsonElement root = message.RootElement;
                if (root.GetProperty("Type").GetString() == "Notification")
                {
                    if (root.GetProperty("Event").GetProperty("Key").GetString() == "hello") isNotified = true;
                    continue;
                }
                string id = root.GetProperty("RequestId").GetString()!;
                bool isSuccess = root.GetProperty("Success").GetBoolean();
                if (id == "u") isUnsubscribed = isSuccess;
                else if (id[0] == 'b')
                {
                    Check.False(isSuccess, "blocking commands run only over RESP");
                    refused++;
                }
                else if (isSuccess) large++;
            }
            Check.True(await TestWait.UntilAsync(() => Task.FromResult(server.Server.Events!.SubscriptionCount == 0), ct).ConfigureAwait(false), "no subscription is left");
        }

        private static async Task ClosedAsync(RestTestServer server, CancellationToken ct)
        {
            using ClientWebSocket ws = await StalledAsync(server, ct).ConfigureAwait(false);
            Check.Equal(1, server.Server.Events!.SubscriptionCount, "subscribed");
            ws.Abort();
            Check.True(await TestWait.UntilAsync(() => Task.FromResult(server.Server.Events!.SubscriptionCount == 0), ct).ConfigureAwait(false), "the end of the connection is noticed");
        }

        private static async Task ManyAsync(RestTestServer server, CancellationToken ct)
        {
            List<ClientWebSocket> stalled = new List<ClientWebSocket>();
            try
            {
                for (int i = 0; i < 100; i++)
                {
                    ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false);
                    stalled.Add(ws);
                    for (int j = 0; j < 12; j++) await SendAsync(ws, Large(j), ct).ConfigureAwait(false);
                }
                TimeSpan slowest = TimeSpan.Zero;
                for (int i = 0; i < 20; i++)
                {
                    Stopwatch watch = Stopwatch.StartNew();
                    using ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false);
                    JsonElement health = await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"h\",\"Operation\":\"Health\"}", ct).ConfigureAwait(false);
                    Check.True(health.GetProperty("Success").GetBoolean(), "health");
                    if (watch.Elapsed > slowest) slowest = watch.Elapsed;
                }
                Check.True(slowest < TimeSpan.FromSeconds(5), "slowest answer to another connection: " + slowest);
            }
            finally
            {
                foreach (ClientWebSocket ws in stalled) ws.Abort();
            }
        }

        private static async Task<ClientWebSocket> StalledAsync(RestTestServer server, CancellationToken ct)
        {
            ClientWebSocket ws = await AnalyticsTestApi.WebsocketAsync(server, ct).ConfigureAwait(false);
            await AnalyticsTestApi.WsCallAsync(ws, "{\"RequestId\":\"s\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"limit\"]}}", ct).ConfigureAwait(false);
            for (int i = 0; i < 40; i++) await SendAsync(ws, Large(i), ct).ConfigureAwait(false);
            await Task.Delay(1000, ct).ConfigureAwait(false);
            return ws;
        }

        // Counts itself, and answers with 4 MB.
        private static string Large(int i)
        {
            return "{\"RequestId\":\"r" + i.ToString(CultureInfo.InvariantCulture) + "\",\"Operation\":\"Transaction\",\"Container\":\"limit\",\"Body\":{\"Commands\":[{\"Command\":\"INCR\",\"Arguments\":[\"n\"]},{\"Command\":\"GET\",\"Arguments\":[\"big\"]}]}}";
        }

        private static async Task<long> CountAsync(RestTestServer server, CancellationToken ct)
        {
            string reply = await CommandAsync(server, "GET", new string[] { "n" }, ct).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(reply);
            return Int64.Parse(document.RootElement.GetProperty("Reply").ToString(), CultureInfo.InvariantCulture);
        }

        private static async Task<string> CommandAsync(RestTestServer server, string command, string[] arguments, CancellationToken ct)
        {
            string body = "{\"Command\":\"" + command + "\",\"Arguments\":" + JsonSerializer.Serialize(arguments) + "}";
            HttpResponseMessage response = await server.Client.PostAsync("/v1.0/containers/limit/command", Json(body), ct).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Check.Equal(200, (int)response.StatusCode, command + ": " + text);
            return text;
        }

        private static StringContent Json(string text)
        {
            return new StringContent(text, Encoding.UTF8, "application/json");
        }

        private static async Task SendAsync(ClientWebSocket ws, string json, CancellationToken ct)
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }

        private static async Task<JsonDocument> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
        {
            byte[] buffer = new byte[65536];
            using System.IO.MemoryStream all = new System.IO.MemoryStream();
            WebSocketReceiveResult part;
            do
            {
                part = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                all.Write(buffer, 0, part.Count);
            }
            while (!part.EndOfMessage);
            return JsonDocument.Parse(all.ToArray());
        }

        #endregion
    }
}
