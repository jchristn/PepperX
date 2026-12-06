namespace PepperX.Core.DataTypes.Search.Query
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Query expansion (<c>QAST_Expand</c>, <c>QueryNode_Expand</c>, and the expanders of <c>ext/default.c</c>):
    /// <c>DEFAULT</c> (synonyms, then phonetics, then stemming), <c>SBSTEM</c>, <c>SYNONYM</c>, and <c>PHONETIC</c>.
    /// </summary>
    internal sealed class QueryExpander
    {
        #region Private-Members

        private readonly QueryParseState _State;
        private readonly SearchLanguageEnum _Language;
        private readonly string _Name;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">Parse state.</param>
        /// <param name="language">Language.</param>
        /// <param name="name">Expander name (null for <c>DEFAULT</c>).</param>
        internal QueryExpander(QueryParseState state, SearchLanguageEnum language, string? name)
        {
            _State = state;
            _Language = language;
            _Name = name ?? "DEFAULT";
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Expand the tree under a root and return the (possibly replaced) root.
        /// </summary>
        /// <param name="root">Root.</param>
        /// <returns>Root.</returns>
        internal QueryNode Expand(QueryNode root)
        {
            if (_Name != "DEFAULT" && _Name != "SBSTEM" && _Name != "SYNONYM" && _Name != "PHONETIC") return root;
            return ExpandNode(root);
        }

        #endregion

        #region Private-Methods

        private QueryNode ExpandNode(QueryNode qn)
        {
            if (qn.Verbatim || (qn.Type == QueryNodeTypeEnum.Phrase && qn.Exact) || qn.Type == QueryNodeTypeEnum.Tag) return qn;
            UInt128 fm = qn.FieldMask;
            if (fm != QueryNode.AllFields)
            {
                bool expand = false;
                UInt128 bit = UInt128.One;
                while (fm != UInt128.Zero && bit != UInt128.Zero)
                {
                    if ((fm & bit) != UInt128.Zero)
                    {
                        SearchFieldDefinition? fs = _State.Index.GetFieldByBit(bit);
                        if (fs != null && !fs.NoStem)
                        {
                            expand = true;
                            break;
                        }
                    }
                    fm &= ~bit;
                    bit <<= 1;
                }
                if (!expand) return qn;
            }
            if (qn.Type == QueryNodeTypeEnum.Token && qn.Term.Length > 0)
            {
                Cursor cur = new Cursor();
                cur.Node = qn;
                RunExpander(cur, qn);
                return cur.Node;
            }
            for (int i = 0; i < qn.Children.Count; i++)
            {
                qn.Children[i] = ExpandNode(qn.Children[i]);
            }
            return qn;
        }

        private void RunExpander(Cursor cur, QueryNode token)
        {
            switch (_Name)
            {
                case "SBSTEM":
                    Stem(cur, token);
                    break;
                case "SYNONYM":
                    Synonyms(cur, token);
                    break;
                case "PHONETIC":
                    Phonetic(cur, token);
                    break;
                default:
                    Default(cur, token);
                    break;
            }
        }

        private void Default(Cursor cur, QueryNode token)
        {
            QueryPhoneticEnum phonetic = cur.Node.Phonetic;
            Synonyms(cur, token);
            if (phonetic == QueryPhoneticEnum.Default)
            {
                if (CheckPhoneticEnabled(cur.Node.FieldMask)) phonetic = QueryPhoneticEnum.Enabled;
            }
            else
            {
                bool valid = false;
                if (cur.Node.FieldMask == QueryNode.AllFields)
                {
                    valid = _State.HasPhonetic;
                }
                else
                {
                    foreach (SearchFieldDefinition fs in _State.Index.Fields)
                    {
                        if (!IsIndexableTextInMask(fs, cur.Node.FieldMask)) continue;
                        if (fs.Phonetic != null) valid = true;
                    }
                }
                if (!valid)
                {
                    _State.Status.Set(QueryNodes.InvalPrefix, "field does not support phonetics");
                    return;
                }
            }
            if (phonetic == QueryPhoneticEnum.Enabled) Phonetic(cur, token);
            Stem(cur, token);
        }

        private void Synonyms(Cursor cur, QueryNode token)
        {
            if (_State.Synonyms == null) return;
            IReadOnlyList<string>? groups = _State.Synonyms(token.Term);
            if (groups == null) return;
            foreach (string g in groups) ExpandToken(cur, g);
        }

        private void Phonetic(Cursor cur, QueryNode token)
        {
            string? primary = DoubleMetaphone.PrimaryTerm(token.Term);
            if (primary != null) ExpandToken(cur, primary);
        }

        private void Stem(Cursor cur, QueryNode token)
        {
            if (_Language == SearchLanguageEnum.Chinese)
            {
                ExpandChinese(cur, token);
                return;
            }
            if (!SnowballStemmer.HasStemmer(_Language)) return;
            string? stemmed = SnowballStemmer.StemRaw(_Language, token.Term);
            if (stemmed == null) return;
            QueryNode qn = cur.Node;
            UInt128 origFm = qn.FieldMask;
            UInt128 expandable = origFm;
            if (origFm != QueryNode.AllFields)
            {
                UInt128 fm = origFm;
                UInt128 bit = UInt128.One;
                while (fm != UInt128.Zero && bit != UInt128.Zero)
                {
                    if ((fm & bit) != UInt128.Zero)
                    {
                        SearchFieldDefinition? fs = _State.Index.GetFieldByBit(bit);
                        if (fs != null && fs.NoStem) expandable &= ~bit;
                    }
                    fm &= ~bit;
                    bit <<= 1;
                }
            }
            if (qn.Type != QueryNodeTypeEnum.Union)
            {
                QueryNode un = QueryNodes.Union();
                un.FieldMask = qn.FieldMask;
                un.Children.Add(qn);
                cur.Node = un;
            }
            qn = cur.Node;
            qn.FieldMask = expandable;
            ExpandToken(cur, SnowballStemmer.StemPrefix + stemmed);
            if (!String.Equals(stemmed, token.Term, StringComparison.Ordinal)) ExpandToken(cur, stemmed);
            qn.FieldMask = origFm;
        }

        /// <summary>
        /// <c>expandCn</c>: the term re-tokenized by the Chinese tokenizer, added as a (non-exact) phrase. The
        /// friso dictionary segmenter is not ported: a term is kept whole (exact for ASCII words).
        /// </summary>
        private void ExpandChinese(Cursor cur, QueryNode token)
        {
            QueryNode ph = QueryNodes.Phrase(false);
            QueryNode t = QueryNodes.New(QueryNodeTypeEnum.Token);
            _State.NumTokens++;
            t.Term = token.Term;
            t.Expanded = true;
            ph.Children.Add(t);
            QueryNode qn = cur.Node;
            if (qn.Type != QueryNodeTypeEnum.Union)
            {
                QueryNode un = QueryNodes.Union();
                un.Children.Add(qn);
                cur.Node = un;
            }
            cur.Node.Children.Add(ph);
        }

        private void ExpandToken(Cursor cur, string str)
        {
            QueryNode qn = cur.Node;
            if (qn.Type != QueryNodeTypeEnum.Union)
            {
                QueryNode un = QueryNodes.Union();
                un.FieldMask = qn.FieldMask;
                un.Children.Add(qn);
                cur.Node = un;
            }
            QueryNode exp = QueryNodes.New(QueryNodeTypeEnum.Token);
            _State.NumTokens++;
            exp.Term = str;
            exp.Expanded = true;
            exp.FieldMask = qn.FieldMask;
            cur.Node.Children.Add(exp);
        }

        private bool CheckPhoneticEnabled(UInt128 fm)
        {
            if (!_State.HasPhonetic) return false;
            if (fm == UInt128.Zero || fm == QueryNode.AllFields) return true;
            foreach (SearchFieldDefinition fs in _State.Index.Fields)
            {
                if (IsIndexableTextInMask(fs, fm) && fs.Phonetic != null) return true;
            }
            return false;
        }

        /// <summary>
        /// <c>FieldSpec_IsIndexableTextInMask</c>.
        /// </summary>
        internal static bool IsIndexableTextInMask(SearchFieldDefinition fs, UInt128 mask)
        {
            return (fs.Type & SearchFieldTypeEnum.Text) != 0 && !fs.NoIndex && (fs.TextFieldBit() & mask) != UInt128.Zero;
        }

        #endregion

        #region Nested-Types

        private sealed class Cursor
        {
            internal QueryNode Node = new QueryNode();
        }

        #endregion
    }
}
