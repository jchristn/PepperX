namespace PepperX.Core.DataTypes.Json
{
    using System;

    /// <summary>
    /// A JSON text that does not parse, with serde_json's message (for example
    /// <c>expected value at line 1 column 1</c>), which RedisJSON returns as is or with an <c>ERR </c> prefix
    /// depending on the command.
    /// </summary>
    public sealed class JsonParseException : Exception
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">serde_json message.</param>
        public JsonParseException(string message) : base(message)
        {
        }
    }
}
