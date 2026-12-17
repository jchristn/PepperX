namespace PepperX.Sdk
{
    using System;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Thrown when a command returns a Redis error, for example
    /// <c>WRONGTYPE Operation against a key holding the wrong kind of value</c>, or when a transaction is discarded
    /// because a command did not parse (<c>EXECABORT ...</c>). The message is the Redis text verbatim (400).
    /// </summary>
    public class CommandErrorException : PepperXException
    {
        #region Public-Members

        /// <summary>The Redis error text, verbatim.</summary>
        public string RedisMessage
        {
            get
            {
                return Message;
            }
        }

        /// <summary>The Redis error code: the first word of the message, for example <c>WRONGTYPE</c> or <c>ERR</c>.</summary>
        public string ErrorCode
        {
            get
            {
                int space = Message.IndexOf(' ');
                return space > 0 ? Message.Substring(0, space) : Message;
            }
        }

        /// <summary>Whether the node does not know the script of an <c>EVALSHA</c>, so nothing ran and the source must be sent.</summary>
        public bool IsNoScript
        {
            get
            {
                return Message.StartsWith("NOSCRIPT No matching script", StringComparison.Ordinal);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the exception.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="message">The Redis error text.</param>
        /// <param name="body">Raw response body, when available.</param>
        public CommandErrorException(int statusCode, string message, string? body = null)
            : base(ApiErrorEnum.CommandError, statusCode, message, body)
        {
        }

        #endregion
    }
}
