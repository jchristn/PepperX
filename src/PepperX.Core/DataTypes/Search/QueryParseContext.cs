namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Index state and configuration the query parser consults besides the definition: the synonym map and the
    /// configured defaults (<c>FT.CONFIG</c>).
    /// </summary>
    public sealed class QueryParseContext
    {
        #region Public-Members

        /// <summary>
        /// <c>search-default-dialect</c> (default 1).
        /// </summary>
        public int DefaultDialect
        {
            get
            {
                return _DefaultDialect;
            }
            set
            {
                if (value < 1 || value > 4) throw new ArgumentOutOfRangeException(nameof(DefaultDialect));
                _DefaultDialect = value;
            }
        }

        /// <summary>
        /// Synonym lookup: the group ids a normalized term belongs to (<c>FT.SYNUPDATE</c>), or null when the term
        /// has none. Null when the index has no synonyms.
        /// </summary>
        public Func<string, IReadOnlyList<string>?>? Synonyms { get; set; } = null;

        #endregion

        #region Private-Members

        private int _DefaultDialect = 1;

        #endregion
    }
}
