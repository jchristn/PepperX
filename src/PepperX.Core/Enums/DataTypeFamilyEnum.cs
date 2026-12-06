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
        /// The Query Engine (<c>FT.*</c>): search indexes, queries, aggregations, dictionaries, suggestions.
        /// </summary>
        Search
    }
}
