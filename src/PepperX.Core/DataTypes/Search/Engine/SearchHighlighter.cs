namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// <c>HIGHLIGHT</c> and <c>SUMMARIZE</c> for <c>FT.SEARCH</c> results: words of returned TEXT fields that match a
    /// query term (exactly, by stem, or by prefix) are wrapped in the tags; summaries keep up to <c>FRAGS</c> windows of
    /// <c>LEN</c> words around matches, each followed by the separator.
    /// </summary>
    internal static class SearchHighlighter
    {
        #region Internal-Methods

        /// <summary>
        /// The query's terms (lower case; prefix terms end with <c>*</c>).
        /// </summary>
        /// <param name="handle">Index.</param>
        /// <param name="request">Request.</param>
        /// <returns>Terms.</returns>
        internal static HashSet<string> QueryTerms(SearchIndexHandle handle, SearchQueryRequest request)
        {
            return handle.Read(index =>
            {
                QueryPlan plan = QueryParser.Parse(request.Query, index.Definition, request.Options, SearchEngineBase.ParseContext(handle, index));
                HashSet<string> terms = new HashSet<string>(StringComparer.Ordinal);
                Collect(plan.Root, terms);
                return terms;
            });
        }

        /// <summary>
        /// Highlight and summarize a row's fields in place.
        /// </summary>
        /// <param name="def">Index definition.</param>
        /// <param name="request">Request.</param>
        /// <param name="fields">Row fields.</param>
        /// <param name="terms">Query terms.</param>
        internal static void Apply(SearchIndexDefinition def, SearchQueryRequest request, List<SearchResultField> fields, HashSet<string> terms)
        {
            foreach (SearchResultField f in fields)
            {
                string name = Encoding.UTF8.GetString(f.Name);
                SearchFieldDefinition? field = def.GetField(name);
                if (field == null)
                {
                    foreach (SearchFieldDefinition candidate in def.Fields)
                    {
                        if (String.Equals(candidate.Path, name, StringComparison.Ordinal)) field = candidate;
                    }
                }
                if (field == null || (field.Type & SearchFieldTypeEnum.Text) == 0) continue;
                if (f.Value.Kind != SearchValueKindEnum.Bulk || f.Value.Bytes == null) continue;
                bool highlight = request.Highlight != null && Selected(request.Highlight.Fields, field);
                bool summarize = request.Summarize != null && Selected(request.Summarize.Fields, field);
                if (!highlight && !summarize) continue;
                string text = Encoding.UTF8.GetString(f.Value.Bytes);
                f.Value = SearchValues.Bulk(Render(text, terms, def.Language, highlight ? request.Highlight : null, summarize ? request.Summarize : null));
            }
        }

        #endregion

        #region Private-Methods

        private static bool Selected(List<string>? names, SearchFieldDefinition field)
        {
            if (names == null || names.Count == 0) return true;
            foreach (string n in names) if (String.Equals(n, field.Name, StringComparison.Ordinal) || String.Equals(n, field.Path, StringComparison.Ordinal)) return true;
            return false;
        }

        private static void Collect(QueryNode node, HashSet<string> terms)
        {
            switch (node.Type)
            {
                case QueryNodeTypeEnum.Token:
                    if (node.Term.Length > 0 && node.Term[0] != '~') terms.Add(node.Term.TrimStart('+'));
                    return;
                case QueryNodeTypeEnum.Prefix:
                    if (node.Term.Length > 0) terms.Add(node.Term + "*");
                    return;
                case QueryNodeTypeEnum.Not:
                case QueryNodeTypeEnum.Tag:
                case QueryNodeTypeEnum.Numeric:
                    return;
                default:
                    foreach (QueryNode c in node.Children) Collect(c, terms);
                    return;
            }
        }

        private static bool Matches(string word, HashSet<string> terms, SearchLanguageEnum language)
        {
            string lower = SearchText.ToLower(word);
            if (terms.Contains(lower)) return true;
            string? stem = SnowballStemmer.Stem(language, lower);
            if (stem != null && terms.Contains(stem.TrimStart('+'))) return true;
            foreach (string t in terms)
            {
                if (t.EndsWith("*", StringComparison.Ordinal) && lower.StartsWith(t.Substring(0, t.Length - 1), StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static string Render(string text, HashSet<string> terms, SearchLanguageEnum language, SearchHighlightOptions? highlight, SearchSummarizeOptions? summarize)
        {
            List<int> starts = new List<int>();
            List<int> ends = new List<int>();
            int i = 0;
            while (i < text.Length)
            {
                while (i < text.Length && !IsWord(text[i])) i++;
                if (i >= text.Length) break;
                int s = i;
                while (i < text.Length && IsWord(text[i])) i++;
                starts.Add(s);
                ends.Add(i);
            }
            bool[] matched = new bool[starts.Count];
            for (int w = 0; w < starts.Count; w++) matched[w] = Matches(text.Substring(starts[w], ends[w] - starts[w]), terms, language);
            if (summarize == null) return Mark(text, 0, text.Length, starts, ends, matched, highlight);
            int len = (int)Math.Max(1, summarize.Length);
            List<int> windowStarts = new List<int>();
            for (int w = 0; w < starts.Count && windowStarts.Count < summarize.Fragments; w++)
            {
                if (!matched[w]) continue;
                int from = Math.Max(0, w - len / 2);
                if (windowStarts.Count > 0 && from < windowStarts[windowStarts.Count - 1] + len) continue;
                windowStarts.Add(from);
            }
            if (windowStarts.Count == 0 && starts.Count > 0) windowStarts.Add(0);
            StringBuilder sb = new StringBuilder();
            foreach (int ws in windowStarts)
            {
                int we = Math.Min(starts.Count, ws + len) - 1;
                if (we < ws) continue;
                CommandBudget.Hold(2L * (ends[we] - starts[ws] + summarize.Separator.Length));
                sb.Append(Mark(text, starts[ws], ends[we], starts, ends, matched, highlight));
                sb.Append(summarize.Separator);
            }
            return sb.ToString();
        }

        private static string Mark(string text, int from, int to, List<int> starts, List<int> ends, bool[] matched, SearchHighlightOptions? highlight)
        {
            if (highlight == null) return text.Substring(from, to - from);
            StringBuilder sb = new StringBuilder();
            int pos = from;
            for (int w = 0; w < starts.Count; w++)
            {
                if (starts[w] < from || ends[w] > to || !matched[w]) continue;
                CommandBudget.Hold(2L * (highlight.OpenTag.Length + highlight.CloseTag.Length + ends[w] - pos));
                sb.Append(text, pos, starts[w] - pos);
                sb.Append(highlight.OpenTag);
                sb.Append(text, starts[w], ends[w] - starts[w]);
                sb.Append(highlight.CloseTag);
                pos = ends[w];
            }
            sb.Append(text, pos, to - pos);
            return sb.ToString();
        }

        private static bool IsWord(char c)
        {
            return !SearchText.IsSpace(c) && !SearchText.IsPunct(c) && !SearchText.IsControl(c);
        }

        #endregion
    }
}
