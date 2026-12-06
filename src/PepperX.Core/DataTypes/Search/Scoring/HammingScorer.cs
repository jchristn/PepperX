namespace PepperX.Core.DataTypes.Search.Scoring
{
    using System.Numerics;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// <c>HAMMING</c>: 1 / (1 + the Hamming distance between the query <c>PAYLOAD</c> and the document payload), or 0
    /// when either is missing or their lengths differ.
    /// </summary>
    public sealed class HammingScorer : SearchScorer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "HAMMING";

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override double Score(SearchScoringContext context, SearchIndexResult result, SearchDocumentMetadata document, double minScore, ref SearchScoreExplanation? explanation)
        {
            byte[]? q = context.QueryPayload;
            byte[]? d = document.Payload;
            if (d == null || d.Length == 0 || q == null || d.Length != q.Length)
            {
                if (explanation != null) explanation.Text = "Payloads provided to scorer vary in length";
                return 0;
            }
            long bits = 0;
            for (int i = 0; i < q.Length; i++) bits += BitOperations.PopCount((uint)(q[i] ^ d[i]));
            double score = 1.0 / (bits + 1);
            if (explanation != null)
            {
                explanation.Text = "String length is " + D(q.Length) + ". Bit count is " + D(bits) + ". Result is (1 / count + 1) = " + F2(score);
            }
            return score;
        }

        #endregion
    }
}
