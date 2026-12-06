namespace PepperX.Core.Analytics
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A dimension count of one bucket (a row of <c>analytics_dimension_counts</c> without its tier, bucket, and
    /// node): how many requests of a protocol carried a status code, error kind, client name, or operation status
    /// code.
    /// </summary>
    public sealed class AnalyticsDimensionRollup
    {
        #region Public-Members

        /// <summary>
        /// Kind of value.
        /// </summary>
        public AnalyticsDimensionKindEnum Kind { get; }

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; }

        /// <summary>
        /// Value.
        /// </summary>
        public string Value { get; }

        /// <summary>
        /// Requests counted.
        /// </summary>
        public long Count { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty row.
        /// </summary>
        /// <param name="kind">Kind of value.</param>
        /// <param name="protocol">Protocol.</param>
        /// <param name="value">Value.</param>
        public AnalyticsDimensionRollup(AnalyticsDimensionKindEnum kind, AnalyticsProtocolEnum protocol, string value)
        {
            Kind = kind;
            Protocol = protocol;
            Value = value ?? throw new ArgumentNullException(nameof(value));
        }

        #endregion
    }
}
