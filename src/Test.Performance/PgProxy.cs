namespace Test.Performance
{
    using System;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Serialization;

    /// <summary>
    /// A TCP proxy in front of PostgreSQL that counts round trips and statements. It is how the script benchmark knows
    /// what a call costs in round trips, without a change to the node or to PostgreSQL. A connection to its second port
    /// gets the counts as one JSON document.
    /// </summary>
    public static class PgProxy
    {
        #region Public-Methods

        /// <summary>
        /// Run until canceled.
        /// </summary>
        /// <param name="options">Options: <c>Resp</c> is the address to listen on (<c>*:port</c> for all), <c>Upstream</c>
        /// the PostgreSQL server, <c>Counter</c> the address that answers with the counts.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>0.</returns>
        public static async Task<int> RunAsync(PerfOptions options, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (options.Resp == null || options.Upstream == null || options.Counter == null)
            {
                Console.WriteLine("--mode pg-proxy needs --resp, --upstream, and --counter.");
                return 2;
            }
            BenchTarget.ParseEndpoint(options.Upstream, out string host, out int port);
            PgProxyCounters counters = new PgProxyCounters();
            using (TcpListener data = Listener(options.Resp))
            using (TcpListener control = Listener(options.Counter))
            {
                data.Start();
                control.Start();
                Console.WriteLine("Counting PostgreSQL round trips: " + options.Resp + " to " + options.Upstream + ", counts on " + options.Counter);
                Task answers = AnswerAsync(control, counters, token);
                while (!token.IsCancellationRequested)
                {
                    Socket client = await data.AcceptSocketAsync(token).ConfigureAwait(false);
                    _ = Task.Run(() => ForwardAsync(client, host, port, counters, token), CancellationToken.None);
                }
                await answers.ConfigureAwait(false);
            }
            return 0;
        }

        /// <summary>
        /// Read the counts of a running proxy.
        /// </summary>
        /// <param name="endpoint">The address that answers with the counts, host:port.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The counts.</returns>
        public static async Task<PgProxySnapshot> ReadAsync(string endpoint, CancellationToken token = default)
        {
            BenchTarget.ParseEndpoint(endpoint, out string host, out int port);
            using (TcpClient client = new TcpClient())
            {
                await client.ConnectAsync(host, port, token).ConfigureAwait(false);
                using (System.IO.StreamReader reader = new System.IO.StreamReader(client.GetStream(), Encoding.UTF8))
                {
                    return new PepperXSerializer().DeserializeJson<PgProxySnapshot>(await reader.ReadToEndAsync(token).ConfigureAwait(false));
                }
            }
        }

        #endregion

        #region Private-Methods

        private static TcpListener Listener(string endpoint)
        {
            BenchTarget.ParseEndpoint(endpoint, out string host, out int port);
            return new TcpListener(host == "*" ? IPAddress.Any : IPAddress.Parse(host), port);
        }

        private static async Task AnswerAsync(TcpListener listener, PgProxyCounters counters, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                using (Socket socket = await listener.AcceptSocketAsync(token).ConfigureAwait(false))
                {
                    try
                    {
                        byte[] json = Encoding.UTF8.GetBytes(new PepperXSerializer().SerializeJson(counters.Snapshot()) ?? "{}");
                        await SendAsync(socket, json, token).ConfigureAwait(false);
                        socket.Shutdown(SocketShutdown.Both);
                    }
                    catch (SocketException)
                    {
                        // A reader that went away does not stop the proxy.
                    }
                }
            }
        }

        private static async Task ForwardAsync(Socket client, string host, int port, PgProxyCounters counters, CancellationToken token)
        {
            using (client)
            using (Socket server = new Socket(SocketType.Stream, ProtocolType.Tcp))
            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                try
                {
                    client.NoDelay = true;
                    server.NoDelay = true;
                    await server.ConnectAsync(host, port, token).ConfigureAwait(false);
                    PgProxyTurn turn = new PgProxyTurn();
                    PgMessageParser parser = new PgMessageParser(counters);
                    Task up = PumpAsync(client, server, data =>
                    {
                        if (turn.Take()) counters.RoundTrip();
                        parser.Feed(data.Span);
                    }, stop.Token);
                    Task down = PumpAsync(server, client, data => turn.Give(), stop.Token);
                    await Task.WhenAny(up, down).ConfigureAwait(false);
                    stop.Cancel();
                    await Task.WhenAll(up, down).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Connection ended: " + ex.Message);
                }
            }
        }

        private static async Task PumpAsync(Socket from, Socket to, Action<ReadOnlyMemory<byte>> seen, CancellationToken token)
        {
            byte[] buffer = new byte[65536];
            while (true)
            {
                int read = await from.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, token).ConfigureAwait(false);
                if (read <= 0) return;
                ReadOnlyMemory<byte> data = new ReadOnlyMemory<byte>(buffer, 0, read);
                seen(data);
                await SendAsync(to, data, token).ConfigureAwait(false);
            }
        }

        private static async Task SendAsync(Socket socket, ReadOnlyMemory<byte> data, CancellationToken token)
        {
            while (data.Length > 0)
            {
                int sent = await socket.SendAsync(data, SocketFlags.None, token).ConfigureAwait(false);
                data = data.Slice(sent);
            }
        }

        #endregion
    }
}
