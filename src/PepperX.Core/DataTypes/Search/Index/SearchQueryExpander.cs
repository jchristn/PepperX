namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The default query expander (<c>DefaultExpander</c> in <c>ext/default.c</c>, driven by <c>QueryNode_Expand</c>):
    /// rewrites each expandable token node into a union of the token, its phonetic code (when the fields are
    /// phonetic), and its stem (<c>+stem</c>, plus the bare stem when it differs from the token). Verbatim nodes,
    /// exact phrases, and tag nodes are left alone. Synonym groups are not expanded (no synonym map yet).
    /// </summary>
    public static class SearchQueryExpander
    {
        #region Public-Methods

        /// <summary>
        /// Expand a query tree in place and return the (possibly replaced) root.
        /// </summary>
        /// <param name="root">Root.</param>
        /// <param name="definition">Index definition.</param>
        /// <param name="language">Query language (the index language when null).</param>
        /// <returns>The new root.</returns>
        public static QueryNode Expand(QueryNode root, SearchIndexDefinition definition, SearchLanguageEnum? language)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            SearchLanguageEnum lang = language ?? definition.Language;
            return ExpandNode(root, definition, lang);
        }

        #endregion

        #region Private-Methods

        private static QueryNode ExpandNode(QueryNode qn, SearchIndexDefinition def, SearchLanguageEnum lang)
        {
            if (qn.Verbatim) return qn;
            if (qn.Type == QueryNodeTypeEnum.Phrase && qn.Exact) return qn;
            if (qn.Type == QueryNodeTypeEnum.Tag) return qn;
            UInt128 fm = qn.FieldMask;
            if (fm != QueryNode.AllFields)
            {
                bool expand = false;
                foreach (SearchFieldDefinition f in TextFieldsIn(def, fm))
                {
                    if (!f.NoStem)
                    {
                        expand = true;
                        break;
                    }
                }
                if (!expand) return qn;
            }
            if (qn.Type == QueryNodeTypeEnum.Token && qn.Term.Length > 0)
            {
                return ExpandToken(qn, def, lang);
            }
            for (int i = 0; i < qn.Children.Count; i++)
            {
                qn.Children[i] = ExpandNode(qn.Children[i], def, lang);
            }
            return qn;
        }

        private static QueryNode ExpandToken(QueryNode qn, SearchIndexDefinition def, SearchLanguageEnum lang)
        {
            QueryNode current = qn;
            bool phonetic = false;
            if (qn.Phonetic == QueryPhoneticEnum.Default)
            {
                foreach (SearchFieldDefinition f in TextFieldsIn(def, qn.FieldMask))
                {
                    if (f.Phonetic != null) phonetic = true;
                }
            }
            else if (qn.Phonetic == QueryPhoneticEnum.Enabled)
            {
                phonetic = true;
            }
            if (phonetic)
            {
                string? primary = TryPhonetic(qn.Term);
                if (primary != null) current = AddExpansion(current, primary, qn.FieldMask);
            }
            if (lang != SearchLanguageEnum.Chinese && SnowballStemmer.HasStemmer(lang))
            {
                string? stemmed = SnowballStemmer.StemRaw(lang, qn.Term);
                if (stemmed != null)
                {
                    UInt128 orig = current.Type == QueryNodeTypeEnum.Union ? current.FieldMask : qn.FieldMask;
                    UInt128 expandable = orig;
                    if (orig != QueryNode.AllFields)
                    {
                        foreach (SearchFieldDefinition f in TextFieldsIn(def, orig))
                        {
                            if (f.NoStem) expandable &= ~f.TextFieldBit();
                        }
                    }
                    current = AddExpansion(current, SnowballStemmer.StemPrefix + stemmed, expandable);
                    if (!String.Equals(stemmed, qn.Term, StringComparison.Ordinal))
                    {
                        current = AddExpansion(current, stemmed, expandable);
                    }
                    current.FieldMask = orig;
                }
            }
            return current;
        }

        private static string? TryPhonetic(string term)
        {
            try
            {
                return DoubleMetaphone.PrimaryTerm(term);
            }
            catch (NotImplementedException)
            {
                return null;
            }
        }

        private static QueryNode AddExpansion(QueryNode current, string term, UInt128 mask)
        {
            QueryNode union = current;
            if (current.Type != QueryNodeTypeEnum.Union)
            {
                union = new QueryNode(QueryNodeTypeEnum.Union);
                union.FieldMask = current.FieldMask;
                union.Children.Add(current);
            }
            QueryNode exp = new QueryNode(QueryNodeTypeEnum.Token);
            exp.Term = term;
            exp.Expanded = true;
            exp.FieldMask = mask;
            union.Children.Add(exp);
            return union;
        }

        private static IEnumerable<SearchFieldDefinition> TextFieldsIn(SearchIndexDefinition def, UInt128 mask)
        {
            foreach (SearchFieldDefinition f in def.Fields)
            {
                if (f.Type != SearchFieldTypeEnum.Text || f.TextFieldId < 0) continue;
                if ((mask & f.TextFieldBit()) != UInt128.Zero) yield return f;
            }
        }

        #endregion
    }
}
