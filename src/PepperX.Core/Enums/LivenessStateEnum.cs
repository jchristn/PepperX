namespace PepperX.Core.Enums
{
    /// <summary>
    /// Health of a registered liveness loop (archive/FILE_PROTOCOLS_PLAN.md F27).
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
        /// It has not ticked for three expected intervals or more, or it has never ticked since it was registered that long ago.
        /// </summary>
        Stalled,

        /// <summary>
        /// It was stopped (its service was disposed).
        /// </summary>
        Stopped
    }
}
