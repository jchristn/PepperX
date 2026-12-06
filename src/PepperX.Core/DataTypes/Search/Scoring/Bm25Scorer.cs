namespace PepperX.Core.DataTypes.Search.Scoring
{
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// <c>BM25</c>: RediSearch's legacy, non-standard BM25 (b 0.5, k1 1.2, using the average document length in place
    /// of the length ratio), times the document score, divided by the slop.
    /// </summary>
    public sealed class Bm25Scorer : SearchScorer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "BM25";

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override double Score(SearchScoringContext context, SearchIndexResult result, SearchDocumentMetadata document, double minScore, ref SearchScoreExplanation? explanation)
        {
            double bm25 = Recursive(context, result, explanation);
            double score = document.Score * bm25;
            CreateParent(ref explanation);
            if (score < minScore)
            {
                if (explanation != null) explanation.Text = "BM25 score of " + F2(bm25) + " is smaller than minimum score " + F2(score);
                return 0;
            }
            int slop = result.MinOffsetDelta();
            score /= slop;
            if (explanation != null) explanation.Text = "Final BM25 : words BM25 " + F2(bm25) + " * document score " + F2(document.Score) + " / slop " + D(slop);
            return score;
        }

        #endregion

        #region Private-Methods

        private static double Recursive(SearchScoringContext ctx, SearchIndexResult r, SearchScoreExplanation? exp)
        {
            const float b = 0.5f;
            const float k1 = 1.2f;
            double f = r.Frequency;
            double ret = 0;
            double avg = ctx.AverageDocLength;
            if (r.Kind == SearchResultKindEnum.Term)
            {
                double idf = r.Idf;
                ret = r.Weight * idf * f / (f + k1 * (1.0f - b + b * avg));
                if (exp != null)
                {
                    exp.Text = "(" + F2(ret) + " = Weight " + F2(r.Weight) + " * IDF " + F2(idf) + " * F " + D(r.Frequency) + " / (F " + D(r.Frequency)
                        + " + k1 1.2 * (1 - b 0.5 + b 0.5 * Average Len " + F2(avg) + ")))";
                }
            }
            else if (r.IsAggregate())
            {
                if (exp == null)
                {
                    for (int i = 0; i < r.Children.Count; i++) ret += Recursive(ctx, r.Children[i], null);
                }
                else
                {
                    AddChildren(exp, r.Children.Count);
                    for (int i = 0; i < r.Children.Count; i++) ret += Recursive(ctx, r.Children[i], exp.Children[i]);
                    exp.Text = "(Weight " + F2(r.Weight) + " * children BM25 " + F2(ret) + ")";
                }
                ret *= r.Weight;
            }
            else if (f != 0)
            {
                ret = r.Weight * f / (f + k1 * (1.0f - b + b * avg));
                if (exp != null)
                {
                    exp.Text = "(" + F2(ret) + " = Weight " + F2(r.Weight) + " * F " + D(r.Frequency) + " / (F " + D(r.Frequency)
                        + " + k1 1.2 * (1 - b 0.5 + b 0.5 * Average Len " + F2(avg) + ")))";
                }
            }
            else
            {
                if (exp != null) exp.Text = "Frequency 0 -> value 0";
            }
            return ret;
        }

        #endregion
    }
}
