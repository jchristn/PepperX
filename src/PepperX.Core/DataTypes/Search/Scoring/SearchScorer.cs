namespace PepperX.Core.DataTypes.Search.Scoring
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// A scoring function (<c>RSScoringFunction</c>). Implementations port RediSearch 8.12.1's <c>ext/default.c</c>
    /// exactly, including the <c>EXPLAINSCORE</c> texts. Use <see cref="Get"/> to find one by its <c>SCORER</c> name.
    /// </summary>
    public abstract class SearchScorer
    {
        #region Public-Members

        /// <summary>
        /// The default scorer name (<c>BM25STD</c>).
        /// </summary>
        public static string DefaultName { get; } = "BM25STD";

        /// <summary>
        /// Every scorer name Redis registers, in registration order.
        /// </summary>
        public static IReadOnlyList<string> Names { get; } = new string[]
        {
            "TFIDF", "DISMAX", "BM25", "BM25STD", "BM25STD.TANH", "BM25STD.NORM", "HAMMING", "TFIDF.DOCNORM", "DOCSCORE"
        };

        /// <summary>
        /// The <c>SCORER</c> name.
        /// </summary>
        public abstract string Name { get; }

        /// <summary>
        /// Whether results are divided by the highest score after scoring (<c>BM25STD.NORM</c>).
        /// </summary>
        public virtual bool NormalizeByMax => false;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find a scorer by name (case-sensitive, as Redis looks it up), or null.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Scorer or null.</returns>
        public static SearchScorer? Get(string name)
        {
            switch (name)
            {
                case "TFIDF": return new TfIdfScorer(false);
                case "TFIDF.DOCNORM": return new TfIdfScorer(true);
                case "DISMAX": return new DisMaxScorer();
                case "BM25": return new Bm25Scorer();
                case "BM25STD": return new Bm25StdScorer(Bm25StdModeEnum.Plain);
                case "BM25STD.TANH": return new Bm25StdScorer(Bm25StdModeEnum.Tanh);
                case "BM25STD.NORM": return new Bm25StdScorer(Bm25StdModeEnum.Max);
                case "HAMMING": return new HammingScorer();
                case "DOCSCORE": return new DocScoreScorer();
                default: return null;
            }
        }

        /// <summary>
        /// Score one match.
        /// </summary>
        /// <param name="context">Index statistics and query payload.</param>
        /// <param name="result">Match record.</param>
        /// <param name="document">Document metadata.</param>
        /// <param name="minScore">The lowest score still kept (scorers may stop early below it; 0 keeps all).</param>
        /// <param name="explanation">For <c>EXPLAINSCORE</c>: an empty node to fill; the scorer may replace it with a
        /// new root. Null when not explaining.</param>
        /// <returns>Score.</returns>
        public abstract double Score(SearchScoringContext context, SearchIndexResult result, SearchDocumentMetadata document, double minScore, ref SearchScoreExplanation? explanation);

        #endregion

        #region Protected-Methods

        /// <summary>
        /// <c>%.2f</c>.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Text.</returns>
        protected static string F2(double value)
        {
            return SearchFormat.Fixed(value, 2);
        }

        /// <summary>
        /// <c>%d</c>.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Text.</returns>
        protected static string D(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// <c>strExpCreateParent</c>: wrap the explanation in a new root with it as the only child.
        /// </summary>
        /// <param name="explanation">Explanation (replaced by the new root).</param>
        protected static void CreateParent(ref SearchScoreExplanation? explanation)
        {
            if (explanation == null) return;
            SearchScoreExplanation parent = new SearchScoreExplanation();
            parent.Children.Add(explanation);
            explanation = parent;
        }

        /// <summary>
        /// Prepare an aggregate's explanation children (one per child record).
        /// </summary>
        /// <param name="explanation">Node.</param>
        /// <param name="count">Children.</param>
        protected static void AddChildren(SearchScoreExplanation explanation, int count)
        {
            explanation.Children.Clear();
            for (int i = 0; i < count; i++) explanation.Children.Add(new SearchScoreExplanation());
        }

        #endregion
    }
}
