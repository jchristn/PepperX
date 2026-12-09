namespace PepperX.Warden.Server.DataPlane.McpTcp
{
    using System;

    /// <summary>
    /// A connection sent something that is not a framed JSON-RPC message, or a message larger than the limit. The
    /// connection is closed (after a JSON-RPC error when <see cref="TooLarge"/>).
    /// </summary>
    public sealed class McpTcpFramingException : Exception
    {
        /// <summary>
        /// Whether the message was well framed but over the size limit.
        /// </summary>
        public bool TooLarge { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <param name="tooLarge">Whether the message was over the size limit.</param>
        public McpTcpFramingException(string message, bool tooLarge) : base(message)
        {
            TooLarge = tooLarge;
        }
    }
}
