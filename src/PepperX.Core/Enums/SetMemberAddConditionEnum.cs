namespace PepperX.Core.Enums
{
    /// <summary>
    /// The condition on an <c>SADDEX</c> write, all or nothing over the given members.
    /// </summary>
    public enum SetMemberAddConditionEnum
    {
        /// <summary>
        /// Unconditional.
        /// </summary>
        Always,

        /// <summary>
        /// <c>MNX</c>: only when none of the members exist.
        /// </summary>
        IfNoneExist,

        /// <summary>
        /// <c>MXX</c>: only when all of the members exist.
        /// </summary>
        IfAllExist
    }
}
