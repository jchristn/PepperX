namespace PepperX.Core.Enums
{
    /// <summary>
    /// The type of the value stored under a key. Geospatial indexes are reported as
    /// <see cref="SortedSet"/>, and HyperLogLog values and bitmaps as <see cref="String"/>, because Redis
    /// stores and reports them that way.
    /// </summary>
    public enum ValueTypeEnum
    {
        /// <summary>
        /// A byte string (also bitmaps, bitfields, and HyperLogLog). Redis TYPE: string.
        /// </summary>
        String = 0,

        /// <summary>
        /// A field to value map, with optional per-field expiry. Redis TYPE: hash.
        /// </summary>
        Hash = 1,

        /// <summary>
        /// An ordered sequence of elements. Redis TYPE: list.
        /// </summary>
        List = 2,

        /// <summary>
        /// An unordered collection of unique members. Redis TYPE: set.
        /// </summary>
        Set = 3,

        /// <summary>
        /// Unique members ordered by score (also geospatial indexes). Redis TYPE: zset.
        /// </summary>
        SortedSet = 4,

        /// <summary>
        /// An append-only log of entries with consumer groups. Redis TYPE: stream.
        /// </summary>
        Stream = 5,

        /// <summary>
        /// A JSON document. Redis TYPE: ReJSON-RL.
        /// </summary>
        Json = 6,

        /// <summary>
        /// A (scalable) Bloom filter. Redis TYPE: MBbloom--.
        /// </summary>
        BloomFilter = 7,

        /// <summary>
        /// A Cuckoo filter. Redis TYPE: MBbloomCF.
        /// </summary>
        CuckooFilter = 8,

        /// <summary>
        /// A Count-min sketch. Redis TYPE: CMSk-TYPE.
        /// </summary>
        CountMinSketch = 9,

        /// <summary>
        /// A Top-K (HeavyKeeper) sketch. Redis TYPE: TopK-TYPE.
        /// </summary>
        TopK = 10,

        /// <summary>
        /// A t-digest. Redis TYPE: TDIS-TYPE.
        /// </summary>
        TDigest = 11,

        /// <summary>
        /// A time series. Redis TYPE: TSDB-TYPE.
        /// </summary>
        TimeSeries = 12,

        /// <summary>
        /// A vector set. Redis TYPE: vectorset.
        /// </summary>
        VectorSet = 13
    }
}
