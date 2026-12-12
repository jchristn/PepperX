namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// The gauges sampled per container: their sample rows carry the container id as the dimension, so a
    /// container filter applies to them. Every other gauge is node or cluster scope. Thread-safe.
    /// </summary>
    public static class AnalyticsContainerGauges
    {
        #region Public-Members

        /// <summary>
        /// Every per-container gauge.
        /// </summary>
        public static IReadOnlyList<AnalyticsGaugeEnum> All
        {
            get
            {
                return _All;
            }
        }

        #endregion

        #region Private-Members

        private static readonly AnalyticsGaugeEnum[] _All = new AnalyticsGaugeEnum[]
        {
            AnalyticsGaugeEnum.MultipartUploadsActive, AnalyticsGaugeEnum.MultipartStagedBytes,
            AnalyticsGaugeEnum.ContainerObjects, AnalyticsGaugeEnum.ContainerBytes,
            AnalyticsGaugeEnum.ContainerNoncurrentVersions, AnalyticsGaugeEnum.ContainerNoncurrentBytes, AnalyticsGaugeEnum.ContainerDeleteMarkers,
            AnalyticsGaugeEnum.CacheHits, AnalyticsGaugeEnum.CacheMisses, AnalyticsGaugeEnum.CacheEvictions
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a gauge is sampled per container.
        /// </summary>
        /// <param name="metric">Gauge.</param>
        /// <returns>True for a per-container gauge.</returns>
        public static bool Contains(AnalyticsGaugeEnum metric)
        {
            return Array.IndexOf(_All, metric) >= 0;
        }

        #endregion
    }
}
