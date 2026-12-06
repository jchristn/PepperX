namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A stop-word list (<c>StopWordList</c>): words are lower-cased when added and looked up case-insensitively.
    /// <see cref="Default"/> is RediSearch 8.12.1's default English list; <see cref="Empty"/> is
    /// <c>STOPWORDS 0</c>.
    /// </summary>
    public sealed class StopWords
    {
        #region Public-Members

        /// <summary>
        /// The most words a list keeps (<c>MAX_STOPWORDLIST_SIZE</c>); extra words are ignored. Declared first: static
        /// initializers run in order, and <see cref="Default"/> needs it.
        /// </summary>
        public static int MaxWords { get; } = 1024;

        /// <summary>
        /// RediSearch's default list (<c>DEFAULT_STOPWORDS</c>), in its order.
        /// </summary>
        public static IReadOnlyList<string> DefaultWords { get; } = new string[]
        {
            "a", "is", "the", "an", "and", "are", "as", "at", "be", "but", "by", "for",
            "if", "in", "into", "it", "no", "not", "of", "on", "or", "such", "that", "their",
            "then", "there", "these", "they", "this", "to", "was", "will", "with"
        };

        /// <summary>
        /// The default list.
        /// </summary>
        public static StopWords Default { get; } = new StopWords(DefaultWords);

        /// <summary>
        /// The empty list.
        /// </summary>
        public static StopWords Empty { get; } = new StopWords(Array.Empty<string>());

        /// <summary>
        /// The words as given (after the size cap), in order.
        /// </summary>
        public IReadOnlyList<string> Words { get; }

        /// <summary>
        /// Number of distinct words.
        /// </summary>
        public int Count => _Set.Count;

        #endregion

        #region Private-Members

        private readonly HashSet<string> _Set = new HashSet<string>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate from words (lower-cased on the way in; at most <see cref="MaxWords"/>).
        /// </summary>
        /// <param name="words">Words.</param>
        public StopWords(IEnumerable<string> words)
        {
            if (words == null) throw new ArgumentNullException(nameof(words));
            List<string> kept = new List<string>();
            foreach (string w in words)
            {
                if (kept.Count >= MaxWords) break;
                kept.Add(w);
                _Set.Add(SearchText.ToLower(w));
            }
            Words = kept;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The list an index uses: <see cref="Default"/> when <paramref name="words"/> is null.
        /// </summary>
        /// <param name="words">The index's <c>STOPWORDS</c>, or null.</param>
        /// <returns>List.</returns>
        public static StopWords For(IReadOnlyList<string>? words)
        {
            if (words == null) return Default;
            if (words.Count == 0) return Empty;
            return new StopWords(words);
        }

        /// <summary>
        /// Whether a term is a stop word (case-insensitive, <c>StopWordList_Contains</c>).
        /// </summary>
        /// <param name="term">Term.</param>
        /// <returns>True when listed.</returns>
        public bool Contains(string term)
        {
            if (term == null || _Set.Count == 0) return false;
            return _Set.Contains(SearchText.ToLower(term));
        }

        #endregion
    }
}
