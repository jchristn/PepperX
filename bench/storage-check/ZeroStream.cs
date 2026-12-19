namespace PepperX.Bench.StorageCheck
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Zeros of a given length.
    /// </summary>
    internal sealed class ZeroStream : ForwardStream
    {
        private long _Left;

        internal ZeroStream(long length)
        {
            _Left = length;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = (int)Math.Min(buffer.Length, _Left);
            buffer.Span.Slice(0, count).Clear();
            _Left -= count;
            return ValueTask.FromResult(count);
        }
    }
}
