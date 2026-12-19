namespace PepperX.Server.Api.Websockets
{
    using System;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Host;
    using WatsonWebsocket;

    /// <summary>
    /// A WebSocket client that gets the reply of a command with scripts. A message is sent whole, so only its end is seen.
    /// </summary>
    internal sealed class WsReplyReceiver : IReplyReceiver
    {
        #region Public-Members

        /// <inheritdoc />
        public string Label { get; }

        /// <inheritdoc />
        public TimeSpan SinceProgress => Stopwatch.GetElapsedTime(Volatile.Read(ref _Started));

        /// <inheritdoc />
        public long SentBytes => 0;

        /// <inheritdoc />
        public bool ReportsProgress => false;

        #endregion

        #region Private-Members

        private readonly WatsonWsServer _Server;
        private readonly Guid _Client;
        private long _Started = Stopwatch.GetTimestamp();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="client">Client.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        internal WsReplyReceiver(WatsonWsServer server, Guid client)
        {
            _Server = server ?? throw new ArgumentNullException(nameof(server));
            _Client = client;
            Label = "WebSocket client " + client.ToString();
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public void StartTracking()
        {
            Volatile.Write(ref _Started, Stopwatch.GetTimestamp());
        }

        /// <inheritdoc />
        public void Disconnect()
        {
            _ = Task.Run(() => _Server.DisconnectClient(_Client));
        }

        #endregion
    }
}
