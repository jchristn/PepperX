namespace PepperX.Core.DataTypes.Search.Scoring
{
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// <c>DOCSCORE</c>: the document's score.
    /// </summary>
    public sealed class DocScoreScorer : SearchScorer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "DOCSCORE";

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override double Score(SearchScoringContext context, SearchIndexResult result, SearchDocumentMetadata document, double minScore, ref SearchScoreExplanation? explanation)
        {
            if (explanation != null) explanation.Text = "Document's score is " + F2(document.Score);
            return document.Score;
        }

        #endregion
    }
}
