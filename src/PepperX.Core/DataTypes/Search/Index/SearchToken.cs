namespace PepperX.Core.DataTypes.Search.Index
{
    using System;

    /// <summary>
    /// One token produced by <see cref="Tokenizer"/> (<c>Token</c> in RediSearch): the normalized term, its
    /// position, and the extra terms indexed with it (the <c>+stem</c> and the <c>&lt;phonetic</c> code).
    /// </summary>
    public sealed class SearchToken
    {
        #region Public-Members

        /// <summary>
        /// Normalized term (unescaped, lower case).
        /// </summary>
        public string Term { get; set; } = String.Empty;

        /// <summary>
        /// The raw text the term came from.
        /// </summary>
        public string Raw { get; set; } = String.Empty;

        /// <summary>
        /// Position in the document, from 1, counted across every text field of the document.
        /// </summary>
        public int Position { get; set; } = 0;

        /// <summary>
        /// The stem with RediSearch's <c>+</c> prefix, or null when not stemmed.
        /// </summary>
        public string? Stem { get; set; } = null;

        /// <summary>
        /// The primary phonetic code with RediSearch's <c>&lt;</c> prefix, or null.
        /// </summary>
        public string? Phonetic { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override string ToString()
        {
            return Position + ":" + Term + (Stem != null ? " " + Stem : "") + (Phonetic != null ? " " + Phonetic : "");
        }

        #endregion
    }
}
