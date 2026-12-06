namespace PepperX.Core.DataTypes
{
    using System;

    /// <summary>
    /// One end of a sorted-set lexicographical range (<c>ZRANGEBYLEX</c> and the rest): <c>-</c> (negative
    /// infinity), <c>+</c> (positive infinity), <c>[member</c> (inclusive), or <c>(member</c> (exclusive).
    /// Members compare as unsigned bytes, as Redis's <c>memcmp</c> does.
    /// </summary>
    public sealed class LexBound
    {
        #region Public-Members

        /// <summary>
        /// Whether this is <c>-</c>.
        /// </summary>
        public bool IsNegativeInfinity { get; }

        /// <summary>
        /// Whether this is <c>+</c>.
        /// </summary>
        public bool IsPositiveInfinity { get; }

        /// <summary>
        /// The member bytes for a finite bound.
        /// </summary>
        public byte[] Member { get; }

        /// <summary>
        /// Whether a finite bound excludes <see cref="Member"/>.
        /// </summary>
        public bool Exclusive { get; }

        #endregion

        #region Constructors-and-Factories

        private LexBound(bool negInf, bool posInf, byte[] member, bool exclusive)
        {
            IsNegativeInfinity = negInf;
            IsPositiveInfinity = posInf;
            Member = member;
            Exclusive = exclusive;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a bound (Redis <c>zslParseLexRangeItem</c>).
        /// </summary>
        /// <param name="arg">Argument bytes.</param>
        /// <param name="bound">Parsed bound.</param>
        /// <returns>False when invalid (Redis replies <c>ERR min or max not valid string range item</c>).</returns>
        public static bool TryParse(ReadOnlySpan<byte> arg, out LexBound? bound)
        {
            bound = null;
            if (arg.Length == 0) return false;
            switch (arg[0])
            {
                case (byte)'+':
                    if (arg.Length != 1) return false;
                    bound = new LexBound(false, true, Array.Empty<byte>(), true);
                    return true;
                case (byte)'-':
                    if (arg.Length != 1) return false;
                    bound = new LexBound(true, false, Array.Empty<byte>(), true);
                    return true;
                case (byte)'(':
                    bound = new LexBound(false, false, arg.Slice(1).ToArray(), true);
                    return true;
                case (byte)'[':
                    bound = new LexBound(false, false, arg.Slice(1).ToArray(), false);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Whether a member is at or above this bound used as a minimum.
        /// </summary>
        /// <param name="member">Member bytes.</param>
        /// <returns>True when within.</returns>
        public bool AllowsAsMin(ReadOnlySpan<byte> member)
        {
            if (IsNegativeInfinity) return true;
            if (IsPositiveInfinity) return false;
            int cmp = member.SequenceCompareTo(Member);
            return Exclusive ? cmp > 0 : cmp >= 0;
        }

        /// <summary>
        /// Whether a member is at or below this bound used as a maximum.
        /// </summary>
        /// <param name="member">Member bytes.</param>
        /// <returns>True when within.</returns>
        public bool AllowsAsMax(ReadOnlySpan<byte> member)
        {
            if (IsPositiveInfinity) return true;
            if (IsNegativeInfinity) return false;
            int cmp = member.SequenceCompareTo(Member);
            return Exclusive ? cmp < 0 : cmp <= 0;
        }

        /// <summary>
        /// Whether a min and max describe an empty range.
        /// </summary>
        /// <param name="min">Minimum.</param>
        /// <param name="max">Maximum.</param>
        /// <returns>True when nothing can satisfy both.</returns>
        public static bool IsEmptyRange(LexBound min, LexBound max)
        {
            if (min.IsPositiveInfinity || max.IsNegativeInfinity) return true;
            if (min.IsNegativeInfinity || max.IsPositiveInfinity) return false;
            int cmp = new ReadOnlySpan<byte>(min.Member).SequenceCompareTo(max.Member);
            return cmp > 0 || (cmp == 0 && (min.Exclusive || max.Exclusive));
        }

        #endregion
    }
}
