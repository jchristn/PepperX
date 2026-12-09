namespace PepperX.Core.DataTypes.Geo
{
    /// <summary>
    /// A score-ordered member list that can be searched and scanned by score without materializing an entry per
    /// element, so a geo search only builds entries for the members it keeps (M21).
    /// </summary>
    internal interface IScoreRangeSource
    {
        /// <summary>
        /// The index of the first element whose score is at least <paramref name="min"/>, or the element count
        /// when none is.
        /// </summary>
        /// <param name="min">Minimum score.</param>
        /// <returns>Index.</returns>
        int FirstIndexAtOrAbove(double min);

        /// <summary>
        /// The score of the element at an index.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Score.</returns>
        double ScoreAt(int index);

        /// <summary>
        /// Visit, in order, each element from the first whose score is at least <paramref name="min"/> until the
        /// visitor returns false or the elements run out. No entry is built and no element is copied.
        /// </summary>
        /// <param name="min">Minimum score.</param>
        /// <param name="visitor">Called with each element's score and member bytes; return false to stop.</param>
        void Scan(double min, ScoreRangeVisitor visitor);
    }

    /// <summary>
    /// One element of a <see cref="IScoreRangeSource.Scan"/>.
    /// </summary>
    /// <param name="score">Score.</param>
    /// <param name="member">Member bytes (the stored array; do not modify).</param>
    /// <returns>True to continue.</returns>
    internal delegate bool ScoreRangeVisitor(double score, byte[] member);
}
