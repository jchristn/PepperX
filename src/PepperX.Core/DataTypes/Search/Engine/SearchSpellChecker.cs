namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// <c>FT.SPELLCHECK</c>: for each query term the index lacks, the index terms (and <c>INCLUDE</c> dictionary terms)
    /// within the Levenshtein distance, scored by document frequency (divided by the document count unless
    /// <c>FULLSCOREINFO</c>; dictionary-only terms score 0), best first. Terms and suggestions in an
    /// <c>EXCLUDE</c> dictionary are dropped.
    /// </summary>
    internal static class SearchSpellChecker
    {
        #region Internal-Methods

        /// <summary>
        /// Check a query; call under the index's read lock.
        /// </summary>
        /// <param name="handle">Index.</param>
        /// <param name="index">Locked index.</param>
        /// <param name="request">Request.</param>
        /// <param name="include">Include dictionaries.</param>
        /// <param name="exclude">Exclude dictionaries.</param>
        /// <returns>Result.</returns>
        internal static SearchSpellCheckResult Check(SearchIndexHandle handle, MemorySearchIndex index, SearchSpellCheckRequest request, List<SortedSet<string>> include, List<SortedSet<string>> exclude)
        {
            QueryPlan plan = QueryParser.Parse(request.Query, index.Definition, request.Options, SearchEngineBase.ParseContext(handle, index));
            List<string> terms = new List<string>();
            Collect(plan.Root, terms);
            SearchSpellCheckResult result = new SearchSpellCheckResult { TotalDocs = index.DocumentCount };
            double docs = Math.Max(1, index.DocumentCount);
            foreach (string term in terms)
            {
                if (InAny(exclude, term)) continue;
                if (index.DocumentFrequency(term) > 0)
                {
                    if (request.FullScoreInfo) result.Terms.Add(new SearchSpellCheckTerm { Term = Encoding.UTF8.GetBytes(term), FoundInIndex = true });
                    continue;
                }
                Dictionary<string, double> found = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (string candidate in index.Terms())
                {
                    if (candidate.Length == 0 || candidate[0] == '+' || candidate[0] == '~') continue;
                    if (Math.Abs(candidate.Length - term.Length) > request.Distance) continue;
                    if (Levenshtein(term, candidate, request.Distance) > request.Distance) continue;
                    double df = index.DocumentFrequency(candidate);
                    found[candidate] = request.FullScoreInfo ? df : df / docs;
                }
                foreach (SortedSet<string> dict in include)
                {
                    foreach (string candidate in dict)
                    {
                        if (found.ContainsKey(candidate)) continue;
                        if (Math.Abs(candidate.Length - term.Length) > request.Distance) continue;
                        if (Levenshtein(term, candidate, request.Distance) > request.Distance) continue;
                        found[candidate] = 0;
                    }
                }
                List<KeyValuePair<string, double>> list = new List<KeyValuePair<string, double>>();
                foreach (KeyValuePair<string, double> kv in found) if (!InAny(exclude, kv.Key)) list.Add(kv);
                list.Sort((a, b) =>
                {
                    int c = b.Value.CompareTo(a.Value);
                    return c != 0 ? c : String.CompareOrdinal(a.Key, b.Key);
                });
                SearchSpellCheckTerm t = new SearchSpellCheckTerm { Term = Encoding.UTF8.GetBytes(term) };
                foreach (KeyValuePair<string, double> kv in list) t.Suggestions.Add(new SearchSpellCheckSuggestion { Suggestion = Encoding.UTF8.GetBytes(kv.Key), Score = kv.Value });
                result.Terms.Add(t);
            }
            return result;
        }

        #endregion

        #region Private-Methods

        private static bool InAny(List<SortedSet<string>> dicts, string term)
        {
            foreach (SortedSet<string> d in dicts) if (d.Contains(term)) return true;
            return false;
        }

        private static void Collect(QueryNode node, List<string> terms)
        {
            switch (node.Type)
            {
                case QueryNodeTypeEnum.Token:
                    if (!node.Expanded && node.Term.Length > 0 && node.Term[0] != '+' && node.Term[0] != '~' && !IsNumber(node.Term) && !terms.Contains(node.Term)) terms.Add(node.Term);
                    return;
                case QueryNodeTypeEnum.Tag:
                case QueryNodeTypeEnum.Numeric:
                case QueryNodeTypeEnum.Geo:
                case QueryNodeTypeEnum.Geometry:
                case QueryNodeTypeEnum.Vector:
                case QueryNodeTypeEnum.Ids:
                    return;
                default:
                    foreach (QueryNode c in node.Children) Collect(c, terms);
                    return;
            }
        }

        private static bool IsNumber(string s)
        {
            double d;
            return Double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d);
        }

        private static int Levenshtein(string a, string b, int max)
        {
            int[] prev = new int[b.Length + 1];
            int[] cur = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prev[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                cur[0] = i;
                int best = cur[0];
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + cost);
                    if (cur[j] < best) best = cur[j];
                }
                if (best > max) return max + 1;
                int[] tmp = prev;
                prev = cur;
                cur = tmp;
            }
            return prev[b.Length];
        }

        #endregion
    }
}
