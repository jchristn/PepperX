namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// A response body that shows when the client takes a part of it: the server reads the next part once the last one is sent.
    /// </summary>
    internal sealed class ReplyStream : MemoryStream, IReplyReceiver
    {
        #region Internal-Members

        /// <inheritdoc />
        public string Label { get; }

        /// <inheritdoc />
        public TimeSpan SinceProgress => Stopwatch.GetElapsedTime(Volatile.Read(ref _Progress));

        /// <inheritdoc />
        public long SentBytes => Interlocked.Read(ref _Sent);

        /// <inheritdoc />
        public bool ReportsProgress => true;

        /// <inheritdoc />
        public long MessageBytes => 0;

        #endregion

        #region Private-Members

        private readonly CancellationTokenSource _Stop;
        private long _Progress = Stopwatch.GetTimestamp();
        private long _Sent = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="body">Response body.</param>
        /// <param name="label">Name for the log.</param>
        /// <param name="stop">Ends the response.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        internal ReplyStream(byte[] body, string label, CancellationTokenSource stop) : base(body ?? throw new ArgumentNullException(nameof(body)), false)
        {
            Label = label ?? throw new ArgumentNullException(nameof(label));
            _Stop = stop ?? throw new ArgumentNullException(nameof(stop));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public void StartTracking()
        {
            Volatile.Write(ref _Progress, Stopwatch.GetTimestamp());
        }

        /// <inheritdoc/>
        public void Disconnect()
        {
            _ = Task.Run(() =>
            {
                try { _Stop.Cancel(); } catch (ObjectDisposedException) { }
            });
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            Taken();
            return base.Read(buffer, offset, count);
        }

        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            Taken();
            return base.Read(buffer);
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Taken();
            return base.ReadAsync(buffer, offset, count, cancellationToken);
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Taken();
            return base.ReadAsync(buffer, cancellationToken);
        }

        #endregion

        #region Private-Methods

        // The server reads the next part once the last one is sent: what it has read before is with the client.
        private void Taken()
        {
            Interlocked.Exchange(ref _Sent, Position);
            Volatile.Write(ref _Progress, Stopwatch.GetTimestamp());
        }

        #endregion
    }
}
