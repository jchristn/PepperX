namespace PepperX.Server.Api.Websockets
{
    using System;
    using System.Diagnostics;
    using System.Net.WebSockets;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Jobs;
    using PepperX.Core.Scripting.Host;
    using WatsonWebsocket;

    /// <summary>
    /// Sends the messages of one WebSocket connection, one after another, and knows how long the current one has taken. A message is sent
    /// whole, so only its end is seen. Thread-safe.
    /// </summary>
    internal sealed class WsConnectionSender : IReplyReceiver
    {
        #region Public-Members

        /// <inheritdoc />
        public string Label { get; }

        /// <inheritdoc />
        public TimeSpan SinceProgress
        {
            get
            {
                long started = Interlocked.Read(ref _Started);
                return started == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(started);
            }
        }

        /// <inheritdoc />
        public long SentBytes => 0;

        /// <inheritdoc />
        public bool ReportsProgress => false;

        /// <inheritdoc />
        public long MessageBytes => Interlocked.Read(ref _MessageBytes);

        #endregion

        #region Private-Members

        private readonly WatsonWsServer _Server;
        private readonly Guid _Client;
        private readonly LivenessHandle? _Live;
        private readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        // Timestamp of the current message's start, or 0 while nothing is sent.
        private long _Started = 0;
        private long _MessageBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="client">Client.</param>
        /// <param name="live">Handle that all the senders tick, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        internal WsConnectionSender(WatsonWsServer server, Guid client, LivenessHandle? live = null)
        {
            _Server = server ?? throw new ArgumentNullException(nameof(server));
            _Client = client;
            _Live = live;
            Label = "WebSocket client " + client.ToString();
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public void StartTracking()
        {
            // The time is that of the message being sent, whichever it is.
        }

        /// <inheritdoc />
        public void Disconnect()
        {
            _ = Task.Run(() => _Server.DisconnectClient(_Client));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Send a text message after those that were sent before.
        /// </summary>
        /// <param name="utf8">UTF-8 text.</param>
        /// <returns>Whether it was sent.</returns>
        internal async Task<bool> SendAsync(byte[] utf8)
        {
            ArgumentNullException.ThrowIfNull(utf8);
            await _Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                Interlocked.Exchange(ref _MessageBytes, utf8.Length);
                Interlocked.Exchange(ref _Started, Stopwatch.GetTimestamp());
                bool sent = await _Server.SendAsync(_Client, utf8, WebSocketMessageType.Text, CancellationToken.None).ConfigureAwait(false);
                _Live?.Tick();
                return sent;
            }
            finally
            {
                Interlocked.Exchange(ref _Started, 0);
                _Gate.Release();
            }
        }

        #endregion
    }
}
