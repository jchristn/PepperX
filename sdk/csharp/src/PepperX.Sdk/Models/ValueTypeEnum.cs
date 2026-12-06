namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The type of value a key holds. Strings are plain payloads; every other type is a structured value read
    /// and written as a JSON envelope (<see cref="ValueEnvelope"/>).
    /// </summary>
    public enum ValueTypeEnum
    {
        /// <summary>A string (bytes), including bitmaps and HyperLogLog values.</summary>
        String,

        /// <summary>A hash of fields and values.</summary>
        Hash,

        /// <summary>A list of elements.</summary>
        List,

        /// <summary>A set of unique members.</summary>
        Set,

        /// <summary>A sorted set of members with scores, including geospatial indexes.</summary>
        SortedSet,

        /// <summary>A stream of entries, with consumer groups.</summary>
        Stream,

        /// <summary>A JSON document.</summary>
        Json,

        /// <summary>A scalable Bloom filter.</summary>
        BloomFilter,

        /// <summary>A Cuckoo filter.</summary>
        CuckooFilter,

        /// <summary>A Count-min sketch.</summary>
        CountMinSketch,

        /// <summary>A Top-K sketch.</summary>
        TopK,

        /// <summary>A t-digest sketch.</summary>
        TDigest,

        /// <summary>A time series.</summary>
        TimeSeries,

        /// <summary>A vector set.</summary>
        VectorSet
    }
}
