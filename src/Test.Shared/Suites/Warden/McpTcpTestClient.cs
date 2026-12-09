namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A raw MCP over TCP client for tests: sends JSON-RPC messages with <c>Content-Length</c> framing or as
    /// newline-delimited JSON, reads whole messages, and answers the server's keepalive pings while it waits for a reply.
    /// Every message read is kept in <see cref="Seen"/> so a test can check that no frame leaks a backend name.
    /// </summary>
    public sealed class McpTcpTestClient : IDisposable
    {
        /// <summary>
        /// What <see cref="ReadAsync"/> returns when the server closed the connection.
        /// </summary>
        public const string Closed = "(closed)";

        /// <summary>
        /// Whether messages are newline-delimited instead of Content-Length framed.
        /// </summary>
        public bool Newline { get; }

        /// <summary>
        /// How long to wait for a message. Default 15 seconds.
        /// </summary>
        public TimeSpan ReplyTimeout { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Every message read, in order.
        /// </summary>
        public List<string> Seen { get; } = new List<string>();

        /// <summary>
        /// Server pings answered while waiting for replies.
        /// </summary>
        public int PingsAnswered { get; private set; } = 0;

        private readonly TcpClient _Tcp;
        private readonly NetworkStream _Stream;
        private byte[] _Buffer = new byte[65536];
        private int _Start = 0;
        private int _End = 0;

        private McpTcpTestClient(TcpClient tcp, bool newline)
        {
            _Tcp = tcp;
            _Stream = tcp.GetStream();
            Newline = newline;
        }

        /// <summary>
        /// Connect.
        /// </summary>
        /// <param name="port">Port on 127.0.0.1.</param>
        /// <param name="newline">Use newline-delimited JSON instead of Content-Length framing.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client.</returns>
        public static async Task<McpTcpTestClient> ConnectAsync(int port, bool newline, CancellationToken token)
        {
            TcpClient tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port, token).ConfigureAwait(false);
            tcp.NoDelay = true;
            return new McpTcpTestClient(tcp, newline);
        }

        /// <summary>
        /// Send one message (or batch) in this client's framing.
        /// </summary>
        /// <param name="json">The JSON text.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task SendAsync(string json, CancellationToken token)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            if (Newline)
            {
                await _Stream.WriteAsync(body, token).ConfigureAwait(false);
                await _Stream.WriteAsync(new byte[] { (byte)'\n' }, token).ConfigureAwait(false);
            }
            else
            {
                byte[] header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
                await _Stream.WriteAsync(header, token).ConfigureAwait(false);
                await _Stream.WriteAsync(body, token).ConfigureAwait(false);
            }

            await _Stream.FlushAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Send raw bytes, unframed.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task SendRawAsync(byte[] bytes, CancellationToken token)
        {
            await _Stream.WriteAsync(bytes, token).ConfigureAwait(false);
            await _Stream.FlushAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Send a message and read until the reply that carries the given ID (an object with that <c>id</c>, or an array
        /// containing it), answering server pings on the way.
        /// </summary>
        /// <param name="json">The message.</param>
        /// <param name="id">The reply's ID as JSON (<c>5</c>, or <c>"a"</c> with quotes).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply text, or <see cref="Closed"/>.</returns>
        public async Task<string> CallAsync(string json, string id, CancellationToken token)
        {
            await SendAsync(json, token).ConfigureAwait(false);
            return await ReplyAsync(id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read until the reply that carries the given ID, answering server pings on the way.
        /// </summary>
        /// <param name="id">The reply's ID as JSON.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply text, or <see cref="Closed"/>.</returns>
        public async Task<string> ReplyAsync(string id, CancellationToken token)
        {
            while (true)
            {
                string message = await ReadAsync(token).ConfigureAwait(false);
                if (message == Closed) return message;
                using (JsonDocument doc = JsonDocument.Parse(message))
                {
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement item in root.EnumerateArray())
                        {
                            JsonElement itemId;
                            if (item.TryGetProperty("id", out itemId) && itemId.GetRawText() == id) return message;
                        }

                        continue;
                    }

                    JsonElement method;
                    JsonElement messageId;
                    bool hasId = root.TryGetProperty("id", out messageId);
                    if (root.TryGetProperty("method", out method))
                    {
                        if (hasId && method.GetString() == "ping")
                        {
                            PingsAnswered++;
                            await SendAsync("{\"jsonrpc\":\"2.0\",\"id\":" + messageId.GetRawText() + ",\"result\":{}}", token).ConfigureAwait(false);
                        }

                        continue;
                    }

                    if (hasId && messageId.GetRawText() == id) return message;
                }
            }
        }

        /// <summary>
        /// Read the next whole message.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The message text, or <see cref="Closed"/> when the server closed the connection.</returns>
        /// <exception cref="TimeoutException">Nothing arrived within <see cref="ReplyTimeout"/>.</exception>
        public async Task<string> ReadAsync(CancellationToken token)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(ReplyTimeout);
                while (true)
                {
                    string? message = TryTake();
                    if (message != null)
                    {
                        Seen.Add(message);
                        return message;
                    }

                    if (_End == _Buffer.Length)
                    {
                        byte[] grown = new byte[_Buffer.Length * 2];
                        Buffer.BlockCopy(_Buffer, _Start, grown, 0, _End - _Start);
                        _End -= _Start;
                        _Start = 0;
                        _Buffer = grown;
                    }

                    int read;
                    try
                    {
                        read = await _Stream.ReadAsync(_Buffer.AsMemory(_End, _Buffer.Length - _End), limit.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        throw new TimeoutException("No MCP message within " + ReplyTimeout.TotalSeconds + " seconds.");
                    }
                    catch (IOException)
                    {
                        return Closed;
                    }

                    if (read == 0) return Closed;
                    _End += read;
                }
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Stream.Dispose();
            _Tcp.Dispose();
        }

        private string? TryTake()
        {
            if (_Start == _End)
            {
                _Start = 0;
                _End = 0;
                return null;
            }

            if (Newline)
            {
                int newline = Array.IndexOf(_Buffer, (byte)'\n', _Start, _End - _Start);
                if (newline < 0) return null;
                string line = Encoding.UTF8.GetString(_Buffer, _Start, newline - _Start).TrimEnd('\r');
                _Start = newline + 1;
                return line;
            }

            string text = Encoding.ASCII.GetString(_Buffer, _Start, Math.Min(_End - _Start, 1024));
            int headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd < 0) return null;
            int length = -1;
            foreach (string line in text.Substring(0, headerEnd).Split("\r\n"))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = Int32.Parse(line.Substring(15).Trim(), CultureInfo.InvariantCulture);
            }

            if (length < 0) throw new InvalidDataException("A frame without Content-Length: " + text);
            int bodyStart = _Start + headerEnd + 4;
            if (_End - bodyStart < length)
            {
                if (bodyStart + length > _Buffer.Length)
                {
                    byte[] grown = new byte[Math.Max(_Buffer.Length * 2, headerEnd + 4 + length)];
                    Buffer.BlockCopy(_Buffer, _Start, grown, 0, _End - _Start);
                    _End -= _Start;
                    _Start = 0;
                    _Buffer = grown;
                }

                return null;
            }

            string body = Encoding.UTF8.GetString(_Buffer, bodyStart, length);
            _Start = bodyStart + length;
            return body;
        }
    }
}
