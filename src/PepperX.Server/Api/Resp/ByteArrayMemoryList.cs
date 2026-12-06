namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections;
    using System.Collections.Generic;

    /// <summary>
    /// A read-only view of a command's byte-array arguments as <see cref="ReadOnlyMemory{T}"/>, so the data-type
    /// parser reads them without a list and a backing array being copied per command (M21).
    /// </summary>
    internal sealed class ByteArrayMemoryList : IReadOnlyList<ReadOnlyMemory<byte>>
    {
        #region Public-Members

        /// <inheritdoc/>
        public int Count
        {
            get
            {
                return _Args.Count;
            }
        }

        /// <inheritdoc/>
        public ReadOnlyMemory<byte> this[int index]
        {
            get
            {
                return _Args[index];
            }
        }

        #endregion

        #region Private-Members

        private readonly IReadOnlyList<byte[]> _Args;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over the arguments; the view does not copy them.
        /// </summary>
        /// <param name="args">Arguments.</param>
        internal ByteArrayMemoryList(IReadOnlyList<byte[]> args)
        {
            _Args = args ?? throw new ArgumentNullException(nameof(args));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public IEnumerator<ReadOnlyMemory<byte>> GetEnumerator()
        {
            for (int i = 0; i < _Args.Count; i++) yield return _Args[i];
        }

        /// <inheritdoc/>
        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        #endregion
    }
}
