namespace PepperX.Core.Enums
{
    /// <summary>
    /// How a sorted-set range is addressed.
    /// </summary>
    public enum SortedSetRangeKindEnum
    {
        /// <summary>
        /// By rank (index), the default for <c>ZRANGE</c>.
        /// </summary>
        Rank,

        /// <summary>
        /// By score (<c>BYSCORE</c>, <c>ZRANGEBYSCORE</c>).
        /// </summary>
        Score,

        /// <summary>
        /// By member bytes (<c>BYLEX</c>, <c>ZRANGEBYLEX</c>).
        /// </summary>
        Lex
    }
}
