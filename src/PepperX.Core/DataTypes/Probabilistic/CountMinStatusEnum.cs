namespace PepperX.Core.DataTypes.Probabilistic
{
    /// <summary>
    /// Outcome of a count-min increment (RedisBloom's <c>CMSStatus</c>).
    /// </summary>
    public enum CountMinStatusEnum
    {
        /// <summary>
        /// Applied.
        /// </summary>
        Ok = 0,

        /// <summary>
        /// A cell or the total would exceed its maximum; nothing changed (<c>CMS: INCRBY overflow</c>).
        /// </summary>
        Overflow = 1,

        /// <summary>
        /// A cell or the total would go below zero; nothing changed (<c>CMS: INCRBY underflow</c>).
        /// </summary>
        Underflow = 2
    }
}
