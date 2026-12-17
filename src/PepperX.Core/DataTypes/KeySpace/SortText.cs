namespace PepperX.Core.DataTypes
{
    using System;

    /// <summary>
    /// The order of <c>SORT ... ALPHA</c>.
    /// </summary>
    internal static class SortText
    {
        #region Internal-Methods

        /// <summary>
        /// Compare two texts. Redis compares them as C strings, up to a NUL, unless it stores the result.
        /// </summary>
        /// <param name="a">First.</param>
        /// <param name="b">Second.</param>
        /// <param name="store">Whether the result is stored.</param>
        /// <returns>Comparison: -1, 0, or 1.</returns>
        internal static int Compare(byte[] a, byte[] b, bool store)
        {
            ReadOnlySpan<byte> first = a;
            ReadOnlySpan<byte> second = b;
            if (!store)
            {
                int end = first.IndexOf((byte)0);
                if (end >= 0) first = first.Slice(0, end);
                end = second.IndexOf((byte)0);
                if (end >= 0) second = second.Slice(0, end);
            }
            return Math.Sign(first.SequenceCompareTo(second));
        }

        #endregion
    }
}
