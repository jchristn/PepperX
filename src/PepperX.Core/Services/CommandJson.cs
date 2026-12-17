namespace PepperX.Core.Services
{
    using System;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// The response body of a command or a transaction. While it exists, the replies of its scripts count as script memory.
    /// </summary>
    public sealed class CommandJson : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// UTF-8 JSON. Never null.
        /// </summary>
        public byte[] Json { get; }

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
