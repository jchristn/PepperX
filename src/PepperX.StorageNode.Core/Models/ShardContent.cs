namespace PepperX.StorageNode.Core.Models
{
    using System;
    using System.IO;
    using System.Threading.Tasks;

    /// <summary>
    /// An open shard: its description, and the requested range of its body. Every chunk is checked against its checksum before its bytes are
    /// handed out. Reading throws a <see cref="StorageNodeException"/> when the shard is damaged or its storage node goes away.
    /// </summary>
    public sealed class ShardContent : IDisposable, IAsyncDisposable
    {
        /// <summary>
        /// Description.
        /// </summary>
        public ShardDescription Description { get; }

        /// <summary>
        /// The requested range of the body, forward only.
        /// </summary>
        public Stream Body { get; }

        /// <summary>
        /// Instantiate the content.
        /// </summary>
        /// <param name="description">Description.</param>
        /// <param name="body">Body. Disposed with this object.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public ShardContent(ShardDescription description, Stream body)
        {
            Description = description ?? throw new ArgumentNullException(nameof(description));
            Body = body ?? throw new ArgumentNullException(nameof(body));
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Body.Dispose();
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return Body.DisposeAsync();
        }
    }
}
