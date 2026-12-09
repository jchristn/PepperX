namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Buffers;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Resp;
    using RedisResp;

    /// <summary>
    /// The RESP TCP listener: accepts connections, reads an optional PROXY protocol v2 header from trusted proxies,
    /// and parses requests straight from a pooled receive buffer with <see cref="RespRequestReader"/>. The rest of a
    /// large bulk string is received straight into its argument.
    /// </summary>
    /// <remarks>
    /// Replaces RedisRespServer's listener on the hot path (REDIS_PERFORMANCE_COMPARISON.md, gaps G-P1 to G-P3).
    /// That listener copied every received byte into a <c>List&lt;byte&gt;</c>, decoded the whole pending buffer to a
    /// Latin-1 string after every read, and re-parsed it with substrings, so a 64 KiB value arriving in 4 KiB reads
    /// cost quadratic time, and each argument was later encoded back to bytes. Here each argument is copied once.
    /// </remarks>
    public sealed class RespConnectionListener : IDisposable
    {
        #region Public-Members

        /// <summary>Called when a connection is accepted, before its first request.</summary>
        public Action<RespConnection>? Connected { get; set; } = null;

        /// <summary>Called once when a connection ends, from either side.</summary>
        public Action<RespConnection>? Disconnected { get; set; } = null;

        /// <summary>Called for each request, in arrival order, from the connection's read loop. Arguments: connection, request, request size in bytes.</summary>
        public Action<RespConnection, List<byte[]>, long>? Request { get; set; } = null;

        /// <summary>
        /// Called on the read loop after the requests of one read have been passed to <see cref="Request"/>: the
        /// moment to run them, so a pipeline's replies can leave in one write.
        /// </summary>
        public Action<RespConnection>? RequestsParsed { get; set; } = null;

        /// <summary>
        /// Called when a request is malformed, from the connection's read loop, which then stops reading. The handler
        /// answers with the error after the replies to earlier requests and closes the connection; without a handler
        /// the listener writes the error and closes at once.
        /// </summary>
        public Action<RespConnection, string>? ProtocolError { get; set; } = null;

        /// <summary>Optional log sink.</summary>
        public Action<string>? Log { get; set; } = null;

        #endregion

        #region Private-Members

        private const int InitialBufferBytes = 16 * 1024;
        private const int RetainedBufferBytes = 64 * 1024;

        // The rest of a bulk string at least this long is received straight into its argument; a shorter rest is
        // received through the buffer, so its CRLF and the next requests come in the same read.
        private const int DirectReceiveBytes = 8 * 1024;

        private readonly int _Port;
        private readonly ProxyProtocolSettings _Proxy;
        private readonly ConcurrentDictionary<Guid, RespConnection> _Connections = new ConcurrentDictionary<Guid, RespConnection>();
        private TcpListener? _Listener;
        private CancellationTokenSource? _Cts;
        private volatile bool _Listening;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="port">TCP port.</param>
        /// <param name="proxy">PROXY protocol settings.</param>
        public RespConnectionListener(int port, ProxyProtocolSettings? proxy)
        {
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            _Port = port;
            _Proxy = proxy ?? new ProxyProtocolSettings();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start listening.
        /// </summary>
        public void Start()
        {
            if (_Listening) return;
            _Cts = new CancellationTokenSource();
            _Listener = new TcpListener(IPAddress.Any, _Port);
            _Listener.Start(512);
            _Listening = true;
            _ = Task.Run(() => AcceptLoopAsync(_Cts.Token));
        }

        /// <summary>
        /// Stop listening and close every connection.
        /// </summary>
        public void Stop()
        {
            if (!_Listening) return;
            _Listening = false;
            try { _Cts?.Cancel(); } catch (ObjectDisposedException) { }
            try { _Listener?.Stop(); } catch (Exception) { }
            foreach (Guid guid in new List<Guid>(_Connections.Keys)) Disconnect(guid);
        }

        /// <summary>
        /// Find a live connection.
        /// </summary>
        /// <param name="guid">Connection id.</param>
        /// <returns>The connection, or null.</returns>
        public RespConnection? Find(Guid guid)
        {
            return _Connections.TryGetValue(guid, out RespConnection? c) ? c : null;
        }

        /// <summary>
        /// Close a connection. <see cref="Disconnected"/> runs once, here or when its read loop ends.
        /// </summary>
        /// <param name="guid">Connection id.</param>
        /// <returns>True when the connection was live.</returns>
        public bool Disconnect(Guid guid)
        {
            if (!_Connections.TryRemove(guid, out RespConnection? c)) return false;
            try { c.TcpClient.Close(); } catch (Exception) { }
            c.MarkClosed();
            RaiseDisconnected(c);
            return true;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Stop();
            _Cts?.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task AcceptLoopAsync(CancellationToken token)
        {
            while (_Listening && !token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _Listener!.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (_Listening) Log?.Invoke("accept failed: " + ex.Message);
                    continue;
                }
                _ = Task.Run(() => ServeAsync(client, token));
            }
        }

        private async Task ServeAsync(TcpClient client, CancellationToken token)
        {
            RespConnection? connection = null;
            byte[] initial = Array.Empty<byte>();
            try
            {
                // Replies are written as whole frames by the command pump; Nagle would only delay them.
                client.NoDelay = true;
                IPEndPoint? remote = client.Client.RemoteEndPoint as IPEndPoint;
                IPEndPoint? local = client.Client.LocalEndPoint as IPEndPoint;

                if (_Proxy.Enabled && remote != null && _Proxy.IsTrusted(remote.Address))
                {
                    ProxyProtocolReadResult result;
                    try
                    {
                        result = await ProxyProtocolReader.ReadAsync(client.GetStream(), _Proxy.HeaderTimeoutMs, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Log?.Invoke("closing connection from " + remote + ": " + ex.Message);
                        client.Dispose();
                        return;
                    }
                    if (result.Closed)
                    {
                        client.Dispose();
                        return;
                    }
                    if (result.Header != null)
                    {
                        if (result.Header.SourceEndPoint != null) remote = result.Header.SourceEndPoint;
                        if (result.Header.DestinationEndPoint != null) local = result.Header.DestinationEndPoint;
                    }
                    initial = result.Remaining ?? Array.Empty<byte>();
                }

                connection = new RespConnection(Guid.NewGuid(), client, remote, local);
                _Connections[connection.Guid] = connection;
                Connected?.Invoke(connection);
                await ReadLoopAsync(connection, initial, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException || ex is OperationCanceledException)
            {
                // The client went away or the listener stopped.
            }
            catch (Exception ex)
            {
                Log?.Invoke("connection failed: " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                if (connection != null)
                {
                    if (_Connections.TryRemove(connection.Guid, out RespConnection? _)) RaiseDisconnected(connection);
                    connection.MarkClosed();
                }
                try { client.Dispose(); } catch (Exception) { }
            }
        }

        private async Task ReadLoopAsync(RespConnection connection, byte[] initial, CancellationToken token)
        {
            Socket socket = connection.TcpClient.Client;
            RespRequestReader reader = new RespRequestReader();
            byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(InitialBufferBytes, initial.Length));
            int start = 0;
            int end = 0;
            try
            {
                if (initial.Length > 0)
                {
                    Buffer.BlockCopy(initial, 0, buffer, 0, initial.Length);
                    end = initial.Length;
                }

                while (_Listening)
                {
                    {
                        // Parse every complete request in the buffer, in order, then run them.
                        bool parsed = false;
                        while (start < end)
                        {
                            RespParseStatusEnum status = reader.TryRead(
                                new ReadOnlySpan<byte>(buffer, start, end - start),
                                out List<byte[]>? args, out int consumed, out string? error);
                            if (status == RespParseStatusEnum.Error)
                            {
                                // As Redis does: answer with the protocol error, after every earlier reply, and close.
                                if (parsed) RequestsParsed?.Invoke(connection);
                                if (ProtocolError != null)
                                {
                                    ProtocolError(connection, error ?? "Protocol error");
                                    await Task.WhenAny(connection.Closed, Task.Delay(TimeSpan.FromSeconds(30), token)).ConfigureAwait(false);
                                }
                                else
                                {
                                    byte[] reply = Encoding.ASCII.GetBytes("-ERR " + error + "\r\n");
                                    try { await socket.SendAsync(reply, SocketFlags.None, token).ConfigureAwait(false); } catch (Exception) { }
                                }
                                return;
                            }
                            start += consumed;
                            if (status == RespParseStatusEnum.Incomplete) break;
                            if (args!.Count > 0)
                            {
                                Request?.Invoke(connection, args, reader.RequestBytes);
                                parsed = true;
                            }
                        }
                        if (parsed) RequestsParsed?.Invoke(connection);
                        if (start == end)
                        {
                            start = 0;
                            end = 0;
                            if (buffer.Length > RetainedBufferBytes)
                            {
                                // Do not hold a large request's buffer for the life of an idle connection.
                                ArrayPool<byte>.Shared.Return(buffer);
                                buffer = ArrayPool<byte>.Shared.Rent(InitialBufferBytes);
                            }
                        }
                    }

                    int read;
                    if (start == end && reader.PendingBulk.Length >= DirectReceiveBytes)
                    {
                        // The rest of a large bulk string goes from the socket straight into its argument, which the
                        // reader allocated at its final size: no receive buffer grows to the value's size and no copy
                        // is made out of one. Its CRLF, and whatever follows, arrive through the buffer.
                        read = await socket.ReceiveAsync(reader.PendingBulk, SocketFlags.None, token).ConfigureAwait(false);
                        if (read == 0) return;
                        reader.AdvanceBulk(read);
                        continue;
                    }

                    // Make room: slide the unread bytes to the front, and grow only when the buffer is full of them.
                    // The reader takes every byte of a bulk string as it arrives, so only a length line or an inline
                    // command (each bounded by the reader) can be pending here.
                    int pending = end - start;
                    if (pending == buffer.Length)
                    {
                        if (buffer.Length > RespRequestParser.MaxInlineBytes) return;
                        byte[] grown = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                        Buffer.BlockCopy(buffer, start, grown, 0, pending);
                        ArrayPool<byte>.Shared.Return(buffer);
                        buffer = grown;
                        start = 0;
                        end = pending;
                    }
                    else if (end == buffer.Length || (start > 0 && buffer.Length - end < 512))
                    {
                        Buffer.BlockCopy(buffer, start, buffer, 0, pending);
                        start = 0;
                        end = pending;
                    }

                    read = await socket.ReceiveAsync(new Memory<byte>(buffer, end, buffer.Length - end), SocketFlags.None, token).ConfigureAwait(false);
                    if (read == 0) return;
                    end += read;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private void RaiseDisconnected(RespConnection connection)
        {
            try
            {
                Disconnected?.Invoke(connection);
            }
            catch (Exception ex)
            {
                Log?.Invoke("disconnect handler failed: " + ex.Message);
            }
        }

        #endregion
    }
}
