namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The result of a JSON operation: the finished reply (RedisJSON builds protocol-specific replies, so the
    /// operations take the protocol) and the documents it changed.
    /// </summary>
    public sealed class JsonCommandResult
    {
        #region Public-Members

        /// <summary>
        /// The reply.
        /// </summary>
        public CommandReply Reply { get; }

        /// <summary>
        /// Changed documents, in event order (empty for reads and no-op writes).
        /// </summary>
        public IReadOnlyList<JsonDocumentChange> Changes { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <param name="changes">Changes, or null for none.</param>
        public JsonCommandResult(CommandReply reply, IReadOnlyList<JsonDocumentChange>? changes = null)
        {
            Reply = reply ?? throw new ArgumentNullException(nameof(reply));
            Changes = changes ?? Array.Empty<JsonDocumentChange>();
        }

        #endregion
    }
}
