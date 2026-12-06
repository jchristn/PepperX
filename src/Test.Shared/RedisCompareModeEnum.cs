namespace Test.Shared
{
    /// <summary>
    /// How a <see cref="RedisScriptStep"/>'s replies are compared between the reference Redis and PepperX.
    /// </summary>
    public enum RedisCompareModeEnum
    {
        /// <summary>
        /// Byte for byte (the default).
        /// </summary>
        Exact,

        /// <summary>
        /// The top-level elements in any order (sets, hash-ordered results).
        /// </summary>
        Unordered,

        /// <summary>
        /// The top-level elements as key and value pairs in any order (RESP2 field and value arrays, RESP3 maps).
        /// </summary>
        UnorderedPairs,

        /// <summary>
        /// Integers within a tolerance (TTLs, times).
        /// </summary>
        Near,

        /// <summary>
        /// Only the reply type (random or time-based replies).
        /// </summary>
        Type,

        /// <summary>
        /// The reply type and its element count (random members of the right size).
        /// </summary>
        Length,

        /// <summary>
        /// Sent to both servers, not compared (setup whose reply varies).
        /// </summary>
        Ignore,

        /// <summary>
        /// A bulk string holding a JSON object, compared by its members in any order (a multi-path
        /// <c>JSON.GET</c>, whose member order RedisJSON does not keep stable between calls).
        /// </summary>
        JsonMembers,

        /// <summary>
        /// Identical except for scores within one float ulp of the distance (vector set NOQUANT scores; see
        /// <c>VectorKit.WithinOneUlp</c>).
        /// </summary>
        WithinOneUlp
    }
}
