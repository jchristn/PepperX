namespace PepperX.Core.Enums
{
    /// <summary>
    /// Which members <c>ZMOVE</c> moves.
    /// </summary>
    public enum SortedSetMoveSelectionEnum
    {
        /// <summary>
        /// <c>MIN</c>: the lowest-scoring members.
        /// </summary>
        Min,

        /// <summary>
        /// <c>MAX</c>: the highest-scoring members.
        /// </summary>
        Max,

        /// <summary>
        /// <c>BYSCORE min max</c>: members in a score range.
        /// </summary>
        Score
    }
}
