namespace PepperX.Core.DataTypes.Search.Query
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// The reduce actions of RediSearch's v1 query grammar (<c>v1/parser.y</c>, dialect 1), rule numbers as in the
    /// generated <c>parser.c</c>. Field names are unescaped in place in the private query copy, as Redis does.
    /// </summary>
    internal sealed class QueryGrammarV1 : LemonParser
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">Parse state.</param>
        internal QueryGrammarV1(QueryParseState state)
            : base(state, QueryTablesV1.Action, QueryTablesV1.Lookahead, QueryTablesV1.ShiftOffset, QueryTablesV1.ReduceOffset,
                  QueryTablesV1.Default, QueryTablesV1.RuleLhs, QueryTablesV1.RuleNRhs, QueryTablesV1.Fallback,
                  QueryTablesV1.MaxShift, QueryTablesV1.MinShiftreduce, QueryTablesV1.MaxShiftreduce,
                  QueryTablesV1.ErrorAction, QueryTablesV1.AcceptAction, QueryTablesV1.MinReduce, QueryTablesV1.Stackdepth)
        {
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void OnStackOverflow()
        {
            // The v1 grammar has no %stack_overflow code: the stack is emptied without an error.
        }

        /// <inheritdoc/>
        protected override void OnSyntaxError(int major, QueryToken token)
        {
            State.Status.Set(QueryNodes.SyntaxPrefix, "Syntax error", " at offset " + token.Pos + " near " + token.Text());
        }

        /// <inheritdoc/>
        protected override object? Reduce(int rule, QueryToken lookahead)
        {
            QueryParseState q = State;
            SearchIndexDefinition spec = q.Index;
            switch (rule)
            {
                case 0: // query ::= expr
                    q.Root = Node(0);
                    return null;
                case 1: // query ::=
                    q.Root = null;
                    return null;
                case 2: // query ::= STAR
                    q.Root = QueryNodes.New(QueryNodeTypeEnum.Wildcard);
                    return null;
                case 3: // expr ::= expr expr
                    {
                        QueryNode? b = Node(-1);
                        QueryNode? c = Node(0);
                        if (b == null || c == null) return b ?? c;
                        QueryNode a;
                        if (b.Type == QueryNodeTypeEnum.Phrase && !b.Exact && b.FieldMask == QueryNode.AllFields)
                        {
                            a = b;
                        }
                        else
                        {
                            a = QueryNodes.Phrase(false);
                            QueryNodes.AddChild(a, b);
                        }
                        QueryNodes.AddChild(a, c);
                        return a;
                    }
                case 4: // expr ::= union
                    return Node(0);
                case 5: // union ::= expr OR expr
                case 6: // union ::= union OR expr
                    {
                        QueryNode? b = Node(-2);
                        QueryNode? c = Node(0);
                        if (b == null || c == null) return b ?? c;
                        QueryNode a;
                        if (b.Type == QueryNodeTypeEnum.Union && b.FieldMask == QueryNode.AllFields)
                        {
                            a = b;
                        }
                        else
                        {
                            a = QueryNodes.Union();
                            QueryNodes.AddChild(a, b);
                        }
                        QueryNodes.AddChild(a, c);
                        return a;
                    }
                case 7: // expr ::= modifier COLON expr
                    {
                        QueryToken b = Tok(-2);
                        QueryNode? c = Node(0);
                        if (c == null) return null;
                        c.SetFieldMask(FieldBit(b.Text()));
                        return c;
                    }
                case 8: // expr ::= modifierlist COLON expr
                    {
                        List<string>? b = At(-2) as List<string>;
                        QueryNode? c = Node(0);
                        if (c == null) return null;
                        UInt128 mask = UInt128.Zero;
                        if (b != null)
                        {
                            foreach (string name in b) mask |= FieldBit(name);
                        }
                        c.SetFieldMask(mask);
                        return c;
                    }
                case 9: // expr ::= LP expr RP
                    return Node(-1);
                case 10: // attribute ::= ATTRIBUTE COLON term
                    {
                        QueryToken b = Tok(-2);
                        QueryToken c = Tok(0);
                        QueryAttribute a = new QueryAttribute();
                        a.Name = b.Text();
                        a.Value = c.Text();
                        a.ValueLen = c.Len;
                        return a;
                    }
                case 11: // attribute_list ::= attribute
                    {
                        List<QueryAttribute> list = new List<QueryAttribute>();
                        list.Add((QueryAttribute)At(0)!);
                        return list;
                    }
                case 12: // attribute_list ::= attribute_list SEMICOLON attribute
                    {
                        List<QueryAttribute>? list = At(-2) as List<QueryAttribute>;
                        if (list == null) list = new List<QueryAttribute>();
                        list.Add((QueryAttribute)At(0)!);
                        return list;
                    }
                case 13: // attribute_list ::= attribute_list SEMICOLON
                    return At(-1);
                case 14: // attribute_list ::=
                    return null;
                case 15: // expr ::= expr ARROW LB attribute_list RB
                    {
                        QueryNode? b = Node(-4);
                        List<QueryAttribute>? c = At(-1) as List<QueryAttribute>;
                        if (b != null && c != null) QueryAttributes.Apply(b, c, q.Status);
                        return b;
                    }
                case 16: // expr ::= QUOTE termlist QUOTE
                    {
                        QueryNode? b = Node(-1);
                        if (b != null)
                        {
                            b.Exact = true;
                            b.Verbatim = true;
                        }
                        return b;
                    }
                case 17: // expr ::= QUOTE term QUOTE
                    {
                        QueryNode a = QueryNodes.Token(q, SearchText.Normalize(Tok(-1).Text()));
                        a.Verbatim = true;
                        return a;
                    }
                case 18: // expr ::= term
                    return QueryNodes.Token(q, SearchText.Normalize(Tok(0).Text()));
                case 19: // expr ::= affix
                case 20: // expr ::= termlist
                    return Node(0);
                case 21: // expr ::= STOPWORD
                    return null;
                case 22: // termlist ::= term term
                    {
                        QueryNode a = QueryNodes.Phrase(false);
                        QueryNodes.AddChild(a, QueryNodes.Token(q, SearchText.Normalize(Tok(-1).Text())));
                        QueryNodes.AddChild(a, QueryNodes.Token(q, SearchText.Normalize(Tok(0).Text())));
                        return a;
                    }
                case 23: // termlist ::= termlist term
                    {
                        QueryNode? a = Node(-1);
                        if (a != null) QueryNodes.AddChild(a, QueryNodes.Token(q, SearchText.Normalize(Tok(0).Text())));
                        return a;
                    }
                case 24: // termlist ::= termlist STOPWORD
                case 27: // tag_termlist ::= tag_termlist STOPWORD
                    return Node(-1);
                case 25: // tag_termlist ::= term term
                    {
                        QueryNode a = QueryNodes.Phrase(false);
                        QueryNodes.AddChild(a, QueryNodes.Token(q, Tok(-1).Text()));
                        QueryNodes.AddChild(a, QueryNodes.Token(q, Tok(0).Text()));
                        return a;
                    }
                case 26: // tag_termlist ::= tag_termlist term
                    {
                        QueryNode? a = Node(-1);
                        if (a != null) QueryNodes.AddChild(a, QueryNodes.Token(q, Tok(0).Text()));
                        return a;
                    }
                case 28: // expr ::= MINUS expr
                    return QueryGrammarV2.NotStep(Node(0));
                case 29: // expr ::= TILDE expr
                    {
                        QueryNode? b = Node(0);
                        return b != null ? QueryNodes.Optional(b) : null;
                    }
                case 30: // affix ::= PREFIX
                    return QueryNodes.PrefixWithParams(q, Tok(0), true, false);
                case 31: // affix ::= SUFFIX
                    return QueryNodes.PrefixWithParams(q, Tok(0), false, true);
                case 32: // affix ::= CONTAINS
                    return QueryNodes.PrefixWithParams(q, Tok(0), true, true);
                case 33: // expr ::= PERCENT term PERCENT
                case 36: // expr ::= PERCENT STOPWORD PERCENT
                    return QueryNodes.FuzzyWithParams(q, Tok(-1), 1);
                case 34: // expr ::= PERCENT PERCENT term PERCENT PERCENT
                case 37: // expr ::= PERCENT PERCENT STOPWORD PERCENT PERCENT
                    return QueryNodes.FuzzyWithParams(q, Tok(-2), 2);
                case 35: // expr ::= PERCENT PERCENT PERCENT term PERCENT PERCENT PERCENT
                case 38: // expr ::= PERCENT PERCENT PERCENT STOPWORD PERCENT PERCENT PERCENT
                    return QueryNodes.FuzzyWithParams(q, Tok(-3), 3);
                case 39: // modifier ::= MODIFIER
                    {
                        QueryToken b = Tok(0).Copy();
                        b.Len = UnescapeInPlace(b);
                        return b;
                    }
                case 40: // modifierlist ::= modifier OR term
                    {
                        List<string> a = new List<string>();
                        a.Add(Tok(-2).Text());
                        QueryToken c = Tok(0).Copy();
                        c.Len = UnescapeInPlace(c);
                        a.Add(c.Text());
                        return a;
                    }
                case 41: // modifierlist ::= modifierlist OR term
                    {
                        List<string>? b = At(-2) as List<string>;
                        if (b == null) b = new List<string>();
                        QueryToken c = Tok(0).Copy();
                        c.Len = UnescapeInPlace(c);
                        b.Add(c.Text());
                        return b;
                    }
                case 42: // expr ::= modifier COLON tag_list
                    {
                        QueryToken b = Tok(-2).Copy();
                        QueryNode? c = Node(0);
                        if (c == null) return null;
                        QueryNode a = QueryNodes.Tag(spec, null);
                        foreach (QueryNode child in c.Children) QueryNodes.AddChild(a, child);
                        b.Len = UnescapeInPlace(b);
                        SearchFieldDefinition? fs = spec.GetField(b.Text());
                        if (fs == null) return null;
                        a.FieldIndex = spec.Fields.IndexOf(fs);
                        a.FieldName = fs.Name;
                        return a;
                    }
                case 43: // tag_list ::= LB term
                case 44: // tag_list ::= LB STOPWORD
                    {
                        QueryNode a = QueryNodes.Phrase(false);
                        QueryNodes.AddChild(a, QueryNodes.Token(q, Tok(0).Text()));
                        return a;
                    }
                case 45: // tag_list ::= LB affix
                case 46: // tag_list ::= LB tag_termlist
                    {
                        QueryNode a = QueryNodes.Phrase(false);
                        QueryNodes.AddChild(a, Node(0));
                        return a;
                    }
                case 47: // tag_list ::= tag_list OR term
                case 48: // tag_list ::= tag_list OR STOPWORD
                    {
                        QueryNode? b = Node(-2);
                        if (b != null) QueryNodes.AddChild(b, QueryNodes.Token(q, Tok(0).Text()));
                        return b;
                    }
                case 49: // tag_list ::= tag_list OR affix
                case 50: // tag_list ::= tag_list OR tag_termlist
                    {
                        QueryNode? b = Node(-2);
                        if (b != null) QueryNodes.AddChild(b, Node(0));
                        return b;
                    }
                case 51: // tag_list ::= tag_list RB
                    return Node(-1);
                case 52: // expr ::= modifier COLON numeric_range
                    {
                        QueryToken b = Tok(-2);
                        QueryNode? c = Node(0);
                        SearchFieldDefinition? fs = spec.GetField(b.Text());
                        if (fs != null && c != null) return QueryNodes.NumericNode(c, spec, fs);
                        return null;
                    }
                case 53: // numeric_range ::= LSQB num num RSQB
                    {
                        RangeNumber b = (RangeNumber)At(-2)!;
                        RangeNumber c = (RangeNumber)At(-1)!;
                        QueryNode a = QueryNodes.New(QueryNodeTypeEnum.Numeric);
                        QueryNumericFilter nf = new QueryNumericFilter();
                        nf.Min = b.Num;
                        nf.Max = c.Num;
                        nf.MinInclusive = b.Inclusive;
                        nf.MaxInclusive = c.Inclusive;
                        a.Numeric = nf;
                        return a;
                    }
                case 54: // expr ::= modifier COLON geo_filter
                    {
                        QueryToken b = Tok(-2);
                        QueryNode? a = Node(0);
                        if (a == null) return null;
                        SearchFieldDefinition? fs = spec.GetField(b.Text());
                        QueryNodes.SetGeoField(a, spec, fs);
                        if (fs == null) return null;
                        return a;
                    }
                case 55: // geo_filter ::= LSQB num num num TERM RSQB
                    {
                        RangeNumber b = (RangeNumber)At(-4)!;
                        RangeNumber c = (RangeNumber)At(-3)!;
                        RangeNumber d = (RangeNumber)At(-2)!;
                        QueryToken e = Tok(-1);
                        QueryNode a = QueryNodes.New(QueryNodeTypeEnum.Geo);
                        QueryGeoFilter gf = new QueryGeoFilter();
                        gf.Longitude = b.Num;
                        gf.Latitude = c.Num;
                        gf.Radius = d.Num;
                        gf.Unit = QueryNodes.ParseUnitBuffer(e.Text(), e.Len);
                        a.Geo = gf;
                        ValidateGeo(gf, q.Status);
                        return a;
                    }
                case 56: // num ::= NUMBER
                    {
                        RangeNumber a = new RangeNumber();
                        a.Num = Tok(0).NumVal;
                        a.Inclusive = true;
                        return a;
                    }
                case 57: // num ::= LP num
                    {
                        RangeNumber b = (RangeNumber)At(0)!;
                        RangeNumber a = new RangeNumber();
                        a.Num = b.Num;
                        a.Inclusive = false;
                        return a;
                    }
                case 58: // num ::= MINUS num
                    {
                        RangeNumber b = (RangeNumber)At(0)!;
                        RangeNumber a = new RangeNumber();
                        a.Num = -b.Num;
                        a.Inclusive = b.Inclusive;
                        return a;
                    }
                case 59: // term ::= TERM
                case 60: // term ::= NUMBER
                    return Tok(0).Copy();
                default:
                    return null;
            }
        }

        #endregion

        #region Private-Methods

        private UInt128 FieldBit(string name)
        {
            SearchFieldDefinition? fs = State.Index.GetField(name);
            if (fs == null || (fs.Type & SearchFieldTypeEnum.Text) == 0 || fs.NoIndex) return UInt128.Zero;
            return fs.TextFieldBit();
        }

        private static int UnescapeInPlace(QueryToken t)
        {
            if (t.S < 0 || t.Len <= 0 || t.S + t.Len > t.Buffer.Length) return t.Len;
            return QueryGrammarV2.Unescapen(t.Buffer, t.S, t.Len);
        }

        private static void ValidateGeo(QueryGeoFilter gf, QueryStatus status)
        {
            if (gf.Unit == "<badunit>")
            {
                status.Set(QueryNodes.SyntaxPrefix, "Invalid GeoFilter unit");
                return;
            }
            if (gf.Latitude > 90 || gf.Latitude < -90 || gf.Longitude > 180 || gf.Longitude < -180)
            {
                status.Set(QueryNodes.SyntaxPrefix, "Invalid GeoFilter lat/lon");
                return;
            }
            if (gf.Radius <= 0)
            {
                status.Set(QueryNodes.SyntaxPrefix, "Invalid GeoFilter radius");
            }
        }

        #endregion

        #region Nested-Types

        /// <summary>
        /// A range end (<c>RangeNumber</c>).
        /// </summary>
        internal sealed class RangeNumber
        {
            internal double Num = 0;
            internal bool Inclusive = true;
        }

        #endregion
    }
}
