namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Session lifecycle events for the <c>session_events_total</c> counter (<c>AUTHENTICATION.md</c>, Observability).
    /// </summary>
    public enum SessionEventEnum
    {
        /// <summary>
        /// Session issued.
        /// </summary>
        Issued,

        /// <summary>
        /// Token refreshed.
        /// </summary>
        Refreshed,

        /// <summary>
        /// Session revoked or logged out.
        /// </summary>
        Revoked,

        /// <summary>
        /// Session presented after expiry.
        /// </summary>
        Expired
    }
}
