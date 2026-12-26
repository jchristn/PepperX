namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A stand-in PepperX node on one address that answers every request as a file write or commit with its own write verifier,
    /// after a pause, so that parallel calls need a connection each. Several can share a port on different addresses.
    /// </summary>
    public sealed class FakeFileNode : IDisposable
    {
        /// <summary>
        /// Requests answered.
        /// </summary>
        public int Requests
        {
            get
            {
                return Volatile.Read(ref _Requests);
            }
        }

        /// <summary>
        /// The <c>Host</c> header of the last request, or null before the first.
        /// </summary>
        public string? LastHost { get; private set; } = null;

        private const int _PauseMs = 20;
        private readonly TcpListener _Listener;
        private readonly string _Verifier;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private int _Requests = 0;
        private bool _Disposed = false;

        /// <summary>
        /// Start the node.
        /// </summary>
        /// <param name="address">Address to listen on.</param>
        /// <param name="port">Port to listen on.</param>
        /// <param name="verifier">The write verifier it answers with.</param>
        public FakeFileNode(IPAddress address, int port, string verifier)
        {
            _Verifier = verifier;
            _Listener = new TcpListener(address, port);
            _Listener.Start();
            _ = AcceptAsync();
        }

        /// <summary>
        /// Stop the node and close its connections.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Stop.Cancel();
            _Listener.Stop();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_Stop.IsCancellationRequested) _ = ServeAsync(await _Listener.AcceptTcpClientAsync(_Stop.Token).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is SocketException || ex is ObjectDisposedException)
            {
                // Stopped.
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            using (StreamReader reader = new StreamReader(client.GetStream(), Encoding.Latin1))
            {
                try
                {
                    while (await reader.ReadLineAsync(_Stop.Token).ConfigureAwait(false) != null)
                    {
                        int length = 0;
                        string? line;
                        while (!String.IsNullOrEmpty(line = await reader.ReadLineAsync(_Stop.Token).ConfigureAwait(false)))
                        {
                            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = Int32.Parse(line.Substring(15).Trim(), CultureInfo.InvariantCulture);
                            if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) LastHost = line.Substring(5).Trim();
                        }

                        if (length > 0) await reader.ReadBlockAsync(new char[length].AsMemory(), _Stop.Token).ConfigureAwait(false);
                        await Task.Delay(_PauseMs, _Stop.Token).ConfigureAwait(false);
                        Interlocked.Increment(ref _Requests);
                        string body = "{\"ObjectId\":1,\"WriteVerifier\":\"" + _Verifier + "\"}";
                        byte[] answer = Encoding.Latin1.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n" + body);
                        await client.GetStream().WriteAsync(answer, _Stop.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is IOException || ex is ObjectDisposedException)
                {
                    // The client or the node went away.
                }
            }
        }
    }
}
