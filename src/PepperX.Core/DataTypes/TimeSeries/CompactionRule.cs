namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.IO;

    /// <summary>
    /// A compaction rule of a source series (<c>TS.CREATERULE</c>): the destination key, aggregation, bucket
    /// duration, and alignment, plus the running state of the current bucket (its start and aggregation context),
    /// which compaction inside each write updates and which must be persisted with the rule
    /// (<see cref="WriteState"/>, <see cref="ReadState"/>). Not thread safe.
    /// </summary>
    public sealed class CompactionRule
    {
        #region Public-Members

        /// <summary>
        /// Destination key.
        /// </summary>
        public string DestinationKey { get; set; } = String.Empty;

        /// <summary>
        /// Aggregation.
        /// </summary>
        public TimeSeriesAggregationEnum Aggregation
        {
            get
            {
                return _Aggregation;
            }
            set
            {
                _Aggregation = value;
                Context = new TimeSeriesAggregator(value);
            }
        }

        /// <summary>
        /// Bucket duration in milliseconds (positive).
        /// </summary>
        public long BucketDurationMs { get; set; } = 1;

        /// <summary>
        /// Bucket alignment timestamp (<c>alignTimestamp</c>, default 0).
        /// </summary>
        public long AlignmentMs { get; set; } = 0;

        /// <summary>
        /// Start of the bucket being aggregated, or -1 before the first sample after the rule was created.
        /// </summary>
        public long StartCurrentTimeBucket { get; set; } = -1;

        /// <summary>
        /// Whether the current bucket has a sample valid for the aggregation.
        /// </summary>
        public bool ValidSamplesInBucket { get; set; } = false;

        /// <summary>
        /// Aggregation context of the current bucket.
        /// </summary>
        public TimeSeriesAggregator Context { get; set; } = new TimeSeriesAggregator(TimeSeriesAggregationEnum.Avg);

        #endregion

        #region Private-Members

        private TimeSeriesAggregationEnum _Aggregation = TimeSeriesAggregationEnum.Avg;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CompactionRule()
        {
        }

        /// <summary>
        /// Instantiate a new rule with an empty bucket state.
        /// </summary>
        /// <param name="destinationKey">Destination key.</param>
        /// <param name="aggregation">Aggregation.</param>
        /// <param name="bucketDurationMs">Bucket duration.</param>
        /// <param name="alignmentMs">Alignment.</param>
        public CompactionRule(string destinationKey, TimeSeriesAggregationEnum aggregation, long bucketDurationMs, long alignmentMs)
        {
            DestinationKey = destinationKey ?? throw new ArgumentNullException(nameof(destinationKey));
            Aggregation = aggregation;
            BucketDurationMs = bucketDurationMs;
            AlignmentMs = alignmentMs;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The bucket state as bytes (bucket start, validity flag, aggregation context), for the rule row
        /// (Durable) and the value snapshot.
        /// </summary>
        /// <returns>State bytes.</returns>
        public byte[] WriteState()
        {
            using (MemoryStream ms = new MemoryStream())
            {
                using (BinaryWriter w = new BinaryWriter(ms))
                {
                    w.Write((byte)1);
                    w.Write(StartCurrentTimeBucket);
                    w.Write(ValidSamplesInBucket);
                    Context.WriteState(w);
                }
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Restore the bucket state written by <see cref="WriteState"/>; null or empty resets it.
        /// </summary>
        /// <param name="state">State bytes.</param>
        public void ReadState(byte[]? state)
        {
            if (state == null || state.Length == 0)
            {
                StartCurrentTimeBucket = -1;
                ValidSamplesInBucket = false;
                Context = new TimeSeriesAggregator(Aggregation);
                return;
            }
            using (MemoryStream ms = new MemoryStream(state, false))
            {
                using (BinaryReader r = new BinaryReader(ms))
                {
                    byte version = r.ReadByte();
                    if (version != 1) throw new InvalidDataException("Unsupported compaction rule state version " + version + ".");
                    StartCurrentTimeBucket = r.ReadInt64();
                    ValidSamplesInBucket = r.ReadBoolean();
                    TimeSeriesAggregator context = TimeSeriesAggregator.ReadState(r);
                    if (context.Type != Aggregation) throw new InvalidDataException("Compaction rule state is for another aggregation.");
                    Context = context;
                }
            }
        }

        /// <summary>
        /// A deep copy (for <c>COPY</c> and envelope export).
        /// </summary>
        /// <returns>Copy.</returns>
        public CompactionRule Clone()
        {
            CompactionRule copy = new CompactionRule(DestinationKey, Aggregation, BucketDurationMs, AlignmentMs);
            copy.StartCurrentTimeBucket = StartCurrentTimeBucket;
            copy.ValidSamplesInBucket = ValidSamplesInBucket;
            copy.Context = Context.Clone();
            return copy;
        }

        #endregion
    }
}
