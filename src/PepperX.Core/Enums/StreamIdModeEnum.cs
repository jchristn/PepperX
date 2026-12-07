namespace PepperX.Core.Enums
{
    /// <summary>
    /// How <c>XADD</c> chooses the new entry's id.
    /// </summary>
    public enum StreamIdModeEnum
    {
        /// <summary>
        /// <c>*</c>: generated from the clock and the last id.
        /// </summary>
        Auto,

        /// <summary>
        /// <c>ms-*</c>: the given milliseconds with a generated sequence.
        /// </summary>
        AutoSequence,

        /// <summary>
        /// A full id.
        /// </summary>
        Explicit
    }
}
