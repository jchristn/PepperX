namespace PepperX.StorageNode.Core.Clients
{
    using System;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A request body that its owner writes piece by piece once the connection is there.
    /// </summary>
    internal sealed class ShardPushContent : HttpContent
    {
        /// <summary>
        /// The stream of the connection, when it is ready for the body.
        /// </summary>
        internal Task<Stream> Target => _Target.Task;

        private readonly TaskCompletionSource<Stream> _Target = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _End = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// The body is complete.
        /// </summary>
        internal void End()
        {
            _End.TrySetResult();
        }

        /// <summary>
        /// The body will not be complete. Closes the connection, so that the storage node drops the shard.
        /// </summary>
        internal void Abort()
        {
            _End.TrySetException(new IOException("The write was abandoned."));
            // Nobody waits for it when the request never reached its body.
            _ = _End.Task.Exception;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            return SerializeToStreamAsync(stream, context, CancellationToken.None);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            _Target.TrySetResult(stream);
            return _End.Task.WaitAsync(cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
