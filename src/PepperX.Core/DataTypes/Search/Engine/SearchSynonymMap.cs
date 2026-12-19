namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An index's synonym groups (<c>FT.SYNUPDATE</c>): each group id holds terms, and each term maps to the groups it
    /// is in. Terms are stored lower-cased, as RediSearch does. While indexing and querying, a term in a group also
    /// matches the group term <c>~id</c>.
    /// </summary>
    internal sealed class SearchSynonymMap
    {
        #region Internal-Members

        /// <summary>
        /// Number of terms.
        /// </summary>
        internal int TermCount => _ByTerm.Count;

        /// <summary>
        /// Most terms one <c>FT.SYNUPDATE</c> may hold in a group.
        /// </summary>
        internal static int MaxTermsPerGroup { get; set; } = 1000000;

        #endregion

        #region Private-Members

        private readonly Dictionary<string, List<string>> _Groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _ByTerm = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        private readonly List<string> _TermOrder = new List<string>();

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A copy, to change without changing this map.
        /// </summary>
        /// <returns>Copy.</returns>
        internal SearchSynonymMap Copy()
        {
            SearchSynonymMap copy = new SearchSynonymMap();
            foreach (KeyValuePair<string, List<string>> kv in _Groups) copy._Groups[kv.Key] = new List<string>(kv.Value);
            foreach (KeyValuePair<string, List<string>> kv in _ByTerm) copy._ByTerm[kv.Key] = new List<string>(kv.Value);
            copy._TermOrder.AddRange(_TermOrder);
            return copy;
        }

        /// <summary>
        /// Add terms to a group.
        /// </summary>
        /// <param name="groupId">Group id.</param>
        /// <param name="terms">Terms.</param>
        internal void Add(string groupId, IEnumerable<string> terms)
        {
            List<string>? group;
            if (!_Groups.TryGetValue(groupId, out group))
            {
                group = new List<string>();
                _Groups[groupId] = group;
            }
            foreach (string raw in terms)
            {
                string term = SearchText.ToLower(raw);
                if (!group.Contains(term)) group.Add(term);
                List<string>? ids;
                if (!_ByTerm.TryGetValue(term, out ids))
                {
                    ids = new List<string>();
                    _ByTerm[term] = ids;
                    _TermOrder.Add(term);
                }
                if (!ids.Contains(groupId)) ids.Add(groupId);
            }
        }

        /// <summary>
        /// The group terms (<c>~id</c>) for a term, or null.
        /// </summary>
        /// <param name="term">Normalized term.</param>
        /// <returns>Group terms or null.</returns>
        internal IReadOnlyList<string>? GroupTerms(string term)
        {
            List<string>? ids;
            if (term == null || !_ByTerm.TryGetValue(term, out ids) || ids.Count == 0) return null;
            List<string> list = new List<string>(ids.Count);
            foreach (string id in ids) list.Add("~" + id);
            return list;
        }

        /// <summary>
        /// Every term with its group ids, in the order terms were first added.
        /// </summary>
        /// <returns>Pairs.</returns>
        internal List<KeyValuePair<string, List<string>>> Dump()
        {
            List<KeyValuePair<string, List<string>>> list = new List<KeyValuePair<string, List<string>>>();
            foreach (string term in _TermOrder) list.Add(new KeyValuePair<string, List<string>>(term, new List<string>(_ByTerm[term])));
            return list;
        }

        /// <summary>
        /// Every group with its terms.
        /// </summary>
        /// <returns>Pairs.</returns>
        internal List<KeyValuePair<string, List<string>>> Groups()
        {
            List<KeyValuePair<string, List<string>>> list = new List<KeyValuePair<string, List<string>>>();
            foreach (KeyValuePair<string, List<string>> kv in _Groups) list.Add(new KeyValuePair<string, List<string>>(kv.Key, new List<string>(kv.Value)));
            return list;
        }

        #endregion
    }
}
