namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;

    /// <summary>
    /// RedisBloom's Bloom chain options (<c>BLOOM_OPT_*</c>), stored as-is in the <c>BF.SCANDUMP</c> header.
    /// Filters created by commands use <see cref="NoRound"/> and <see cref="Force64"/>, plus
    /// <see cref="NoScaling"/> when non-scaling; the others appear only in filters loaded from old dumps.
    /// </summary>
    [Flags]
    public enum BloomOptionsEnum : uint
    {
        /// <summary>
        /// None.
        /// </summary>
        None = 0,

        /// <summary>
        /// Size the bit array exactly instead of rounding up to a power of two.
        /// </summary>
        NoRound = 1,

        /// <summary>
        /// The capacity argument is a bit count exponent.
        /// </summary>
        EntriesIsBits = 2,

        /// <summary>
        /// Hash with 64-bit MurmurHash64A instead of 32-bit MurmurHash2.
        /// </summary>
        Force64 = 4,

        /// <summary>
        /// Never add sub-filters.
        /// </summary>
        NoScaling = 8
    }
}
