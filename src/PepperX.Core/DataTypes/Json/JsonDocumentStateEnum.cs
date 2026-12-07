namespace PepperX.Core.DataTypes.Json
{
    /// <summary>
    /// What a key holds, as an <see cref="IJsonDocumentStore"/> reports it.
    /// </summary>
    public enum JsonDocumentStateEnum
    {
        /// <summary>
        /// The key does not exist (or has expired).
        /// </summary>
        Missing,

        /// <summary>
        /// The key holds a JSON document.
        /// </summary>
        Json,

        /// <summary>
        /// The key holds another type (RedisJSON replies <c>Existing key has wrong Redis type</c>).
        /// </summary>
        WrongType
    }
}
