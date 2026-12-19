namespace Test.Shared
{
    using System;
    using System.Threading;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// A connection whose client takes as many bytes as a test says, and is not closed for real.
    /// </summary>
    internal sealed class PacedReplyReceiver : IReplyReceiver
    {
        #region Public-Members

        /// <inheritdoc />
        public string Label => "paced test receiver";

        /// <inheritdoc />
        public TimeSpan SinceProgress { get; set; } = TimeSpan.Zero;

        /// <inheritdoc />
        public long SentBytes => Interlocked.Read(ref _Sent);

        /// <inheritdoc />
        public bool ReportsProgress { get; }

        /// <inheritdoc />
        public long MessageBytes { get; set; } = 0;

        #endregion

        #region Internal-Members

        /// <summary>
        /// Whether the connection would have been closed.
        /// </summary>
        internal bool Closed => Volatile.Read(ref _Closed) != 0;

        #endregion

        #region Private-Members

        private long _Sent = 0;
        private int _Closed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="reportsProgress">False for a connection that shows only when a reply is sent whole.</param>
        internal PacedReplyReceiver(bool reportsProgress = true)
        {
            ReportsProgress = reportsProgress;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public void StartTracking()
        {
            Interlocked.Exchange(ref _Sent, 0);
        }

        /// <inheritdoc />
        public void Disconnect()
        {
            Volatile.Write(ref _Closed, 1);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The client takes more.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        internal void Take(long bytes)
        {
            Interlocked.Add(ref _Sent, bytes);
        }

        #endregion
    }
}
