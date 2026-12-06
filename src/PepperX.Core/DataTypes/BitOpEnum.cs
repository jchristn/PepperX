namespace PepperX.Core.DataTypes
{
    /// <summary>
    /// BITOP operations supported by the pinned Redis (8.12.1).
    /// </summary>
    public enum BitOpEnum
    {
        /// <summary>
        /// Bitwise AND of every source.
        /// </summary>
        And,

        /// <summary>
        /// Bitwise OR of every source.
        /// </summary>
        Or,

        /// <summary>
        /// Bitwise XOR of every source.
        /// </summary>
        Xor,

        /// <summary>
        /// Bitwise NOT of a single source.
        /// </summary>
        Not,

        /// <summary>
        /// Bits of the first source that are in none of the others.
        /// </summary>
        Diff,

        /// <summary>
        /// Bits in one or more of the other sources that are not in the first.
        /// </summary>
        Diff1,

        /// <summary>
        /// Bits of the first source that are in at least one of the others.
        /// </summary>
        AndOr,

        /// <summary>
        /// Bits set in exactly one source.
        /// </summary>
        One
    }
}
