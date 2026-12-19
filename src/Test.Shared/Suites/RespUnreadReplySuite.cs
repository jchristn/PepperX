namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Net.WebSockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Host;
    using Touchstone.Core;

    /// <summary>
    /// Replies of scripts that clients do not read: all together have one limit, and only the connections that hold them are closed.
    /// </summary>
    public static class RespUnreadReplySuite
    {
        #region Private-Members

        private const string SuiteId = "RespUnreadReply";
        private const int MiB = 1024 * 1024;
        private const int ReplyBytes = 8 * MiB;
        private const int Clients = 24;
        private const string Script = "local s = string.rep('x', 1048576) local t = {} for i = 1, 8 do t[i] = s end return t";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            cases.Add(new TestCaseDescriptor(SuiteId, "T-UNREAD-01", "T-UNREAD-01: Nobody is closed while the replies are under the limit, however slowly they are read", UnderAsync));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-UNREAD-02", "T-UNREAD-02: Over the limit slow clients go first, then the slowest of the scope that holds the most", OrderAsync));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-UNREAD-07", "T-UNREAD-07: A message that waits behind another one does not make its client slow, and all replies of a closed connection end together", MessagesAsync));
            Add(cases, "T-UNREAD-08", "RESP: scripts behind replies that nobody reads hold no memory of scripts", PipelineAsync);
            Add(cases, "T-UNREAD-09", "REST: the request history has the body of a long reply", HistoryAsync);
            Add(cases, "T-UNREAD-03", "RESP: clients that read nothing never take more than the limit, keep no script from running, and cost no reader its reply", RespAsync);
            Add(cases, "T-UNREAD-04", "RESP: the reply to a subscriber counts until the client has read it", SubscriberAsync);
            Add(cases, "T-UNREAD-05", "REST: the same, and a response that was cut ends its connection", RestAsync);
            Add(cases, "T-UNREAD-06", "WebSocket: the same, and the memory is free when the client has gone", WebsocketAsync);
            return new TestSuiteDescriptor(SuiteId, "Replies of scripts that clients do not read", cases);
        }

        #endregion

        #region Private-Methods

        private static void Add(List<TestCaseDescriptor> cases, string id, string name, Func<CancellationToken, Task> body)
        {
            cases.Add(new TestCaseDescriptor(SuiteId, id, id + ": " + name, body, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));
        }

        private static async Task UnderAsync(CancellationToken token)
        {
            UnreadReplies replies = new UnreadReplies(() => 1000) { Patience = TimeSpan.FromMilliseconds(1) };
            List<PacedReplyReceiver> receivers = new List<PacedReplyReceiver>();
            List<UnreadReply> counted = new List<UnreadReply>();
            for (int i = 0; i < 10; i++)
            {
                receivers.Add(new PacedReplyReceiver(i % 2 == 0) { SinceProgress = TimeSpan.FromHours(1) });
                counted.Add(replies.Add(receivers[i], "scope" + i.ToString(CultureInfo.InvariantCulture), 100));
            }
            await Task.Delay(50, token).ConfigureAwait(false);
            foreach (PacedReplyReceiver receiver in receivers) Check.False(receiver.Closed, "closed under the limit");
            Check.Equal(1000L, replies.TotalBytes, "all replies");
            foreach (UnreadReply reply in counted)
            {
                replies.Remove(reply);
                replies.Remove(reply);
            }
            Check.Equal(0L, replies.TotalBytes, "released once");

            PacedReplyReceiver large = new PacedReplyReceiver();
            replies.Add(large, "a", 5000);
            Check.False(large.Closed, "the only reply is sent, also when it is larger than the limit");
            Check.Equal(0L, replies.Closed, "closed connections");
        }

        private static async Task OrderAsync(CancellationToken token)
        {
            UnreadReplies replies = new UnreadReplies(() => 1000) { Patience = TimeSpan.FromMilliseconds(1100) };
            PacedReplyReceiver stalled = new PacedReplyReceiver();
            PacedReplyReceiver dripping = new PacedReplyReceiver();
            PacedReplyReceiver largeSlower = new PacedReplyReceiver();
            PacedReplyReceiver largeFaster = new PacedReplyReceiver();
            PacedReplyReceiver honest = new PacedReplyReceiver();
            replies.Add(dripping, "small1", 50);
            replies.Add(stalled, "small2", 50);
            replies.Add(largeSlower, "large", 300);
            replies.Add(largeFaster, "large", 300);
            replies.Add(honest, "small3", 250);
            stalled.SinceProgress = TimeSpan.FromMinutes(1);
            dripping.Take(1000);
            largeSlower.Take(10 * MiB);
            largeFaster.Take(20 * MiB);
            honest.Take(MiB);
            await Task.Delay(1200, token).ConfigureAwait(false);

            PacedReplyReceiver next = new PacedReplyReceiver();
            replies.Add(next, "small4", 90);
            Check.True(stalled.Closed, "a client that takes nothing, though its scope holds little");
            Check.False(dripping.Closed || largeSlower.Closed || largeFaster.Closed || honest.Closed || next.Closed, "only as many as needed");

            PacedReplyReceiver more = new PacedReplyReceiver();
            replies.Add(more, "small5", 350);
            Check.True(dripping.Closed, "a client that takes a little now and then");
            Check.True(largeSlower.Closed, "then the slowest of the scope that holds the most");
            Check.False(largeFaster.Closed || honest.Closed || next.Closed || more.Closed, "the others stay");
            Check.Equal(990L, replies.TotalBytes, "what is left");
            Check.Equal(3L, replies.Closed, "closed connections");
        }

        private static async Task MessagesAsync(CancellationToken token)
        {
            UnreadReplies replies = new UnreadReplies(() => 1000) { Patience = TimeSpan.FromMilliseconds(100) };
            PacedReplyReceiver reading = new PacedReplyReceiver(false) { MessageBytes = 100 * MiB, SinceProgress = TimeSpan.FromSeconds(20) };
            PacedReplyReceiver large = new PacedReplyReceiver();
            replies.Add(reading, "reading", 300);
            replies.Add(reading, "reading", 10);
            replies.Add(large, "large", 500);
            await Task.Delay(200, token).ConfigureAwait(false);
            large.Take(100 * MiB);
            replies.Add(new PacedReplyReceiver(), "next", 400);
            Check.False(reading.Closed, "a client that can still be reading its long message");
            Check.True(large.Closed, "the scope that holds the most");

            PacedReplyReceiver other = new PacedReplyReceiver();
            replies.Add(other, "other", 280);
            reading.SinceProgress = TimeSpan.FromHours(1);
            replies.Add(new PacedReplyReceiver(), "last", 300);
            Check.True(reading.Closed, "a client that has not taken its message for long");
            Check.False(other.Closed, "nobody else");
            Check.Equal(980L, replies.TotalBytes, "both replies of the closed connection are gone");
        }

        private static async Task PipelineAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(false, token).ConfigureAwait(false);
            using RespPushClient other = await ConnectAsync(server, token).ConfigureAwait(false);
            string key = "unread" + Guid.NewGuid().ToString("N").Substring(0, 8);
            await other.CommandAsync("SET", key, new string('x', 60000)).ConfigureAwait(false);
            // The GETs fill the buffers of the sockets at some point, and each of them is followed by a script.
            string script = "EVAL \"local s = string.rep('x', 1000000) local t = {} for i = 1, 20 do t[i] = s .. i end return t\" 0\r\n";
            List<TcpClient> clients = new List<TcpClient>();
            try
            {
                for (int i = 0; i < 12; i++)
                {
                    TcpClient client = new TcpClient();
                    clients.Add(client);
                    client.ReceiveBufferSize = 4096;
                    await client.ConnectAsync("127.0.0.1", server.RespPort, token).ConfigureAwait(false);
                    for (int j = 0; j < i; j++)
                    {
                        await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes("GET " + key + "\r\n"), token).ConfigureAwait(false);
                        await Task.Delay(20, token).ConfigureAwait(false);
                    }
                    string last = i % 2 == 0 ? script : "MULTI\r\n" + script + "EXEC\r\n";
                    await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes("GET " + key + "\r\n" + last), token).ConfigureAwait(false);
                }
                await Task.Delay(1500, token).ConfigureAwait(false);
                Check.Equal(0L, await FieldAsync(other, "used_memory_vm_eval").ConfigureAwait(false), "memory of scripts while none runs");
                Check.Equal(":20000000\r\n", await other.CommandAsync("EVAL", "return #string.rep('x', 20000000)", "0").ConfigureAwait(false), "a script that needs memory");
                await CheckMemoryAsync(other).ConfigureAwait(false);
            }
            finally
            {
                foreach (TcpClient client in clients) client.Dispose();
            }
            await CheckFreeAsync(other, token).ConfigureAwait(false);
        }

        private static async Task HistoryAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(false, token).ConfigureAwait(false);
            string container = await ContainerAsync(server, token).ConfigureAwait(false);
            using (StringContent body = new StringContent("{\"Command\":\"EVAL\",\"Arguments\":[\"return string.rep('x', 20000)\",\"0\"]}", Encoding.UTF8, "application/json"))
            using (HttpResponseMessage reply = await server.Client.PostAsync("/v1.0/containers/" + container + "/command", body, token).ConfigureAwait(false))
            {
                Check.True((await reply.Content.ReadAsStringAsync(token).ConfigureAwait(false)).Length > 20000, "the reply");
            }
            string history = String.Empty;
            bool found = await TestWait.UntilAsync(async () =>
            {
                history = await server.Client.GetStringAsync("/v1.0/api/request-history", token).ConfigureAwait(false);
                return history.Contains("\"ResponseBodyBytes\":200", StringComparison.Ordinal);
            }, token).ConfigureAwait(false);
            Check.True(found, "the history has the size of the body: " + history.Substring(0, Math.Min(600, history.Length)));
        }

        private static async Task RespAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(false, token).ConfigureAwait(false);
            using RespPushClient other = await ConnectAsync(server, token).ConfigureAwait(false);
            byte[] request = Encoding.UTF8.GetBytes("EVAL \"" + Script + "\" 0\r\n");
            List<TcpClient> clients = new List<TcpClient>();
            try
            {
                for (int i = 0; i < Clients; i++)
                {
                    clients.Add(await SendAsync(server.RespPort, request, token).ConfigureAwait(false));
                    Check.Equal(":1\r\n", await other.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "a script next to unread replies");
                    await CheckMemoryAsync(other).ConfigureAwait(false);
                }
                // This one reads, with the memory full of replies that nobody reads.
                using TcpClient reader = await SendAsync(server.RespPort, request, token).ConfigureAwait(false);
                Check.True(await LengthAsync(reader, ReplyBytes, token).ConfigureAwait(false) >= ReplyBytes, "a client that reads gets all");
                await CheckClosedAsync(other, clients, token).ConfigureAwait(false);
            }
            finally
            {
                foreach (TcpClient client in clients) client.Dispose();
            }
            await CheckFreeAsync(other, token).ConfigureAwait(false);
        }

        private static async Task SubscriberAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(false, token).ConfigureAwait(false);
            using RespPushClient other = await ConnectAsync(server, token).ConfigureAwait(false);
            using TcpClient client = new TcpClient();
            client.ReceiveBufferSize = 4096;
            await client.ConnectAsync("127.0.0.1", server.RespPort, token).ConfigureAwait(false);
            await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes("HELLO 3\r\nSUBSCRIBE unread\r\nEVAL \"" + Script + "\" 0\r\nPING done\r\n"), token).ConfigureAwait(false);
            Check.True(await TestWait.UntilAsync(async () => await FieldAsync(other, "script_unread_reply_bytes").ConfigureAwait(false) >= ReplyBytes, token).ConfigureAwait(false), "counted");
            await Task.Delay(300, token).ConfigureAwait(false);
            Check.True(await FieldAsync(other, "script_unread_reply_bytes").ConfigureAwait(false) >= ReplyBytes, "still counted while it waits in the queue");
            Check.True(await LengthAsync(client, ReplyBytes, token).ConfigureAwait(false) >= ReplyBytes, "the reply");
            await CheckFreeAsync(other, token).ConfigureAwait(false);
        }

        private static async Task RestAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(false, token).ConfigureAwait(false);
            string container = await ContainerAsync(server, token).ConfigureAwait(false);
            string body = "{\"Command\":\"EVAL\",\"Arguments\":[\"" + Script + "\",\"0\"]}";
            byte[] request = Encoding.ASCII.GetBytes("POST /v1.0/containers/" + container + "/command HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/json\r\nContent-Length: "
                + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n" + body);
            int port = new Uri(server.BaseUrl).Port;
            using RespPushClient other = await ConnectAsync(server, token).ConfigureAwait(false);
            List<TcpClient> clients = new List<TcpClient>();
            try
            {
                for (int i = 0; i < Clients; i++)
                {
                    clients.Add(await SendAsync(port, request, token).ConfigureAwait(false));
                    Check.Equal(":1\r\n", await other.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "a script next to unread replies");
                    await CheckMemoryAsync(other).ConfigureAwait(false);
                }
                using TcpClient reader = await SendAsync(port, request, token).ConfigureAwait(false);
                Check.True(await LengthAsync(reader, ReplyBytes, token).ConfigureAwait(false) >= ReplyBytes, "a client that reads gets all");
                await CheckClosedAsync(other, clients, token).ConfigureAwait(false);
            }
            finally
            {
                foreach (TcpClient client in clients) client.Dispose();
            }
            await CheckFreeAsync(other, token).ConfigureAwait(false);
        }

        private static async Task WebsocketAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, token).ConfigureAwait(false);
            string container = await ContainerAsync(server, token).ConfigureAwait(false);
            using RespPushClient other = await ConnectAsync(server, token).ConfigureAwait(false);
            List<ClientWebSocket> sockets = new List<ClientWebSocket>();
            try
            {
                for (int i = 0; i < 8; i++)
                {
                    ClientWebSocket socket = await AnalyticsTestApi.WebsocketAsync(server, token).ConfigureAwait(false);
                    sockets.Add(socket);
                    string request = "{\"RequestId\":\"r\",\"Operation\":\"Command\",\"Container\":\"" + container + "\",\"Body\":{\"Command\":\"EVAL\",\"Arguments\":[\"" + Script + "\",\"0\"]}}";
                    await socket.SendAsync(Encoding.UTF8.GetBytes(request), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
                    long expected = i == 0 ? ReplyBytes : 1;
                    Check.True(await TestWait.UntilAsync(async () => await FieldAsync(other, "script_unread_reply_bytes").ConfigureAwait(false) >= expected, token).ConfigureAwait(false), "counted");
                    await CheckMemoryAsync(other).ConfigureAwait(false);
                }
                Check.True(await TestWait.UntilAsync(async () => await FieldAsync(other, "script_unread_replies_closed").ConfigureAwait(false) >= 5, token).ConfigureAwait(false), "connections are closed");
                await CheckMemoryAsync(other).ConfigureAwait(false);
                Check.Equal(":1\r\n", await other.CommandAsync("EVAL", "return 1", "0").ConfigureAwait(false), "a script next to unread replies");
            }
            finally
            {
                foreach (ClientWebSocket socket in sockets)
                {
                    socket.Abort();
                    socket.Dispose();
                }
            }
            await CheckFreeAsync(other, token).ConfigureAwait(false);
        }

        private static Task<RestTestServer> StartAsync(bool websocket, CancellationToken token)
        {
            return RestTestServer.StartAsync(TestTarget.Current, false, true, websocket, false, settings =>
            {
                settings.Resp.Scripting.MaxTotalMemoryBytes = 64L * MiB;
                settings.Resp.Scripting.AllowOnCommandInterface = true;
            }, token);
        }

        private static Task<RespPushClient> ConnectAsync(RestTestServer server, CancellationToken token)
        {
            return RespPushClient.ConnectAsync(server.RespPort, token);
        }

        private static async Task<string> ContainerAsync(RestTestServer server, CancellationToken token)
        {
            string container = "unread" + Guid.NewGuid().ToString("N").Substring(0, 8);
            using (StringContent body = new StringContent("{\"Name\":\"" + container + "\"}", Encoding.UTF8, "application/json"))
            using (HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", body, token).ConfigureAwait(false))
            {
                created.EnsureSuccessStatusCode();
            }
            return container;
        }

        private static async Task<long> FieldAsync(RespPushClient client, string name)
        {
            string info = await client.CommandAsync("INFO", "memory").ConfigureAwait(false);
            int at = info.IndexOf(name + ":", StringComparison.Ordinal);
            Check.True(at >= 0, "INFO has " + name);
            int start = at + name.Length + 1;
            return Int64.Parse(info.Substring(start, info.IndexOf('\r', start) - start), CultureInfo.InvariantCulture);
        }

        private static async Task CheckMemoryAsync(RespPushClient client)
        {
            long bytes = await FieldAsync(client, "script_unread_reply_bytes").ConfigureAwait(false);
            Check.True(bytes <= 64L * MiB, "unread replies take " + bytes.ToString(CultureInfo.InvariantCulture) + " bytes");
        }

        private static async Task CheckFreeAsync(RespPushClient client, CancellationToken token)
        {
            Check.True(await TestWait.UntilAsync(async () => await FieldAsync(client, "script_unread_reply_bytes").ConfigureAwait(false) == 0, token).ConfigureAwait(false), "the memory is free again");
        }

        private static async Task CheckClosedAsync(RespPushClient info, List<TcpClient> clients, CancellationToken token)
        {
            long closed = await FieldAsync(info, "script_unread_replies_closed").ConfigureAwait(false);
            Check.True(closed >= Clients - 8, "connections closed: " + closed.ToString(CultureInfo.InvariantCulture));
            int cut = 0;
            foreach (TcpClient client in clients)
            {
                if (await LengthAsync(client, ReplyBytes, token).ConfigureAwait(false) < ReplyBytes) cut++;
            }
            // Those that read in the end get all, unless they were closed.
            Check.Equal(closed, (long)cut, "clients that got a part");
        }

        private static async Task<TcpClient> SendAsync(int port, byte[] request, CancellationToken token)
        {
            TcpClient client = new TcpClient();
            client.ReceiveBufferSize = 4096;
            await client.ConnectAsync("127.0.0.1", port, token).ConfigureAwait(false);
            await client.GetStream().WriteAsync(request, token).ConfigureAwait(false);
            Check.True(await TestWait.UntilAsync(() => Task.FromResult(client.Available > 11), token).ConfigureAwait(false), "a long reply begins");
            return client;
        }

        private static async Task<long> LengthAsync(TcpClient client, long enough, CancellationToken token)
        {
            byte[] buffer = new byte[65536];
            long length = 0;
            using CancellationTokenSource patience = CancellationTokenSource.CreateLinkedTokenSource(token);
            patience.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                while (length < enough)
                {
                    int read = await client.GetStream().ReadAsync(buffer, patience.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    length += read;
                }
            }
            catch (IOException)
            {
                return length;
            }
            return length;
        }

        #endregion
    }
}
