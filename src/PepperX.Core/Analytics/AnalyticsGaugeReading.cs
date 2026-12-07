namespace PepperX.Core.Analytics
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// One gauge reading taken by the sampler (M25.5): a metric, its dimension, whether it is cluster scope (one
    /// node samples it for the cluster) or node scope, and the value.
    /// </summary>
    public sealed class AnalyticsGaugeReading
    {
        #region Public-Members

        /// <summary>
        /// Gauge.
        /// </summary>
        public AnalyticsGaugeEnum Metric { get; set; } = AnalyticsGaugeEnum.Connections;

        /// <summary>
        /// Dimension: protocol, container id, or value type; empty when none.
        /// </summary>
        public string Dimension { get; set; } = String.Empty;

        /// <summary>
        /// True for a cluster-scope gauge (written with an empty scope node id).
        /// </summary>
        public bool ClusterScope { get; set; } = false;

        /// <summary>
        /// Value.
        /// </summary>
        public long Value { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsGaugeReading()
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="metric">Gauge.</param>
        /// <param name="dimension">Dimension.</param>
        /// <param name="clusterScope">Cluster scope.</param>
        /// <param name="value">Value.</param>
        public AnalyticsGaugeReading(AnalyticsGaugeEnum metric, string? dimension, bool clusterScope, long value)
        {
            Metric = metric;
            Dimension = dimension ?? String.Empty;
            ClusterScope = clusterScope;
            Value = value;
        }

        #endregion
    }
}
