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
    }
}
