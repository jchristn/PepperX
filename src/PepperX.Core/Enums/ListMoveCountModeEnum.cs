namespace PepperX.Core.Enums
{
    /// <summary>
    /// How many elements <c>LMOVEM</c> moves.
    /// </summary>
    public enum ListMoveCountModeEnum
    {
        /// <summary>
        /// No count block: exactly one element, replied as a one-element array.
        /// </summary>
        One,

        /// <summary>
        /// <c>COUNT n</c>: up to n elements.
        /// </summary>
        UpTo,

        /// <summary>
        /// <c>EXACTLY n</c>: n elements or none (nil when the source has fewer).
        /// </summary>
        Exactly
    }
}
