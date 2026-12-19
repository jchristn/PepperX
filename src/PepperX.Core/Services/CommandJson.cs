namespace PepperX.Core.Services
{
    using System;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// The response body of a command or a transaction. While it exists, the replies of its scripts count as script memory, and as unread replies once it is being sent.
    /// </summary>
    public sealed class CommandJson : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// UTF-8 JSON. Never null.
        /// </summary>
        public byte[] Json { get; }

        #endregion

        #region Internal-Members

        /// <summary>
        /// The body is sent from now on: the replies of its scripts count as unread until <see cref="Dispose"/>.
        /// </summary>
        /// <param name="receiver">Who gets it.</param>
        /// <param name="size">Memory of what is sent.</param>
        /// <returns>False when nothing is counted from now on.</returns>
        internal bool BeginSend(IReplyReceiver receiver, long size)
        {
            return _Memory.BeginSend(receiver, size);
        }

        #endregion

        #region Private-Members

        private readonly ScriptReplyMemory _Memory;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="json">UTF-8 JSON.</param>
        /// <param name="memory">Counts the replies of the scripts.</param>
        internal CommandJson(byte[] json, ScriptReplyMemory memory)
        {
            Json = json ?? throw new ArgumentNullException(nameof(json));
            _Memory = memory ?? throw new ArgumentNullException(nameof(memory));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop counting the replies.
        /// </summary>
        public void Dispose()
        {
            _Memory.Release();
        }

        #endregion
    }
}
