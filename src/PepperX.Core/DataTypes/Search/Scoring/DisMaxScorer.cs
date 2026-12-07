namespace PepperX.Core.DataTypes.Search.Scoring
{
    using System;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// <c>DISMAX</c>: term frequency for leaves, the sum for intersections, the maximum for unions, each times the
    /// node's weight.
    /// </summary>
    public sealed class DisMaxScorer : SearchScorer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "DISMAX";

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override double Score(SearchScoringContext context, SearchIndexResult result, SearchDocumentMetadata document, double minScore, ref SearchScoreExplanation? explanation)
        {
            return Recursive(result, explanation);
        }

        #endregion

        #region Private-Methods

        private static double Recursive(SearchIndexResult r, SearchScoreExplanation? exp)
        {
            double ret = 0;
            switch (r.Kind)
            {
                case SearchResultKindEnum.Term:
                case SearchResultKindEnum.Metric:
                case SearchResultKindEnum.Numeric:
                case SearchResultKindEnum.Virtual:
                    ret = r.Frequency;
                    if (exp != null) exp.Text = "DISMAX " + F2(r.Weight * ret) + " = Weight " + F2(r.Weight) + " * Frequency " + D(r.Frequency);
                    break;
                case SearchResultKindEnum.Intersection:
                case SearchResultKindEnum.Union:
                    bool union = r.Kind == SearchResultKindEnum.Union;
                    if (exp != null) AddChildren(exp, r.Children.Count);
                    for (int i = 0; i < r.Children.Count; i++)
                    {
                        double c = Recursive(r.Children[i], exp != null ? exp.Children[i] : null);
                        ret = union ? Math.Max(ret, c) : ret + c;
                    }
                    if (exp != null) exp.Text = F2(r.Weight * ret) + " = Weight " + F2(r.Weight) + " * children DISMAX " + F2(ret);
                    break;
                case SearchResultKindEnum.HybridMetric:
                    return r.Children.Count > 1 ? Recursive(r.Children[1], exp) : 0;
            }
            return r.Weight * ret;
        }

        #endregion
    }
}
