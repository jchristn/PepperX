namespace PepperX.Core.DataTypes.Probabilistic
{
    /// <summary>
    /// One sub-filter of a <see cref="CuckooFilter"/> (RedisBloom's <c>SubCF</c>): <c>NumBuckets</c> buckets of
    /// <c>BucketSize</c> one-byte fingerprint slots, zero meaning empty.
    /// </summary>
    public sealed class CuckooSubFilter
    {
        #region Public-Members

        /// <summary>Number of buckets.</summary>
        public ulong NumBuckets { get; }

        /// <summary>Slots per bucket.</summary>
        public byte BucketSize { get; }

        /// <summary>The slots, bucket after bucket.</summary>
        public SketchBytes Data { get; }

        /// <summary>Size of the slot array in bytes.</summary>
        public long ByteLength => (long)(NumBuckets * BucketSize);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with zeroed slots.
        /// </summary>
        /// <param name="numBuckets">Bucket count.</param>
        /// <param name="bucketSize">Slots per bucket.</param>
        /// <param name="tracker">The filter's page tracker.</param>
        public CuckooSubFilter(ulong numBuckets, byte bucketSize, SketchPageTracker tracker)
        {
            NumBuckets = numBuckets;
            BucketSize = bucketSize;
            Data = new SketchBytes((long)(numBuckets * bucketSize), tracker);
        }

        #endregion
    }
}
