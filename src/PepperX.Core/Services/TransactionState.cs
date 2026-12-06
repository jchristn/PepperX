namespace PepperX.Core.Services
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// One connection's transaction state for <see cref="TransactionCoordinator"/>: whether it is inside
    /// <c>MULTI</c>, whether a queuing error has doomed the transaction (<c>EXECABORT</c>), and its watched keys
    /// with the versions they had when watched. The protocol layer keeps the queued commands themselves.
    /// Not thread-safe: a connection runs one command at a time.
    /// </summary>
    public sealed class TransactionState
    {
        #region Public-Members

        /// <summary>
        /// Inside <c>MULTI</c>.
        /// </summary>
        public bool InMulti { get; set; } = false;

        /// <summary>
        /// A command was refused while queuing, so <c>EXEC</c> replies <c>EXECABORT</c>.
        /// </summary>
        public bool QueueFailed { get; set; } = false;

        /// <summary>
        /// Watched keys, in the order watched (one entry per container and key).
        /// </summary>
        public List<DataTypeWatch> Watches { get; } = new List<DataTypeWatch>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Leave <c>MULTI</c> and forget the queuing error (after <c>EXEC</c> or <c>DISCARD</c>).
        /// </summary>
        public void EndMulti()
        {
            InMulti = false;
            QueueFailed = false;
        }

        /// <summary>
        /// Forget every watched key (<c>UNWATCH</c>, and after <c>EXEC</c> or <c>DISCARD</c>).
        /// </summary>
        public void Unwatch()
        {
            Watches.Clear();
        }

        /// <summary>
        /// Leave <c>MULTI</c> and forget every watch (<c>RESET</c>, disconnect).
        /// </summary>
        public void Reset()
        {
            EndMulti();
            Unwatch();
        }

        #endregion
    }
}
