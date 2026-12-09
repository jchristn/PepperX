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

        /// <summary>True once the connection has closed; nothing more is run.</summary>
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
            return !Completed && Interlocked.CompareExchange(ref _Running, 1, 0) == 0;
        }

        /// <summary>Release the right to drain.</summary>
        internal void Exit()
        {
            Volatile.Write(ref _Running, 0);
        }

        /// <summary>Mark the connection closed.</summary>
        internal void Complete()
        {
            Volatile.Write(ref _Completed, 1);
        }

        #endregion
    }
}
