namespace PepperX.Core.DataTypes.Search.Scoring
{
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// <c>TFIDF</c> (term frequency normalized by the document's highest term frequency) and <c>TFIDF.DOCNORM</c>
    /// (normalized by document length): sum of weight times frequency times IDF over the matched terms, times the
    /// document score, divided by the norm and by the slop.
    /// </summary>
    public sealed class TfIdfScorer : SearchScorer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => _DocNorm ? "TFIDF.DOCNORM" : "TFIDF";

        #endregion

        #region Private-Members

        private readonly bool _DocNorm;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="docNorm">True for <c>TFIDF.DOCNORM</c>.</param>
        public TfIdfScorer(bool docNorm)
        {
            _DocNorm = docNorm;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override double Score(SearchScoringContext context, SearchIndexResult result, SearchDocumentMetadata document, double minScore, ref SearchScoreExplanation? explanation)
        {
            if (document.Score == 0)
            {
                if (explanation != null) explanation.Text = "Document score is 0";
                return 0;
            }
            int norm = _DocNorm ? document.DocLength : document.MaxTermFrequency;
            if (norm == 0)
            {
                if (explanation != null) explanation.Text = "Document " + (_DocNorm ? "length" : "max frequency") + " is 0";
                return 0;
            }
            double raw = Recursive(result, explanation);
            double tfidf = document.Score * raw / norm;
            CreateParent(ref explanation);
            if (tfidf < minScore)
            {
                if (explanation != null) explanation.Text = "TFIDF score of " + F2(tfidf) + " is smaller than minimum score " + F2(minScore);
                return 0;
            }
            int slop = result.MinOffsetDelta();
            tfidf /= slop;
            if (explanation != null)
            {
                explanation.Text = "Final TFIDF : words TFIDF " + F2(raw) + " * document score " + F2(document.Score) + " / norm " + D(norm) + " / slop " + D(slop);
            }
            return tfidf;
        }

        #endregion

        #region Private-Methods

        private static double Recursive(SearchIndexResult r, SearchScoreExplanation? exp)
        {
            if (r.Kind == SearchResultKindEnum.Term)
            {
                double idf = r.Idf;
                double res = r.Weight * r.Frequency * idf;
                if (exp != null) exp.Text = "(TFIDF " + F2(res) + " = Weight " + F2(r.Weight) + " * TF " + D(r.Frequency) + " * IDF " + F2(idf) + ")";
                return res;
            }
            if (r.IsAggregate())
            {
                double ret = 0;
                if (exp == null)
                {
                    for (int i = 0; i < r.Children.Count; i++) ret += Recursive(r.Children[i], null);
                }
                else
                {
                    AddChildren(exp, r.Children.Count);
                    for (int i = 0; i < r.Children.Count; i++) ret += Recursive(r.Children[i], exp.Children[i]);
                    exp.Text = "(Weight " + F2(r.Weight) + " * total children TFIDF " + F2(ret) + ")";
                }
                return r.Weight * ret;
            }
            if (exp != null) exp.Text = "(TFIDF " + F2(r.Weight * r.Frequency) + " = Weight " + F2(r.Weight) + " * Frequency " + D(r.Frequency) + ")";
            return r.Weight * r.Frequency;
        }

        #endregion
    }
}
