namespace PepperX.Core.DataTypes.Envelopes
{
    using System;

    /// <summary>
    /// One sorted set member and its score.
    /// </summary>
    public sealed class SortedSetEntry
    {
        /// <summary>
        /// Member bytes.
        /// </summary>
        public byte[] Member { get; }

        /// <summary>
        /// Score (never NaN; <c>-0</c> is stored as <c>0</c>, as Redis stores it).
        /// </summary>
        public double Score { get; }

        /// <summary>
        /// Instantiate an entry.
        /// </summary>
        /// <param name="member">Member bytes.</param>
        /// <param name="score">Score.</param>
        public SortedSetEntry(byte[] member, double score)
        {
            if (Double.IsNaN(score)) throw new ArgumentOutOfRangeException(nameof(score), "A sorted set score cannot be NaN.");
            Member = member ?? throw new ArgumentNullException(nameof(member));
            Score = score == 0 ? 0.0 : score;
        }

        /// <summary>
        /// Redis order: score, then member bytes.
        /// </summary>
        /// <param name="a">First.</param>
        /// <param name="b">Second.</param>
        /// <returns>Negative, zero, or positive.</returns>
        public static int Compare(SortedSetEntry a, SortedSetEntry b)
        {
            int c = a.Score.CompareTo(b.Score);
            return c != 0 ? c : ByteOrder.CompareBytes(a.Member, b.Member);
        }
    }
}
