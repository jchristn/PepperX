namespace PepperX.Core.Services
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The Durable-mode pub/sub broker (D18): local delivery as <see cref="LocalPubSubBroker"/>, plus cluster-wide
    /// fan-out through PostgreSQL <c>LISTEN</c>/<c>NOTIFY</c> on <see cref="Channel"/>. A publish is delivered to
    /// this node's subscribers at once and queued for one ordered sender, so messages from one node reach every
    /// other node in the order they were published; each node ignores its own notifications (the echo filter).
    /// PostgreSQL caps a notification at 8,000 bytes, so a message larger than <see cref="MaxMessageBytes"/> is
    /// refused with <c>ERR message exceeds 7900 bytes in Durable mode</c>; a message that fits but whose encoded
    /// form does not (a long channel name, binary bytes) is split into several notifications and reassembled.
    /// Delivery to other nodes is best effort and at most once, like Redis pub/sub. Thread-safe.
    /// </summary>
    public sealed class PostgresqlPubSubBroker : LocalPubSubBroker
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <summary>
        /// The PostgreSQL notification channel. Default <c>pepperx_resp_pubsub</c>.
        /// </summary>
        public string Channel
        {
            get
            {
                return _Channel;
            }
            set
            {
                if (String.IsNullOrEmpty(value)) throw new ArgumentNullException(nameof(Channel));
                _Channel = value;
            }
        }

        /// <summary>
        /// The error for an oversized Durable-mode message.
        /// </summary>
        public static string MessageTooLargeError
        {
            get
            {
                return "ERR message exceeds 7900 bytes in Durable mode";
            }
        }

        /// <inheritdoc />
        public override bool ClusterWide
        {
            get
            {
                return true;
            }
        }

        /// <inheritdoc />
        public override int? MaxMessageBytes
        {
            get
            {
                return _MaxMessageBytes;
            }
        }

        /// <summary>
        /// Most messages waiting to be sent to other nodes before new ones are dropped. Default 65,536.
        /// </summary>
        public int QueueCapacity { get; } = 65536;

        #endregion

        #region Private-Members

        private readonly string _Header = "[PostgresqlPubSubBroker] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly string _NodeId;
        private readonly LoggingModule? _Logging;
        private readonly Channel<OutboundMessage> _Outbound;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly ConcurrentDictionary<string, Partial> _Partials = new ConcurrentDictionary<string, Partial>(StringComparer.Ordinal);
        private readonly int _MaxMessageBytes = 7900;
        private readonly int _ChunkChars = 7600;
        private string _Channel = "pepperx_resp_pubsub";
        private long _NextMessageId = 0;
        private int _Started;
        private Task? _Pump;
        private Task? _Listen;
        private TaskCompletionSource<bool> _Listening = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata database driver (its event methods carry the notifications).</param>
        /// <param name="nodeId">This node's identifier (the echo filter).</param>
        /// <param name="logging">Optional logging.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public PostgresqlPubSubBroker(IMetadataDatabaseDriver db, string nodeId, LoggingModule? logging = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _NodeId = String.IsNullOrEmpty(nodeId) ? throw new ArgumentNullException(nameof(nodeId)) : nodeId;
            _Logging = logging;
            _Outbound = System.Threading.Channels.Channel.CreateBounded<OutboundMessage>(new BoundedChannelOptions(QueueCapacity)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false
            });
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the sender and the listener; waits up to ten seconds for the listener to connect.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public override async Task StartAsync(CancellationToken token = default)
        {
            if (Interlocked.Exchange(ref _Started, 1) != 0) return;
            _Pump = Task.Run(() => PumpAsync(_Cts.Token));
            _Listen = Task.Run(() => ListenLoopAsync(_Cts.Token));
            Task timeout = Task.Delay(TimeSpan.FromSeconds(10), token);
            Task done = await Task.WhenAny(_Listening.Task, timeout).ConfigureAwait(false);
            if (done != _Listening.Task) _Logging?.Warn(_Header + "pub/sub listener did not connect within the startup timeout; it will keep retrying");
        }

        /// <inheritdoc />
        public override Task<long> PublishAsync(byte[] channel, byte[] message, bool shard, CancellationToken token = default)
        {
            if (channel == null) throw new ArgumentNullException(nameof(channel));
            if (message == null) throw new ArgumentNullException(nameof(message));
            if (message.Length > _MaxMessageBytes) throw new CommandException(MessageTooLargeError);
            long receivers = Deliver(channel, message, shard);
            if (!_Outbound.Writer.TryWrite(new OutboundMessage(channel, message, shard))) PepperXTelemetry.PubSubDropped("publish_queue_full");
            return Task.FromResult(receivers);
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            _Outbound.Writer.TryComplete();
            try { _Cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _Pump?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            try { _Listen?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task PumpAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.RegisterWaiting("pubsub.sender", "Sends published messages to the other controllers.");
            try
            {
                while (await _Outbound.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    while (_Outbound.Reader.TryRead(out OutboundMessage? message))
                    {
                        foreach (string payload in Encode(message))
                        {
                            try
                            {
                                await _Db.Events.PublishAsync(_Channel, payload, token).ConfigureAwait(false);
                                live?.Tick();
                            }
                            catch (OperationCanceledException) when (token.IsCancellationRequested)
                            {
                                return;
                            }
                            catch (Exception ex)
                            {
                                PepperXTelemetry.PubSubDropped("publish_failed");
                                live?.Fail(ex.Message);
                                _Logging?.Debug(_Header + "notify failed: " + ex.Message);
                                break;
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown.
            }
        }

        private List<string> Encode(OutboundMessage message)
        {
            // Body: one flag byte (1 for a shard channel), the channel length (4 bytes, big-endian), the channel, and
            // the payload, base64 encoded so any bytes survive PostgreSQL's text notifications.
            byte[] body = new byte[5 + message.Channel.Length + message.Payload.Length];
            body[0] = message.Shard ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(1, 4), message.Channel.Length);
            Buffer.BlockCopy(message.Channel, 0, body, 5, message.Channel.Length);
            Buffer.BlockCopy(message.Payload, 0, body, 5 + message.Channel.Length, message.Payload.Length);
            string encoded = Convert.ToBase64String(body);

            long id = Interlocked.Increment(ref _NextMessageId);
            int count = (encoded.Length + _ChunkChars - 1) / _ChunkChars;
            if (count == 0) count = 1;
            List<string> payloads = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                int start = i * _ChunkChars;
                int length = Math.Min(_ChunkChars, encoded.Length - start);
                payloads.Add(_NodeId + "|" + id.ToString(CultureInfo.InvariantCulture) + "|" + i.ToString(CultureInfo.InvariantCulture) + "|" + count.ToString(CultureInfo.InvariantCulture) + "|" + encoded.Substring(start, Math.Max(0, length)));
            }
            return payloads;
        }

        private async Task ListenLoopAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.RegisterWaiting("pubsub.listener", "Receives the messages published on other controllers.");
            int backoffMs = 250;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await _Db.Events.ListenAsync(_Channel, OnPayload, () =>
                    {
                        backoffMs = 250;
                        live?.Tick();
                        _Listening.TrySetResult(true);
                    }, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "pub/sub listener disconnected: " + ex.Message + "; reconnecting");
                }

                try
                {
                    await Task.Delay(backoffMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                backoffMs = Math.Min(backoffMs * 2, 10000);
            }
        }

        private void OnPayload(string payload)
        {
            try
            {
                string[] parts = payload.Split('|', 5);
                if (parts.Length != 5) return;
                if (String.Equals(parts[0], _NodeId, StringComparison.Ordinal)) return;
                int index = Int32.Parse(parts[2], CultureInfo.InvariantCulture);
                int count = Int32.Parse(parts[3], CultureInfo.InvariantCulture);
                string encoded;
                if (count <= 1)
                {
                    encoded = parts[4];
                }
                else
                {
                    string key = parts[0] + "|" + parts[1];
                    Partial partial = _Partials.GetOrAdd(key, _ => new Partial(count));
                    string? complete = partial.Add(index, parts[4]);
                    PurgeStalePartials();
                    if (complete == null) return;
                    _Partials.TryRemove(key, out _);
                    encoded = complete;
                }

                byte[] body = Convert.FromBase64String(encoded);
                bool shard = body[0] == 1;
                int channelLength = BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(1, 4));
                byte[] channel = body.AsSpan(5, channelLength).ToArray();
                byte[] message = body.AsSpan(5 + channelLength).ToArray();
                Deliver(channel, message, shard);
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "discarding unreadable notification: " + ex.Message);
            }
        }

        private void PurgeStalePartials()
        {
            if (_Partials.Count < 16) return;
            DateTime cutoff = DateTime.UtcNow.AddSeconds(-30);
            foreach (KeyValuePair<string, Partial> entry in _Partials)
            {
                if (entry.Value.CreatedUtc < cutoff) _Partials.TryRemove(entry.Key, out _);
            }
        }

        #endregion

        #region Private-Classes

        private sealed class OutboundMessage
        {
            internal OutboundMessage(byte[] channel, byte[] payload, bool shard)
            {
                Channel = channel;
                Payload = payload;
                Shard = shard;
            }

            internal byte[] Channel { get; }

            internal byte[] Payload { get; }

            internal bool Shard { get; }
        }

        private sealed class Partial
        {
            private readonly string?[] _Parts;
            private int _Received;

            internal Partial(int count)
            {
                _Parts = new string?[count];
            }

            internal DateTime CreatedUtc { get; } = DateTime.UtcNow;

            internal string? Add(int index, string part)
            {
                lock (_Parts)
                {
                    if (index < 0 || index >= _Parts.Length || _Parts[index] != null) return null;
                    _Parts[index] = part;
                    _Received++;
                    if (_Received < _Parts.Length) return null;
                    StringBuilder sb = new StringBuilder();
                    foreach (string? p in _Parts) sb.Append(p);
                    return sb.ToString();
                }
            }
        }

        #endregion
    }
}
