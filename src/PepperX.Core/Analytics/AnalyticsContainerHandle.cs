namespace PepperX.Core.Analytics
{
    using PepperX.Core.Enums;

    /// <summary>
    /// A recorder container accumulator: one container and protocol, holding a count, an error count, bytes in
    /// and out, and a total-time histogram. Striped by processor like a series (one status class rather than
    /// three), with each stripe allocated the first time it is recorded on, because every request of a busy
    /// container lands here from every core. Resolved through
    /// <see cref="AnalyticsRecorder.GetContainer(string, AnalyticsProtocolEnum)"/> (RESP caches it per connection) and valid for the life of its
    /// recorder.
    /// </summary>
    public sealed class AnalyticsContainerHandle
    {
        #region Public-Members

        /// <summary>
        /// Container id, or <c>(other)</c> for the overflow accumulator.
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; }

        /// <summary>
        /// True for the per-protocol <c>(other)</c> accumulator that takes everything past the container cap.
        /// </summary>
        public bool IsOverflow { get; }

        #endregion

        #region Internal-Members

        /// <summary>
        /// Per-processor stripes, null until first recorded on.
        /// </summary>
        internal readonly AnalyticsContainerStripe?[] Stripes;

        /// <summary>
        /// Estimated heap bytes of one accumulator before any stripe is allocated, excluding the container id string.
        /// </summary>
        /// <param name="stripes">Stripe count.</param>
        /// <returns>Bytes.</returns>
        internal static long BaseBytes(int stripes)
        {
            return 48 + (24 + 8L * stripes) + 64;
        }

        #endregion

        #region Constructors-and-Factories

        internal AnalyticsContainerHandle(string containerId, AnalyticsProtocolEnum protocol, bool isOverflow, int stripes)
        {
            ContainerId = containerId;
            Protocol = protocol;
            IsOverflow = isOverflow;
            Stripes = new AnalyticsContainerStripe?[stripes];
        }

        #endregion
    }
}
