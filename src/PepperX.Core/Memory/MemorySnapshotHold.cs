namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// The hold of a reader of a whole container: the read side of its gate, and its place in the container's
    /// <see cref="MemoryScriptRoom"/>. No script is in the middle of its work in the container meanwhile; commands on single keys go
    /// on.
    /// </summary>
    internal sealed class MemorySnapshotHold : IDisposable
    {
        #region Private-Members

        private MemoryContainer? _Container;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for a caller that has entered both.
        /// </summary>
        /// <param name="container">Container.</param>
        internal MemorySnapshotHold(MemoryContainer container)
        {
            _Container = container ?? throw new ArgumentNullException(nameof(container));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Leave.
        /// </summary>
        public void Dispose()
        {
            MemoryContainer? container = _Container;
            _Container = null;
            if (container == null) return;
            container.Gate.Room.ExitReader();
            container.Gate.ExitRead();
        }

        #endregion
    }
}
