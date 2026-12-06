namespace PepperX.Core.Analytics
{
    using PepperX.Core.Enums;

    /// <summary>
    /// A recorder series: one protocol and operation. Resolved once per operation through
    /// <see cref="AnalyticsRecorder.GetSeries"/> and passed to <see cref="AnalyticsRecorder.Record"/>, so recording
    /// does no lookup. Each handle owns three status-class slots, each with up to
    /// <see cref="AnalyticsRecorder.Stripes"/> stripes allocated the first time they are recorded on. Valid for
    /// the life of its recorder.
    /// </summary>
    public sealed class AnalyticsSeriesHandle
    {
        #region Public-Members

        /// <summary>
        /// Dense id within the recorder, in registration order.
        /// </summary>
        public int Id { get; }

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; }

        /// <summary>
        /// Operation name, or <c>(other)</c> for the overflow series.
        /// </summary>
        public string Operation { get; }

        /// <summary>
        /// True for the per-protocol <c>(other)</c> series that takes everything past the series cap.
        /// </summary>
        public bool IsOverflow { get; }

        #endregion

        #region Internal-Members

        /// <summary>
        /// Stripe arrays, indexed by status class then stripe. Elements start null.
        /// </summary>
        internal readonly AnalyticsStripe?[][] Slots;

        #endregion

        #region Constructors-and-Factories

        internal AnalyticsSeriesHandle(int id, AnalyticsProtocolEnum protocol, string operation, bool isOverflow, int stripes)
        {
            Id = id;
            Protocol = protocol;
            Operation = operation;
            IsOverflow = isOverflow;
            Slots = new AnalyticsStripe?[3][];
            for (int i = 0; i < 3; i++) Slots[i] = new AnalyticsStripe?[stripes];
        }

        #endregion
    }
}
