namespace PepperX.Server.Api.Resp
{
    using System.Buffers;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;

    /// <summary>
    /// A connection's requests waiting to run, and the right to run them. Exactly one drainer runs a connection's
    /// commands at a time, so replies leave in arrival order. The read loop starts the drain itself after each
    /// read: a batch whose commands all complete synchronously runs on the reading thread with no hand-off, and a
    /// command that waits (a blocking pop, a Durable-mode database call) continues asynchronously while the read
    /// loop keeps reading, so a client that disconnects is still noticed.
    /// </summary>
    internal sealed class RespCommandQueue
    {
        #region Internal-Members

        /// <summary>Replies rendered by the drainer, written to the socket once per burst.</summary>
        internal ArrayBufferWriter<byte> Output { get; set; } = new ArrayBufferWriter<byte>(4096);

        /// <summary>The connection whose requests these are. The requests left when it closes run on it too, never on another state.</summary>
        internal RespConnectionState State { get; }

        /// <summary>True once the connection has closed; no more requests arrive.</summary>
        internal bool Completed
        {
            get
            {
                return Volatile.Read(ref _Completed) != 0;
            }
        }

        /// <summary>True when no request is waiting.</summary>
        internal bool IsEmpty
        {
            get
            {
                return _Items.IsEmpty;
            }
        }

        #endregion

        #region Private-Members

        private readonly ConcurrentQueue<List<byte[]>> _Items = new ConcurrentQueue<List<byte[]>>();
        private int _Running = 0;
        private int _Completed = 0;
        private int _Stopped = 0;
        private int _Finished = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>Instantiate.</summary>
        /// <param name="state">Connection.</param>
        internal RespCommandQueue(RespConnectionState state)
        {
            State = state;
        }

        #endregion

        #region Internal-Methods

        /// <summary>Queue a request.</summary>
        /// <param name="args">Arguments.</param>
        internal void Add(List<byte[]> args)
        {
            _Items.Enqueue(args);
        }

        /// <summary>Take the next request.</summary>
        /// <param name="args">Arguments.</param>
        /// <returns>False when none is waiting.</returns>
        internal bool TryTake(out List<byte[]> args)
        {
            return _Items.TryDequeue(out args!);
        }

        /// <summary>Claim the right to drain; false when another drainer holds it.</summary>
        /// <returns>True when claimed.</returns>
        internal bool TryEnter()
        {
            return Volatile.Read(ref _Stopped) == 0 && Interlocked.CompareExchange(ref _Running, 1, 0) == 0;
        }

        /// <summary>Release the right to drain.</summary>
        internal void Exit()
        {
            Interlocked.Exchange(ref _Running, 0);
        }

        /// <summary>Mark the connection closed.</summary>
        internal void Complete()
        {
            Interlocked.Exchange(ref _Completed, 1);
        }

        /// <summary>Run nothing more: the requests that are left are dropped. Called by the drainer.</summary>
        internal void Stop()
        {
            Volatile.Write(ref _Stopped, 1);
        }

        /// <summary>
        /// Whether the connection's state can be released: it has closed, and its last request has run. True once, for the
        /// drainer after <see cref="Exit"/> or for whoever completed the queue, whichever comes last.
        /// </summary>
        /// <returns>True when the caller has to release the state.</returns>
        internal bool TryFinish()
        {
            if (!Completed || Volatile.Read(ref _Running) != 0) return false;
            if (!IsEmpty && Volatile.Read(ref _Stopped) == 0) return false;
            return Interlocked.Exchange(ref _Finished, 1) == 0;
        }

        #endregion
    }
}
