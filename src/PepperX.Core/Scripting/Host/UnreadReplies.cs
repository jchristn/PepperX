namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;

    /// <summary>
    /// The replies of scripts while clients read them. They count apart from the memory of running scripts, so a client that does not
    /// read never keeps a script from running.
    /// <para>
    /// All of them together have one limit, as <c>maxmemory-clients</c> has in Redis. Nobody is closed while they are under it. A reply
    /// that takes them over it closes connections until they are under it again: first those of slow clients, whoever they belong to
    /// and the slowest first, then the slowest of the scope that holds the most. The only reply is always sent, so the replies take at
    /// most the limit, or one reply when that is larger.
    /// </para>
    /// Thread-safe.
    /// </summary>
    internal sealed class UnreadReplies
    {
        #region Internal-Members

        /// <summary>
        /// Replies smaller than this are not counted: a connection sends one at a time.
        /// </summary>
        internal const long SmallestBytes = 16 * 1024;

        /// <summary>
        /// A client that reads at least this fast, and does not pause for <see cref="Patience"/>, is not slow.
        /// </summary>
        internal const long SlowBytesPerSecond = 64 * 1024;

        /// <summary>
        /// The same for a connection that only shows when a message has been taken whole (WebSocket). A client that reads nothing looks
        /// the same there as one that reads, so it is told apart sooner.
        /// </summary>
        internal const long SlowMessageBytesPerSecond = 256 * 1024;

        /// <summary>
        /// How long a client has before it can be slow. Default: 10 seconds.
        /// </summary>
        internal TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Memory of the replies now.
        /// </summary>
        internal long TotalBytes
        {
            get
            {
                lock (_Sync) return _TotalBytes;
            }
        }

        /// <summary>
        /// Connections closed since the start.
        /// </summary>
        internal long Closed => Interlocked.Read(ref _Closed);

        /// <summary>
        /// Where closed connections are reported, or null.
        /// </summary>
        internal Action<string>? Log { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly Func<long> _Limit;
        private readonly object _Sync = new object();
        private readonly HashSet<UnreadReply> _Replies = new HashSet<UnreadReply>();
        private readonly Dictionary<string, long> _ScopeBytes = new Dictionary<string, long>(StringComparer.Ordinal);
        private long _TotalBytes = 0;
        private long _Closed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="limit">Most memory of all replies, in bytes; read each time.</param>
        internal UnreadReplies(Func<long> limit)
        {
            _Limit = limit ?? throw new ArgumentNullException(nameof(limit));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Count a reply that is about to be sent, and close connections when all replies are over the limit with it.
        /// </summary>
        /// <param name="receiver">Who gets it.</param>
        /// <param name="scope">Scope of the scripts that made it.</param>
        /// <param name="bytes">Size.</param>
        /// <returns>The counted reply.</returns>
        internal UnreadReply Add(IReplyReceiver receiver, string scope, long bytes)
        {
            ArgumentNullException.ThrowIfNull(receiver);
            ArgumentNullException.ThrowIfNull(scope);
            UnreadReply reply;
            List<UnreadReply>? closing = null;
            long limit = _Limit();
            lock (_Sync)
            {
                // Before the reply is visible, so that nobody sees the time of an earlier one.
                receiver.StartTracking();
                reply = new UnreadReply(receiver, scope, bytes);
                _Replies.Add(reply);
                Count(scope, bytes);
                while (_TotalBytes > limit && _Replies.Count > 1)
                {
                    UnreadReply victim = Slowest(null) ?? Slowest(LargestScope())!;
                    // All replies of the connection end with it.
                    _Replies.RemoveWhere(other =>
                    {
                        if (!ReferenceEquals(other.Receiver, victim.Receiver)) return false;
                        Count(other.Scope, -other.Bytes);
                        return true;
                    });
                    (closing ??= new List<UnreadReply>()).Add(victim);
                }
            }

            if (closing == null) return reply;
            foreach (UnreadReply victim in closing)
            {
                Interlocked.Increment(ref _Closed);
                Log?.Invoke("closing " + victim.Receiver.Label + ", which has not read a script's reply of " + victim.Bytes.ToString(CultureInfo.InvariantCulture)
                    + " bytes: the replies that clients have not read take more than " + limit.ToString(CultureInfo.InvariantCulture) + " bytes (Resp.Scripting.MaxTotalMemoryBytes)");
                victim.Receiver.Disconnect();
            }
            return reply;
        }

        /// <summary>
        /// Stop counting a reply. Does nothing when it is not counted any more.
        /// </summary>
        /// <param name="reply">Reply.</param>
        internal void Remove(UnreadReply reply)
        {
            ArgumentNullException.ThrowIfNull(reply);
            lock (_Sync)
            {
                if (_Replies.Remove(reply)) Count(reply.Scope, -reply.Bytes);
            }
        }

        #endregion

        #region Private-Methods

        private void Count(string scope, long bytes)
        {
            _TotalBytes += bytes;
            _ScopeBytes.TryGetValue(scope, out long now);
            now += bytes;
            if (now > 0) _ScopeBytes[scope] = now;
            else _ScopeBytes.Remove(scope);
        }

        private string LargestScope()
        {
            string largest = String.Empty;
            long most = -1;
            foreach (KeyValuePair<string, long> scope in _ScopeBytes)
            {
                if (scope.Value <= most) continue;
                largest = scope.Key;
                most = scope.Value;
            }
            return largest;
        }

        // The slowest reply of a scope, or without one the slowest of those that are slow, if any.
        private UnreadReply? Slowest(string? scope)
        {
            UnreadReply? slowest = null;
            double lowest = 0;
            foreach (UnreadReply reply in _Replies)
            {
                if (scope != null ? !String.Equals(reply.Scope, scope, StringComparison.Ordinal) : !IsSlow(reply)) continue;
                // A reply that has only just begun says nothing yet about its client.
                double rate = reply.Age < TimeSpan.FromSeconds(1) ? Double.MaxValue : reply.Rate;
                if (slowest != null && (rate > lowest || (rate == lowest && reply.Age <= slowest.Age))) continue;
                slowest = reply;
                lowest = rate;
            }
            return slowest;
        }

        private bool IsSlow(UnreadReply reply)
        {
            if (reply.Age < Patience) return false;
            // Where only the end is seen, a client that is not slow has taken the message by then. A message that waits behind it says
            // nothing about the client.
            if (!reply.Receiver.ReportsProgress) return reply.Receiver.SinceProgress >= Patience + TimeSpan.FromSeconds((double)reply.Receiver.MessageBytes / SlowMessageBytesPerSecond);
            return reply.Receiver.SinceProgress >= Patience || reply.Rate < SlowBytesPerSecond;
        }

        #endregion
    }
}
