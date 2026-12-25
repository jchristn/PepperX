namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Health of a liveness loop.
    /// </summary>
    public enum LivenessStateEnum
    {
        /// <summary>
        /// It ticked within its expected interval and its last tick did not fail.
        /// </summary>
        Healthy,

        /// <summary>
        /// Its last tick failed, or it has not ticked for more than two expected intervals (but less than three).
        /// </summary>
        Degraded,

        /// <summary>
        /// It has not ticked for three expected intervals or more.
        /// </summary>
        Stalled,

        /// <summary>
        /// It was stopped (its service was disposed).
        /// </summary>
        Stopped
    }
}
