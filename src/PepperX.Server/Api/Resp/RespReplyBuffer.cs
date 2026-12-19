namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Buffers;

    /// <summary>
    /// Renders replies into a connection's output buffer and sends the buffer when it is full, so that a reply needs no memory for
    /// its whole encoded length. Not thread-safe: only the connection's drainer writes.
    /// </summary>
    internal sealed class RespReplyBuffer : IBufferWriter<byte>
    {
        #region Private-Members

        private readonly Action<ArrayBufferWriter<byte>> _Full;
        private readonly int _Limit;
        private readonly ArrayBufferWriter<byte> _Output;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="output">The connection's output buffer.</param>
        /// <param name="limit">Bytes from which on the buffer is full.</param>
        /// <param name="full">Sends the buffer and empties it, or leaves it to grow. It may throw to end the reply.</param>
        internal RespReplyBuffer(ArrayBufferWriter<byte> output, int limit, Action<ArrayBufferWriter<byte>> full)
        {
            _Output = output ?? throw new ArgumentNullException(nameof(output));
            _Full = full ?? throw new ArgumentNullException(nameof(full));
            _Limit = limit;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public void Advance(int count)
        {
            _Output.Advance(count);
            if (_Output.WrittenCount >= _Limit) _Full(_Output);
        }

        /// <inheritdoc/>
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            return _Output.GetMemory(sizeHint);
        }

        /// <inheritdoc/>
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            return _Output.GetSpan(sizeHint);
        }

        #endregion
    }
}
