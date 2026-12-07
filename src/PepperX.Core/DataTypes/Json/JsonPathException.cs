namespace PepperX.Core.DataTypes.Json
{
    using System;

    /// <summary>
    /// A JSONPath that does not compile, with RedisJSON's message (for example
    /// <c>Error occurred at position 2, Error at position 2: expected one of the following: ...</c>), which
    /// RedisJSON returns as the whole error reply (no <c>ERR</c> prefix).
    /// </summary>
    public sealed class JsonPathException : Exception
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">RedisJSON message.</param>
        public JsonPathException(string message) : base(message)
        {
        }
    }
}
