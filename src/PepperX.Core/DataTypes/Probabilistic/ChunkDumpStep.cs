namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;

    /// <summary>
    /// One <c>SCANDUMP</c> reply: the iterator to pass next (and to <c>LOADCHUNK</c> with this data) and the bytes.
    /// </summary>
    public sealed class ChunkDumpStep
    {
        #region Public-Members

        /// <summary>The iterator returned with the chunk.</summary>
        public long Iterator { get; }

        /// <summary>The chunk bytes.</summary>
        public byte[] Data { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="iterator">Iterator.</param>
        /// <param name="data">Data.</param>
        public ChunkDumpStep(long iterator, byte[] data)
        {
            Iterator = iterator;
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        #endregion
    }
}
