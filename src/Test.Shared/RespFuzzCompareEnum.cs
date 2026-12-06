namespace Test.Shared
{
    /// <summary>
    /// How the differential fuzzer (<see cref="RespFuzzGenerator"/>) compares one command's replies.
    /// </summary>
    public enum RespFuzzCompareEnum
    {
        /// <summary>
        /// Byte for byte.
        /// </summary>
        Exact,

        /// <summary>
        /// The top-level elements in any order (map entries as pairs); nested replies byte for byte.
        /// </summary>
        Unordered,

        /// <summary>
        /// The top-level elements as field and value pairs in any order (RESP2 field and value arrays, RESP3 maps).
        /// </summary>
        UnorderedPairs,

        /// <summary>
        /// The same shape, with numeric leaves allowed to differ by the command's tolerance (TTLs, geo distances).
        /// </summary>
        Near
    }
}
