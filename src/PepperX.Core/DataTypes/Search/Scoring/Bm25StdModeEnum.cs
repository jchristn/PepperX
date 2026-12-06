namespace PepperX.Core.DataTypes.Search.Scoring
{
    /// <summary>
    /// The variant of <see cref="Bm25StdScorer"/>.
    /// </summary>
    public enum Bm25StdModeEnum
    {
        /// <summary><c>BM25STD</c>.</summary>
        Plain,
        /// <summary><c>BM25STD.TANH</c>.</summary>
        Tanh,
        /// <summary><c>BM25STD.NORM</c>.</summary>
        Max
    }
}
