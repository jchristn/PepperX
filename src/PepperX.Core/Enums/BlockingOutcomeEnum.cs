namespace PepperX.Core.Enums
{
    /// <summary>
    /// How a blocked command ended.
    /// </summary>
    public enum BlockingOutcomeEnum
    {
        /// <summary>
        /// A retry produced a reply (data, or an error such as <c>NOGROUP</c>).
        /// </summary>
        Served,

        /// <summary>
        /// The timeout passed with nothing to serve.
        /// </summary>
        TimedOut,

        /// <summary>
        /// <c>CLIENT UNBLOCK id TIMEOUT</c>: reply as if the timeout passed.
        /// </summary>
        UnblockedTimeout,

        /// <summary>
        /// <c>CLIENT UNBLOCK id ERROR</c>: reply with the <c>UNBLOCKED</c> error.
        /// </summary>
        UnblockedError,

        /// <summary>
        /// The connection closed or the node is shutting down.
        /// </summary>
        Cancelled
    }
}
