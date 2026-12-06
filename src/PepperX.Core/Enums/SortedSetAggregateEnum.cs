namespace PepperX.Core.Enums
{
    /// <summary>
    /// How <c>ZUNION</c> and <c>ZINTER</c> combine the weighted scores of a member found in several inputs.
    /// </summary>
    public enum SortedSetAggregateEnum
    {
        /// <summary>
        /// <c>SUM</c> (the default).
        /// </summary>
        Sum,

        /// <summary>
        /// <c>MIN</c>.
        /// </summary>
        Min,

        /// <summary>
        /// <c>MAX</c>.
        /// </summary>
        Max,

        /// <summary>
        /// <c>COUNT</c>: the number of inputs holding the member, times its weights (Redis 8).
        /// </summary>
        Count
    }
}
