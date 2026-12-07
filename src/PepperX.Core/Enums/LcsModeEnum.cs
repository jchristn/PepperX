namespace PepperX.Core.Enums
{
    /// <summary>
    /// What <c>LCS</c> returns.
    /// </summary>
    public enum LcsModeEnum
    {
        /// <summary>
        /// The longest common subsequence itself.
        /// </summary>
        Sequence,

        /// <summary>
        /// Its length (<c>LEN</c>).
        /// </summary>
        Length,

        /// <summary>
        /// The matching ranges (<c>IDX</c>).
        /// </summary>
        Indexes
    }
}
