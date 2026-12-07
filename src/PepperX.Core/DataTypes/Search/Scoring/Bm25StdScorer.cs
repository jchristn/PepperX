namespace PepperX.Core.DataTypes.Search.Scoring
{
    using System;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// <c>BM25STD</c> (the default; Okapi BM25 with b 0.75 and k1 1.2), <c>BM25STD.TANH</c> (the same, squashed with a
    /// stretched hyperbolic tangent), and <c>BM25STD.NORM</c> (the same, later divided by the highest score of the
    /// query; see <see cref="NormalizeByMax"/>).
    /// </summary>
    public sealed class Bm25StdScorer : SearchScorer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name
        {
            get
            {
                switch (_Mode)
                {
                    case Bm25StdModeEnum.Tanh: return "BM25STD.TANH";
                    case Bm25StdModeEnum.Max: return "BM25STD.NORM";
                    default: return "BM25STD";
                }
            }
        }

        /// <inheritdoc/>
        public override bool NormalizeByMax => _Mode == Bm25StdModeEnum.Max;

        #endregion

        #region Private-Members

        private readonly Bm25StdModeEnum _Mode;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="mode">Variant.</param>
        public Bm25StdScorer(Bm25StdModeEnum mode)
        {
            _Mode = mode;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override double Score(SearchScoringContext context, SearchIndexResult result, SearchDocumentMetadata document, double minScore, ref SearchScoreExplanation? explanation)
        {
            double bm25 = Recursive(context, result, document, explanation);
            double score = document.Score * bm25;
            CreateParent(ref explanation);
            if (explanation != null) explanation.Text = "Final BM25 : words BM25 " + F2(bm25) + " * document score " + F2(document.Score);
            if (_Mode != Bm25StdModeEnum.Tanh) return score;
            double normalized = Math.Tanh((1.0 / context.TanhFactor) * score);
            CreateParent(ref explanation);
            if (explanation != null) explanation.Text = "Final Normalized BM25 : tanh(stretch factor 1/" + D(context.TanhFactor) + " * Final BM25 " + F2(score) + ")";
            return normalized;
        }

        #endregion

        #region Private-Methods

        private static double Calculate(double idf, double f, int docLen, double avgDocLen, double weight, SearchScoreExplanation? exp, string term)
        {
            const float b = 0.75f;
            const float k1 = 1.2f;
            double ret = weight * idf * f * (k1 + 1) / (f + k1 * (1.0f - b + b * (float)docLen / avgDocLen));
            if (exp != null)
            {
                exp.Text = term + ": (" + F2(ret) + " = Weight " + F2(weight) + " * IDF " + F2(idf) + " * (F " + F2(f) + " * (k1 1.2 + 1)) / (F " + F2(f)
                    + " + k1 1.2 * (1 - b 0.75 + b 0.75 * Doc Len " + D(docLen) + " / Average Doc Len " + F2(avgDocLen) + ")))";
            }
            return ret;
        }

        private static double Recursive(SearchScoringContext ctx, SearchIndexResult r, SearchDocumentMetadata dmd, SearchScoreExplanation? exp)
        {
            double f = r.Frequency;
            double ret = 0;
            if (r.Kind == SearchResultKindEnum.Term)
            {
                ret = Calculate(r.Bm25Idf, f, dmd.DocLength, ctx.AverageDocLength, r.Weight, exp, r.Term ?? "");
            }
            else if (r.IsAggregate())
            {
                if (exp == null)
                {
                    for (int i = 0; i < r.Children.Count; i++) ret += Recursive(ctx, r.Children[i], dmd, null);
                }
                else
                {
                    AddChildren(exp, r.Children.Count);
                    for (int i = 0; i < r.Children.Count; i++) ret += Recursive(ctx, r.Children[i], dmd, exp.Children[i]);
                    exp.Text = "(Weight " + F2(r.Weight) + " * children BM25 " + F2(ret) + ")";
                }
                ret *= r.Weight;
            }
            else if (r.Kind == SearchResultKindEnum.Virtual && f != 0 && r.Weight != 0)
            {
                ret = Calculate(1.0, 1, dmd.DocLength, ctx.AverageDocLength, r.Weight, exp, "*");
            }
            else
            {
                if (exp != null) exp.Text = "Irrelevant token -> score is 0";
            }
            return ret;
        }

        #endregion
    }
}
