namespace PepperX.Core.Analytics
{
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;

    /// <summary>
    /// One counted dimension value of the recorder (a status code, error kind, client name, or operation status
    /// code for one protocol). Resolved once with <see cref="AnalyticsRecorder.GetDimension"/> and counted with
    /// <see cref="AnalyticsRecorder.RecordDimension(AnalyticsDimensionCell)"/>, which allocates nothing. The count is
    /// striped by processor (a client name cell is counted on every request of its connections).
    /// </summary>
    public sealed class AnalyticsDimensionCell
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
        /// Value; <c>(other)</c> for the cell that takes values past the cap.
        /// </summary>
        public string Value { get; }

        #endregion

        #region Internal-Members

        internal readonly StripedCounter Count;

        #endregion

        #region Constructors-and-Factories

        internal AnalyticsDimensionCell(AnalyticsDimensionKindEnum kind, AnalyticsProtocolEnum protocol, string value, int stripes)
        {
            Count = new StripedCounter(stripes);
            Kind = kind;
            Protocol = protocol;
            Value = value;
        }

        #endregion
    }
}
