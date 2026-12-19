namespace PepperX.Core.Storage.Distributed
{
    using System;

    /// <summary>
    /// An extent whose shards are written and not yet flushed.
    /// </summary>
    internal sealed class UnflushedExtent
    {
        internal ShardWriteOutcome Outcome { get; }

        internal ShardWriteRequest Request { get; }

        internal DateTime WrittenUtc { get; } = DateTime.UtcNow;

        internal UnflushedExtent(ShardWriteOutcome outcome, ShardWriteRequest request)
        {
            Outcome = outcome;
            Request = request;
            // The payload may hold large buffers, and nobody reads it again.
            request.Payload = System.IO.Stream.Null;
        }
    }
}
