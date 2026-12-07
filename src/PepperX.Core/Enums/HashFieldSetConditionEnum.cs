namespace PepperX.Core.Enums
{
    /// <summary>
    /// The condition on an <c>HSETEX</c> write.
    /// </summary>
    public enum HashFieldSetConditionEnum
    {
        /// <summary>
        /// Unconditional.
        /// </summary>
        Always,

        /// <summary>
        /// <c>FNX</c>: only when none of the fields exist.
        /// </summary>
        IfNoneExist,

        /// <summary>
        /// <c>FXX</c>: only when all of the fields exist.
        /// </summary>
        IfAllExist
    }
}
