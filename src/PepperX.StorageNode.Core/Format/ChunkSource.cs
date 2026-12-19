namespace PepperX.StorageNode.Core.Format
{
    using System;

    /// <summary>
    /// Gives a <see cref="VerifiedBodyStream"/> whole chunks of a body.
    /// </summary>
    internal abstract class ChunkSource : IDisposable
    {
        /// <summary>
        /// Read a whole chunk.
        /// </summary>
        /// <param name="index">Chunk number.</param>
        /// <param name="length">Length of the chunk.</param>
        /// <param name="buffer">Buffer of at least that length, which the source may use.</param>
        /// <returns>The chunk, in the buffer or elsewhere.</returns>
        internal abstract ReadOnlyMemory<byte> Read(int index, int length, byte[] buffer);

        /// <summary>
        /// Whether <see cref="Read"/> needs a buffer.
        /// </summary>
        internal abstract bool NeedsBuffer { get; }

        public abstract void Dispose();
    }
}
