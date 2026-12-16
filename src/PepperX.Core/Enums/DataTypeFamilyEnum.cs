namespace PepperX.Core.Enums
{
    /// <summary>
    /// A data-type command family, one per engine family interface.
    /// </summary>
    public enum DataTypeFamilyEnum
    {
        /// <summary>
        /// Strings.
        /// </summary>
        String,

        /// <summary>
        /// Bitmaps and bitfields.
        /// </summary>
        Bit,

        /// <summary>
        /// HyperLogLog.
        /// </summary>
        HyperLogLog,

        /// <summary>
        /// Keys and expiry.
        /// </summary>
        Key,

        /// <summary>
        /// Hashes and hash field expiry.
        /// </summary>
        Hash,

        /// <summary>
        /// Lists.
        /// </summary>
        List,

        /// <summary>
        /// Sets.
        /// </summary>
        Set,

        /// <summary>
        /// Sorted sets.
        /// </summary>
        SortedSet,

        /// <summary>
        /// Geospatial indexes.
        /// </summary>
        Geo,

        /// <summary>
        /// Streams and consumer groups.
        /// </summary>
        Stream,

        /// <summary>
        /// Scalable Bloom filters (<c>BF.*</c>).
        /// </summary>
        Bloom,

        /// <summary>
        /// Cuckoo filters (<c>CF.*</c>).
        /// </summary>
        Cuckoo,

        /// <summary>
        /// Count-min sketches (<c>CMS.*</c>).
        /// </summary>
        CountMin,

        /// <summary>
        /// Top-K sketches (<c>TOPK.*</c>).
        /// </summary>
        TopK,

        /// <summary>
        /// T-digests (<c>TDIGEST.*</c>).
        /// </summary>
        TDigest,

        /// <summary>
        /// Vector sets (the <c>V*</c> commands).
        /// </summary>
        VectorSet,

        /// <summary>
        /// Time series (RedisTimeSeries <c>TS.*</c> commands).
        /// </summary>
        TimeSeries,

        /// <summary>
        /// JSON documents (RedisJSON).
        /// </summary>
        Json,

        /// <summary>
        /// The Query Engine (<c>FT.*</c>): search indexes, queries, aggregations, dictionaries, suggestions.
        /// </summary>
        Search,

        /// <summary>
        /// Lua scripts.
        /// </summary>
        Script
    }
}
