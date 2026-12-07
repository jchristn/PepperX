namespace PepperX.Core.Enums
{
    /// <summary>
    /// A condition on whether a member is present in a destination (<c>ZMOVEMEMBER NX|XX</c>).
    /// </summary>
    public enum MemberPresenceConditionEnum
    {
        /// <summary>
        /// No condition.
        /// </summary>
        Always,

        /// <summary>
        /// <c>NX</c>: only members absent from the destination.
        /// </summary>
        IfAbsent,

        /// <summary>
        /// <c>XX</c>: only members present in the destination.
        /// </summary>
        IfPresent
    }
}
