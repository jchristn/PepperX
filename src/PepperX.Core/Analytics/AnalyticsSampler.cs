namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Folds gauge readings into the open bucket of every tier (M25.5) as last, min, max, sum, and count, and
    /// writes the four tiers' rows after every sample. The first time a bucket is touched its stored rows are read
    /// back and continued, so a restart, or the cluster sampler moving to another node, keeps the bucket's earlier
    /// readings. Calls are serialized by the host.
    /// </summary>
    public sealed class AnalyticsSampler
    {
        #region Public-Members

        /// <summary>
        /// Node id written on node-scope rows.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// Samples taken since start.
        /// </summary>
        public long SamplesTaken
        {
            get
            {
                return Interlocked.Read(ref _SamplesTaken);
            }
        }

        /// <summary>
        /// Time of the most recent sample, UTC.
        /// </summary>
        public DateTime LastSampleUtc { get; private set; } = DateTime.MinValue;

        #endregion

        #region Private-Members

        private readonly IAnalyticsStore _Store;
        private readonly DateTime[] _OpenBucket = new DateTime[4];
        private readonly Dictionary<string, AnalyticsSampleRow>[] _Open = new Dictionary<string, AnalyticsSampleRow>[4];
        private long _SamplesTaken = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="nodeId">Node id.</param>
        public AnalyticsSampler(IAnalyticsStore store, string nodeId)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            NodeId = nodeId ?? String.Empty;
            for (int i = 0; i < 4; i++)
            {
                _Open[i] = new Dictionary<string, AnalyticsSampleRow>(StringComparer.Ordinal);
                _OpenBucket[i] = DateTime.MinValue;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Fold readings taken at <paramref name="nowUtc"/> into every tier and write the touched rows.
        /// </summary>
        /// <param name="readings">Readings.</param>
        /// <param name="nowUtc">When they were taken, UTC.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows written.</returns>
        public async Task<int> SampleAsync(IReadOnlyList<AnalyticsGaugeReading> readings, DateTime nowUtc, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(readings);
            List<AnalyticsSampleRow> touched = new List<AnalyticsSampleRow>();
            for (int i = 0; i < 4; i++)
            {
                int tier = AnalyticsTiers.Minutes[i];
                DateTime bucket = AnalyticsTiers.Floor(nowUtc, tier);
                if (bucket != _OpenBucket[i]) await OpenBucketAsync(i, tier, bucket, token).ConfigureAwait(false);

                foreach (AnalyticsGaugeReading reading in readings)
                {
                    string scope = reading.ClusterScope ? String.Empty : NodeId;
                    string key = Key(scope, reading);
                    AnalyticsSampleRow? row;
                    if (!_Open[i].TryGetValue(key, out row))
                    {
                        row = new AnalyticsSampleRow { Tier = tier, BucketUtc = bucket, ScopeNodeId = scope, Metric = reading.Metric, Dimension = reading.Dimension };
                        _Open[i][key] = row;
                    }
                    row.Add(reading.Value);
                    touched.Add(row);
                }
            }

            if (touched.Count > 0) await _Store.WriteSamplesAsync(touched, token).ConfigureAwait(false);
            Interlocked.Increment(ref _SamplesTaken);
            LastSampleUtc = nowUtc;
            return touched.Count;
        }

        /// <summary>
        /// Forget the open rows (after a reset of the store).
        /// </summary>
        public void Clear()
        {
            for (int i = 0; i < 4; i++)
            {
                _Open[i].Clear();
                _OpenBucket[i] = DateTime.MinValue;
            }
        }

        #endregion

        #region Private-Methods

        private async Task OpenBucketAsync(int index, int tier, DateTime bucket, CancellationToken token)
        {
            _Open[index].Clear();
            _OpenBucket[index] = bucket;
            List<AnalyticsSampleRow> stored = await _Store.ReadSamplesAsync(tier, bucket, bucket.AddMinutes(tier), null, token).ConfigureAwait(false);
            foreach (AnalyticsSampleRow row in stored)
            {
                // Continue this node's rows and the cluster rows; another node's node-scope rows are its own.
                if (row.ScopeNodeId.Length > 0 && !String.Equals(row.ScopeNodeId, NodeId, StringComparison.Ordinal)) continue;
                _Open[index][row.ScopeNodeId + "\u001f" + (int)row.Metric + "\u001f" + row.Dimension] = row;
            }
        }

        private static string Key(string scope, AnalyticsGaugeReading reading)
        {
            return scope + "\u001f" + (int)reading.Metric + "\u001f" + reading.Dimension;
        }

        #endregion
    }
}
