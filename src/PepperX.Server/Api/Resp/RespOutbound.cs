namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Concurrent;
    using System.Diagnostics;
    using System.IO;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// One connection's output. Until the connection first receives a pub/sub message (or subscribes), replies are
    /// written straight to the socket by the command pump. From then on every frame, replies and pushes alike,
    /// goes through one ordered queue drained by a writer task, so a publisher never waits on a slow subscriber and
    /// frames never interleave. Queued bytes are bounded like Redis's pub/sub output buffer limit: a connection
    /// over <see cref="LimitBytes"/> is disconnected.
    /// </summary>
    internal sealed class RespOutbound : IReplyReceiver
    {
        #region Internal-Members

        /// <summary>
        /// The lock that orders a subscription with its confirmation frame against concurrent deliveries.
        /// </summary>
        internal object Sync => _Sync;

        /// <summary>
        /// Bytes queued and not yet written.
        /// </summary>
        internal long PendingBytes => Interlocked.Read(ref _PendingBytes);

        /// <summary>
        /// Most queued bytes before the connection is closed.
        /// </summary>
        internal long LimitBytes { get; set; } = 33554432L;

        /// <summary>
        /// Whether output goes through the queue.
        /// </summary>
        internal bool IsQueued => Volatile.Read(ref _Queued) != 0;

        /// <summary>
        /// Whether the connection was closed for exceeding the limit.
        /// </summary>
        internal bool Overflowed => Volatile.Read(ref _Overflowed) != 0;

        /// <inheritdoc />
        public string Label { get; }

        /// <inheritdoc />
        public TimeSpan SinceProgress => Stopwatch.GetElapsedTime(Volatile.Read(ref _Progress));

        /// <inheritdoc />
        public long SentBytes => Interlocked.Read(ref _Written) - Interlocked.Read(ref _TrackedFrom);

        /// <inheritdoc />
        public bool ReportsProgress => true;

        /// <inheritdoc />
        public long MessageBytes => 0;

        /// <summary>
        /// Largest write the queued writer makes when it joins queued frames. Clamped to 1 KiB to 4 MiB. Default 64 KiB.
        /// </summary>
        internal int CoalesceBytes
        {
            get
            {
                return _CoalesceBytes;
            }
            set
            {
                _CoalesceBytes = Math.Clamp(value, 1024, 4194304);
            }
        }

        #endregion

        #region Private-Members

        private readonly Func<TcpClient?> _Resolve;
        private readonly Action _Disconnect;
        private readonly Action<string>? _Log;
        private readonly object _Sync = new object();
        private readonly SemaphoreSlim _WriteGate = new SemaphoreSlim(1, 1);
        private readonly ConcurrentQueue<byte[]> _Queue = new ConcurrentQueue<byte[]>();
        private readonly SemaphoreSlim _Signal = new SemaphoreSlim(0);
        private TcpClient? _Client;
        private long _PendingBytes;
        private int _Queued;
        private int _Overflowed;
        private int _Closed;
        private int _CoalesceBytes = 65536;
        // While a script's reply is sent, each part of this size shows that the client reads.
        private const int _TrackedBytes = 65536;
        private volatile bool _Tracks = false;
        private long _Progress = 0;
        private long _TrackedFrom = 0;
        private long _Written = 0;
        private long _Enqueued = 0;
        private long _Dequeued = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="resolve">Returns the connection's socket.</param>
        /// <param name="disconnect">Closes the connection.</param>
        /// <param name="label">Name of the connection for the log.</param>
        /// <param name="log">Optional debug log.</param>
        internal RespOutbound(Func<TcpClient?> resolve, Action disconnect, string label, Action<string>? log)
        {
            Label = label ?? throw new ArgumentNullException(nameof(label));
            _Resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
            _Disconnect = disconnect ?? throw new ArgumentNullException(nameof(disconnect));
            _Log = log;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Write a reply from the command pump: straight to the socket, or behind earlier queued frames.
        /// </summary>
        /// <param name="bytes">Frame bytes.</param>
        internal void Write(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return;
            if (IsQueued)
            {
                lock (_Sync) Enqueue(bytes);
                return;
            }
            WriteNow(bytes);
        }

        /// <summary>
        /// Write replies from the command pump (several replies to a pipeline at once): straight to the socket, or
        /// copied behind earlier queued frames.
        /// </summary>
        /// <param name="bytes">Frame bytes; only read during the call.</param>
        internal void Write(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length == 0) return;
            if (IsQueued)
            {
                byte[] copy = bytes.ToArray();
                lock (_Sync) Enqueue(copy);
                return;
            }
            WriteNow(bytes);
        }

        /// <summary>
        /// Switch to queued output (idempotent). Call under <see cref="Sync"/> before registering a subscription.
        /// </summary>
        internal void EnableQueue()
        {
            if (Interlocked.Exchange(ref _Queued, 1) != 0) return;
            _ = Task.Run(WriterLoopAsync);
        }

        /// <summary>
        /// Queue a frame (caller holds <see cref="Sync"/> or does not need ordering against subscriptions).
        /// </summary>
        /// <param name="bytes">Frame bytes.</param>
        /// <returns>False when the connection is over its limit and is being closed.</returns>
        internal bool Enqueue(byte[] bytes)
        {
            if (Volatile.Read(ref _Closed) != 0 || Overflowed) return false;
            EnableQueue();
            long pending = Interlocked.Add(ref _PendingBytes, bytes.Length);
            if (pending > LimitBytes)
            {
                Interlocked.Add(ref _PendingBytes, -bytes.Length);
                if (Interlocked.Exchange(ref _Overflowed, 1) == 0)
                {
                    _Log?.Invoke("client output buffer over " + LimitBytes + " bytes; closing the connection");
                    PepperXTelemetry.PubSubDropped("output_buffer");
                    _ = Task.Run(_Disconnect);
                }
                return false;
            }
            Interlocked.Add(ref _Enqueued, bytes.Length);
            _Queue.Enqueue(bytes);
            _Signal.Release();
            return true;
        }

        /// <inheritdoc />
        public void StartTracking()
        {
            Interlocked.Exchange(ref _TrackedFrom, Interlocked.Read(ref _Written));
            Volatile.Write(ref _Progress, Stopwatch.GetTimestamp());
            _Tracks = true;
        }

        /// <inheritdoc />
        public void Disconnect()
        {
            _ = Task.Run(_Disconnect);
        }

        /// <summary>
        /// Wait until everything queued so far is written or the connection closes, and stop following what the client takes.
        /// </summary>
        /// <returns>Task.</returns>
        internal async Task EndTrackingAsync()
        {
            long last = Interlocked.Read(ref _Enqueued);
            while (Interlocked.Read(ref _Dequeued) < last && Volatile.Read(ref _Closed) == 0 && !Overflowed) await Task.Delay(5).ConfigureAwait(false);
            _Tracks = false;
        }

        /// <summary>
        /// Wait until queued frames are written (before closing on <c>QUIT</c>).
        /// </summary>
        /// <param name="timeout">Longest wait.</param>
        /// <returns>Task.</returns>
        internal async Task DrainAsync(TimeSpan timeout)
        {
            if (!IsQueued) return;
            DateTime until = DateTime.UtcNow + timeout;
            while ((PendingBytes > 0 || !_Queue.IsEmpty) && DateTime.UtcNow < until && Volatile.Read(ref _Closed) == 0)
            {
                await Task.Delay(2).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Stop the writer (the connection closed).
        /// </summary>
        internal void Close()
        {
            if (Interlocked.Exchange(ref _Closed, 1) != 0) return;
            _Signal.Release();
        }

        #endregion

        #region Private-Methods

        private void WriteNow(ReadOnlySpan<byte> bytes)
        {
            try
            {
                TcpClient? client = _Client ??= _Resolve();
                if (client == null || !client.Connected) return;

                // Small RESP replies interact badly with Nagle's algorithm plus delayed ACK, which stalls
                // request/response traffic by roughly 200ms per operation.
                if (!client.NoDelay) client.NoDelay = true;
                NetworkStream stream = client.GetStream();
                _WriteGate.Wait();
                try
                {
                    while (_Tracks && bytes.Length > _TrackedBytes)
                    {
                        stream.Write(bytes.Slice(0, _TrackedBytes));
                        Wrote(_TrackedBytes);
                        bytes = bytes.Slice(_TrackedBytes);
                    }
                    stream.Write(bytes);
                    Wrote(bytes.Length);
                }
                finally
                {
                    _WriteGate.Release();
                }
            }
            catch (Exception ex)
            {
                _Log?.Invoke("send failed: " + ex.Message);
            }
        }

        private void Wrote(int bytes)
        {
            Interlocked.Add(ref _Written, bytes);
            if (_Tracks) Volatile.Write(ref _Progress, Stopwatch.GetTimestamp());
        }

        private void Dequeued(int bytes)
        {
            Interlocked.Add(ref _PendingBytes, -bytes);
            Interlocked.Add(ref _Dequeued, bytes);
        }

        private async Task WriterLoopAsync()
        {
            // Frames queued while a write is in flight leave together in one write (a burst of pub/sub messages to
            // a subscriber), up to CoalesceBytes per write.
            byte[] batch = new byte[CoalesceBytes];
            while (true)
            {
                await _Signal.WaitAsync().ConfigureAwait(false);
                if (Volatile.Read(ref _Closed) != 0) return;
                if (!_Queue.TryDequeue(out byte[]? first)) continue;

                ReadOnlyMemory<byte> data = first;
                int taken = first.Length;
                if (first.Length < batch.Length)
                {
                    Buffer.BlockCopy(first, 0, batch, 0, first.Length);
                    int used = first.Length;
                    while (_Queue.TryPeek(out byte[]? next) && used + next.Length <= batch.Length && _Signal.Wait(0))
                    {
                        if (!_Queue.TryDequeue(out next)) break;
                        Buffer.BlockCopy(next, 0, batch, used, next.Length);
                        used += next.Length;
                    }
                    data = new ReadOnlyMemory<byte>(batch, 0, used);
                    taken = used;
                }

                try
                {
                    TcpClient? client = _Client ??= _Resolve();
                    if (client == null || !client.Connected)
                    {
                        Dequeued(taken);
                        continue;
                    }
                    if (!client.NoDelay) client.NoDelay = true;
                    NetworkStream stream = client.GetStream();
                    await _WriteGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        // Always in parts: a reply can begin to be followed while a long message is on its way.
                        while (data.Length > _TrackedBytes)
                        {
                            await stream.WriteAsync(data.Slice(0, _TrackedBytes)).ConfigureAwait(false);
                            Wrote(_TrackedBytes);
                            data = data.Slice(_TrackedBytes);
                        }
                        await stream.WriteAsync(data).ConfigureAwait(false);
                        Wrote(data.Length);
                    }
                    finally
                    {
                        _WriteGate.Release();
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException || ex is SocketException)
                {
                    _Log?.Invoke("send failed: " + ex.Message);
                }
                Dequeued(taken);
            }
        }

        #endregion
    }
}
