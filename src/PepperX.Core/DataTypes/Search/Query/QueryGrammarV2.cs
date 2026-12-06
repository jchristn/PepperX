namespace PepperX.Core.DataTypes.Search.Query
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// The reduce actions of RediSearch's v2 query grammar (<c>v2/parser.y</c>, dialects 2 to 4), rule numbers as in
    /// the generated <c>parser.c</c>.
    /// </summary>
    internal sealed class QueryGrammarV2 : LemonParser
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">Parse state.</param>
        internal QueryGrammarV2(QueryParseState state)
            : base(state, QueryTablesV2.Action, QueryTablesV2.Lookahead, QueryTablesV2.ShiftOffset, QueryTablesV2.ReduceOffset,
                  QueryTablesV2.Default, QueryTablesV2.RuleLhs, QueryTablesV2.RuleNRhs, QueryTablesV2.Fallback,
                  QueryTablesV2.MaxShift, QueryTablesV2.MinShiftreduce, QueryTablesV2.MaxShiftreduce,
                  QueryTablesV2.ErrorAction, QueryTablesV2.AcceptAction, QueryTablesV2.MinReduce, QueryTablesV2.Stackdepth)
        {
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void OnStackOverflow()
        {
            State.Status.Set(QueryNodes.SyntaxPrefix, "Parser stack overflow. Try moving nested parentheses more to the left");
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
                case 2: // query ::= star
                    q.Root = QueryNodes.New(QueryNodeTypeEnum.Wildcard);
                    return null;
                case 3: // expr ::= text_expr
                case 8: // expr ::= union
                case 13: // text_expr ::= text_union
                case 29: // text_expr ::= affix
                case 30: // text_expr ::= verbatim
                    return Node(0);
                case 4: // expr ::= expr expr
                case 5: // expr ::= text_expr expr
                case 6: // expr ::= expr text_expr
                case 7: // text_expr ::= text_expr text_expr
                    return IntersectionStep(Node(-1), Node(0));
                case 9: // union ::= expr OR expr
                case 10: // union ::= union OR expr
                case 11: // union ::= text_expr OR expr
                case 12: // union ::= expr OR text_expr
                case 14: // text_union ::= text_expr OR text_expr
                case 15: // text_union ::= text_union OR text_expr
                    return UnionStep(Node(-2), Node(0));
                case 16: // expr ::= modifier COLON text_expr
                    {
                        FieldName b = (FieldName)At(-2)!;
                        QueryNode? c = Node(0);
                        if (!FieldIs(b.Fs, SearchFieldTypeEnum.Text))
                        {
                            WrongFieldType(b, "TEXT");
                            return null;
                        }
                        if (c == null) return null;
                        c.SetFieldMask(b.Fs!.TextFieldBit());
                        return c;
                    }
                case 17: // expr ::= modifierlist COLON text_expr
                    {
                        List<FieldName>? b = At(-2) as List<FieldName>;
                        QueryNode? c = Node(0);
                        if (c == null) return null;
                        UInt128 mask = UInt128.Zero;
                        if (b != null)
                        {
                            foreach (FieldName f in b)
                            {
                                if (f.Fs != null) mask |= f.Fs.TextFieldBit();
                            }
                        }
                        c.SetFieldMask(mask);
                        return c;
                    }
                case 18: // expr ::= LP expr RP
                case 19: // text_expr ::= LP text_expr RP
                    return Node(-1);
                case 20: // attribute ::= ATTRIBUTE COLON param_term
                    {
                        QueryToken b = Tok(-2);
                        QueryToken c = Tok(0);
                        string value = c.Text();
                        int valueLen = c.Len;
                        if (c.Type == QueryTokenTypeEnum.ParamTerm)
                        {
                            byte[]? found = null;
                            string name = c.Text();
                            if (q.Options.Parameters != null && q.Options.Parameters.TryGetValue(name, out found) && found != null)
                            {
                                value = QueryNodes.CString(Encoding.UTF8.GetString(found));
                                valueLen = found.Length;
                            }
                            else
                            {
                                q.Status.Set(QueryNodes.NoParamPrefix, "Parameter not found", " `" + name + "`");
                            }
                        }
                        QueryAttribute a = new QueryAttribute();
                        a.Name = b.Text();
                        a.Value = value;
                        a.ValueLen = valueLen;
                        return a;
                    }
                case 21: // attribute_list ::= attribute
                    {
                        List<QueryAttribute> list = new List<QueryAttribute>();
                        list.Add((QueryAttribute)At(0)!);
                        return list;
                    }
                case 22: // attribute_list ::= attribute_list SEMICOLON attribute
                    {
                        List<QueryAttribute>? list = At(-2) as List<QueryAttribute>;
                        if (list == null) list = new List<QueryAttribute>();
                        list.Add((QueryAttribute)At(0)!);
                        return list;
                    }
                case 23: // attribute_list ::= attribute_list SEMICOLON
                    return At(-1);
                case 24: // attribute_list ::=
                    return null;
                case 25: // expr ::= expr ARROW LB attribute_list RB
                case 26: // text_expr ::= text_expr ARROW LB attribute_list RB
                    {
                        QueryNode? b = Node(-4);
                        List<QueryAttribute>? c = At(-1) as List<QueryAttribute>;
                        if (b != null && c != null) QueryAttributes.Apply(b, c, q.Status);
                        return b;
                    }
                case 27: // text_expr ::= EXACT
                    {
                        QueryToken b = Tok(0);
                        QueryNode a = QueryNodes.Phrase(false);
                        foreach (string word in SplitExact(b))
                        {
                            QueryNodes.AddChild(a, QueryNodes.Token(q, SearchText.Normalize(word)));
                        }
                        a.Exact = true;
                        a.Verbatim = true;
                        return a;
                    }
                case 28: // text_expr ::= param_term
                    {
                        QueryToken b = Tok(0);
                        if (b.Type == QueryTokenTypeEnum.Term && q.IsStopWord(b)) return null;
                        return QueryNodes.TokenWithParams(q, b);
                    }
                case 31: // tag_termlist ::= param_term_case param_term_case
                    {
                        QueryNode a = QueryNodes.Phrase(false);
                        QueryNodes.AddChild(a, QueryNodes.TokenWithParams(q, Tok(-1)));
                        QueryNodes.AddChild(a, QueryNodes.TokenWithParams(q, Tok(0)));
                        return a;
                    }
                case 32: // tag_termlist ::= tag_termlist param_term_case
                    {
                        QueryNode? a = Node(-1);
                        if (a != null) QueryNodes.AddChild(a, QueryNodes.TokenWithParams(q, Tok(0)));
                        return a;
                    }
                case 33: // expr ::= MINUS expr
                case 34: // text_expr ::= MINUS text_expr
                    return NotStep(Node(0));
                case 35: // expr ::= TILDE expr
                case 36: // text_expr ::= TILDE text_expr
                    {
                        QueryNode? b = Node(0);
                        return b != null ? QueryNodes.Optional(b) : null;
                    }
                case 37: // affix ::= PREFIX
                    return QueryNodes.PrefixWithParams(q, Tok(0), true, false);
                case 38: // affix ::= SUFFIX
                    return QueryNodes.PrefixWithParams(q, Tok(0), false, true);
                case 39: // affix ::= CONTAINS
                    return QueryNodes.PrefixWithParams(q, Tok(0), true, true);
                case 40: // verbatim ::= WILDCARD
                    return QueryNodes.WildcardWithParams(q, Tok(0));
                case 41: // text_expr ::= PERCENT param_term PERCENT
                    return QueryNodes.FuzzyWithParams(q, Tok(-1), 1);
                case 42: // text_expr ::= PERCENT PERCENT param_term PERCENT PERCENT
                    return QueryNodes.FuzzyWithParams(q, Tok(-2), 2);
                case 43: // text_expr ::= PERCENT PERCENT PERCENT param_term PERCENT PERCENT PERCENT
                    return QueryNodes.FuzzyWithParams(q, Tok(-3), 3);
                case 44: // modifier ::= MODIFIER
                    {
                        QueryToken b = UnescapeFieldName(Tok(0));
                        FieldName a = new FieldName();
                        a.Tok = b;
                        a.Fs = spec.GetField(b.Text());
                        if (a.Fs == null) ReportSyntaxError(a.Tok, "Unknown field");
                        return a;
                    }
                case 45: // modifierlist ::= modifier OR term
                    {
                        FieldName b = (FieldName)At(-2)!;
                        QueryToken c = UnescapeFieldName(Tok(0));
                        if (!FieldIs(b.Fs, SearchFieldTypeEnum.Text))
                        {
                            WrongFieldType(b, "TEXT");
                            return null;
                        }
                        FieldName second = new FieldName();
                        second.Tok = c;
                        second.Fs = spec.GetField(c.Text());
                        if (second.Fs == null)
                        {
                            ReportSyntaxError(second.Tok, "Unknown field");
                            return null;
                        }
                        if (!FieldIs(second.Fs, SearchFieldTypeEnum.Text))
                        {
                            WrongFieldType(second, "TEXT");
                            return null;
                        }
                        List<FieldName> a = new List<FieldName>();
                        a.Add(b);
                        a.Add(second);
                        return a;
                    }
                case 46: // modifierlist ::= modifierlist OR term
                    {
                        List<FieldName>? b = At(-2) as List<FieldName>;
                        QueryToken c = UnescapeFieldName(Tok(0));
                        FieldName second = new FieldName();
                        second.Tok = c;
                        second.Fs = spec.GetField(c.Text());
                        if (second.Fs == null)
                        {
                            ReportSyntaxError(second.Tok, "Unknown field");
                            return null;
                        }
                        if (!FieldIs(second.Fs, SearchFieldTypeEnum.Text))
                        {
                            WrongFieldType(second, "TEXT");
                            return null;
                        }
                        if (b == null) b = new List<FieldName>();
                        b.Add(second);
                        return b;
                    }
                case 47: // expr ::= ISMISSING LP modifier RP
                    {
                        FieldName b = (FieldName)At(-1)!;
                        if (b.Fs == null || !b.Fs.IndexMissing)
                        {
                            ReportSyntaxError(b.Tok, "'ismissing' requires defining the field with 'INDEXMISSING'");
                            return null;
                        }
                        return QueryNodes.Missing(spec, b.Fs);
                    }
                case 48: // expr ::= modifier COLON LB tag_list RB
                    {
                        FieldName b = (FieldName)At(-4)!;
                        QueryNode? c = Node(-1);
                        if (!FieldIs(b.Fs, SearchFieldTypeEnum.Tag))
                        {
                            WrongFieldType(b, "TAG");
                            return null;
                        }
                        if (c == null) return null;
                        QueryNode a = QueryNodes.Tag(spec, b.Fs);
                        foreach (QueryNode child in c.Children) QueryNodes.AddChild(a, child);
                        return a;
                    }
                case 49: // tag_list ::= param_term_case
                    {
                        QueryNode a = QueryNodes.Phrase(false);
                        QueryNodes.AddChild(a, QueryNodes.TokenWithParams(q, Tok(0)));
                        return a;
                    }
                case 50: // tag_list ::= affix
                case 51: // tag_list ::= verbatim
                case 52: // tag_list ::= tag_termlist
                    {
                        QueryNode a = QueryNodes.Phrase(false);
                        QueryNodes.AddChild(a, Node(0));
                        return a;
                    }
                case 53: // tag_list ::= tag_list OR param_term_case
                    {
                        QueryNode? b = Node(-2);
                        if (b != null) QueryNodes.AddChild(b, QueryNodes.TokenWithParams(q, Tok(0)));
                        return b;
                    }
                case 54: // tag_list ::= tag_list OR affix
                case 55: // tag_list ::= tag_list OR verbatim
                case 56: // tag_list ::= tag_list OR tag_termlist
                    {
                        QueryNode? b = Node(-2);
                        if (b != null) QueryNodes.AddChild(b, Node(0));
                        return b;
                    }
                case 57: // expr ::= modifier COLON numeric_range
                    {
                        FieldName b = (FieldName)At(-2)!;
                        QueryNode? c = Node(0);
                        if (!FieldIs(b.Fs, SearchFieldTypeEnum.Numeric))
                        {
                            WrongFieldType(b, "NUMERIC");
                            return null;
                        }
                        if (c == null) return null;
                        return QueryNodes.NumericNode(c, spec, b.Fs);
                    }
                case 58: // numeric_range ::= LSQB param_num param_num RSQB
                    return Range(Tok(-2), Tok(-1), true, true);
                case 59: // numeric_range ::= LSQB exclusive_param_num param_num RSQB
                    return Range(Tok(-2), Tok(-1), false, true);
                case 60: // numeric_range ::= LSQB param_num exclusive_param_num RSQB
                    return Range(Tok(-2), Tok(-1), true, false);
                case 61: // numeric_range ::= LSQB exclusive_param_num exclusive_param_num RSQB
                    return Range(Tok(-2), Tok(-1), false, false);
                case 62: // numeric_range ::= LSQB param_num RSQB
                    {
                        QueryToken b = Tok(-1);
                        return QueryNodes.NumericFilterWithParams(q, b, b, true, true);
                    }
                case 63: // expr ::= modifier NOT_EQUAL param_num
                case 64: // expr ::= modifier EQUALS param_num
                case 65: // expr ::= modifier GT param_num
                case 66: // expr ::= modifier GE param_num
                case 67: // expr ::= modifier LT param_num
                case 68: // expr ::= modifier LE param_num
                    {
                        FieldName b = (FieldName)At(-2)!;
                        QueryToken c = Tok(0);
                        if (!FieldIs(b.Fs, SearchFieldTypeEnum.Numeric))
                        {
                            WrongFieldType(b, "NUMERIC");
                            return null;
                        }
                        QueryNode qp;
                        if (rule == 63 || rule == 64) qp = QueryNodes.NumericFilterWithParams(q, c, c, true, true);
                        else if (rule == 65) qp = QueryNodes.NumericFilterWithParams(q, c, null, false, true);
                        else if (rule == 66) qp = QueryNodes.NumericFilterWithParams(q, c, null, true, true);
                        else if (rule == 67) qp = QueryNodes.NumericFilterWithParams(q, null, c, true, false);
                        else qp = QueryNodes.NumericFilterWithParams(q, null, c, true, true);
                        QueryNode e = QueryNodes.NumericNode(qp, spec, b.Fs);
                        return rule == 63 ? NotStep(e) : e;
                    }
                case 69: // expr ::= modifier COLON geo_filter
                    {
                        FieldName b = (FieldName)At(-2)!;
                        QueryNode? c = Node(0);
                        if (!FieldIs(b.Fs, SearchFieldTypeEnum.Geo))
                        {
                            WrongFieldType(b, "GEO");
                            return null;
                        }
                        if (c == null) return null;
                        QueryNodes.SetGeoField(c, spec, b.Fs);
                        return c;
                    }
                case 70: // geo_filter ::= LSQB param_num param_num param_num param_term RSQB
                    {
                        QueryToken b = Tok(-4).Copy();
                        QueryToken c = Tok(-3).Copy();
                        QueryToken d = Tok(-2);
                        QueryToken e = Tok(-1).Copy();
                        if (b.Type == QueryTokenTypeEnum.ParamNumeric) b.Type = QueryTokenTypeEnum.ParamGeoCoord;
                        if (c.Type == QueryTokenTypeEnum.ParamNumeric) c.Type = QueryTokenTypeEnum.ParamGeoCoord;
                        if (e.Type == QueryTokenTypeEnum.ParamTerm) e.Type = QueryTokenTypeEnum.ParamGeoUnit;
                        return QueryNodes.GeoFilterWithParams(q, b, c, d, e);
                    }
                case 71: // expr ::= modifier COLON geometry_query
                    {
                        FieldName b = (FieldName)At(-2)!;
                        QueryNode? c = Node(0);
                        if (!FieldIs(b.Fs, SearchFieldTypeEnum.Geometry))
                        {
                            WrongFieldType(b, "GEOSHAPE");
                            return null;
                        }
                        if (c == null) return null;
                        if (c.Geometry != null)
                        {
                            c.Geometry.FieldIndex = spec.Fields.IndexOf(b.Fs!);
                            c.Geometry.FieldName = b.Fs!.Name;
                        }
                        c.FieldIndex = spec.Fields.IndexOf(b.Fs!);
                        c.FieldName = b.Fs!.Name;
                        return c;
                    }
                case 72: // geometry_query ::= LSQB TERM ATTRIBUTE RSQB
                    {
                        QueryToken b = Tok(-2);
                        QueryToken c = Tok(-1).Copy();
                        c.Type = QueryTokenTypeEnum.ParamTermCase;
                        QueryNode? a = QueryNodes.GeometryFromWkt(q, b.Text(), c);
                        if (a == null) ReportSyntaxError(c, "Syntax error: Expecting a geoshape predicate");
                        return a;
                    }
                case 73: // query ::= expr ARROW LSQB vector_query RSQB
                case 74: // query ::= text_expr ARROW LSQB vector_query RSQB
                    {
                        QueryNode? a = Node(-4);
                        QueryNode? b = Node(-1);
                        q.Root = b;
                        if (a != null && b != null) QueryNodes.AddChild(b, a);
                        return null;
                    }
                case 75: // query ::= star ARROW LSQB vector_query RSQB
                    {
                        QueryNode? b = Node(-1);
                        if (b != null && b.Vector != null) b.Vector.OrderByScore = true;
                        q.Root = b;
                        return null;
                    }
                case 76: // vector_query ::= vector_command vector_attribute_list vector_score_field
                    {
                        QueryNode? b = Node(-2);
                        List<VectorAttribute>? c = At(-1) as List<VectorAttribute>;
                        if (b == null) return null;
                        SetScoreField(b, Tok(0));
                        SetVectorParams(b, c);
                        return b;
                    }
                case 77: // vector_query ::= vector_command vector_score_field
                    {
                        QueryNode? b = Node(-1);
                        if (b == null) return null;
                        SetScoreField(b, Tok(0));
                        return b;
                    }
                case 78: // vector_query ::= vector_command vector_attribute_list
                    {
                        QueryNode? b = Node(-1);
                        if (b == null) return null;
                        SetVectorParams(b, At(0) as List<VectorAttribute>);
                        return b;
                    }
                case 79: // vector_query ::= vector_command
                    return Node(0);
                case 80: // vector_score_field ::= as param_term_case
                    return Tok(0).Copy();
                case 81: // query ::= expr ARROW LSQB vector_query RSQB ARROW LB attribute_list RB
                case 82: // query ::= text_expr ARROW LSQB vector_query RSQB ARROW LB attribute_list RB
                    {
                        QueryNode? a = Node(-8);
                        QueryNode? b = Node(-5);
                        List<QueryAttribute>? c = At(-1) as List<QueryAttribute>;
                        q.Root = b;
                        if (b != null && c != null) QueryAttributes.Apply(b, c, q.Status);
                        if (a != null && b != null) QueryNodes.AddChild(b, a);
                        return null;
                    }
                case 83: // query ::= star ARROW LSQB vector_query RSQB ARROW LB attribute_list RB
                    {
                        QueryNode? b = Node(-5);
                        List<QueryAttribute>? c = At(-1) as List<QueryAttribute>;
                        if (b != null && b.Vector != null) b.Vector.OrderByScore = true;
                        q.Root = b;
                        if (b != null && c != null) QueryAttributes.Apply(b, c, q.Status);
                        return null;
                    }
                case 84: // vector_command ::= TERM param_size modifier ATTRIBUTE
                    {
                        QueryToken t = Tok(-3);
                        QueryToken b = Tok(-2);
                        FieldName c = (FieldName)At(-1)!;
                        QueryToken d = Tok(0).Copy();
                        if (!FieldIs(c.Fs, SearchFieldTypeEnum.Vector))
                        {
                            WrongFieldType(c, "VECTOR");
                            return null;
                        }
                        if (t.Len == 3 && QueryNodes.EqIgnoreCase(t.Text(), "KNN"))
                        {
                            d.Type = QueryTokenTypeEnum.ParamVec;
                            QueryNode a = QueryNodes.VectorWithParams(q, true, b, d);
                            a.Vector!.FieldIndex = spec.Fields.IndexOf(c.Fs!);
                            a.Vector.FieldName = c.Fs!.Name;
                            a.FieldIndex = a.Vector.FieldIndex;
                            a.FieldName = a.Vector.FieldName;
                            a.Vector.ScoreField = "__" + c.Tok.Text() + "_score";
                            return a;
                        }
                        ReportSyntaxError(t, "Syntax error: Expecting Vector Similarity command");
                        return null;
                    }
                case 85: // vector_attribute ::= TERM param_term
                    {
                        QueryToken b = Tok(-1);
                        QueryToken c = Tok(0);
                        VectorAttribute a = new VectorAttribute();
                        a.Name = b.Text();
                        a.Value = c.Text();
                        a.NeedResolve = c.Type == QueryTokenTypeEnum.ParamTerm;
                        return a;
                    }
                case 86: // vector_attribute_list ::= vector_attribute_list vector_attribute
                    {
                        List<VectorAttribute>? b = At(-1) as List<VectorAttribute>;
                        if (b == null) b = new List<VectorAttribute>();
                        b.Add((VectorAttribute)At(0)!);
                        return b;
                    }
                case 87: // vector_attribute_list ::= vector_attribute
                    {
                        List<VectorAttribute> a = new List<VectorAttribute>();
                        a.Add((VectorAttribute)At(0)!);
                        return a;
                    }
                case 88: // expr ::= modifier COLON LSQB vector_range_command RSQB
                    {
                        FieldName b = (FieldName)At(-4)!;
                        QueryNode? c = Node(-1);
                        if (!FieldIs(b.Fs, SearchFieldTypeEnum.Vector))
                        {
                            WrongFieldType(b, "VECTOR");
                            return null;
                        }
                        if (c == null) return null;
                        c.Vector!.FieldIndex = spec.Fields.IndexOf(b.Fs!);
                        c.Vector.FieldName = b.Fs!.Name;
                        c.FieldIndex = c.Vector.FieldIndex;
                        c.FieldName = c.Vector.FieldName;
                        return c;
                    }
                case 89: // vector_range_command ::= TERM param_num ATTRIBUTE
                    {
                        QueryToken t = Tok(-2);
                        QueryToken b = Tok(-1);
                        QueryToken c = Tok(0).Copy();
                        if (t.Len == 12 && QueryNodes.EqIgnoreCase(t.Text(), "VECTOR_RANGE"))
                        {
                            c.Type = QueryTokenTypeEnum.ParamVec;
                            return QueryNodes.VectorWithParams(q, false, b, c);
                        }
                        ReportSyntaxError(t, "Syntax error: expecting vector similarity range command");
                        return null;
                    }
                case 90: // num ::= SIZE
                case 91: // num ::= NUMBER
                    return Tok(0).Copy();
                case 92: // num ::= MINUS num
                    {
                        QueryToken b = Tok(0).Copy();
                        b.NumVal = -b.NumVal;
                        return b;
                    }
                case 93: // term ::= TERM
                    return Retype(Tok(0), QueryTokenTypeEnum.Term);
                case 94: // term ::= NUMBER
                    return Retype(Tok(0), QueryTokenTypeEnum.Numeric);
                case 95: // term ::= SIZE
                    return Retype(Tok(0), QueryTokenTypeEnum.Size);
                case 96: // param_term ::= term
                    return Tok(0).Copy();
                case 97: // param_term ::= ATTRIBUTE
                    return Retype(Tok(0), QueryTokenTypeEnum.ParamTerm);
                case 98: // param_term_case ::= term
                    return Retype(Tok(0), QueryTokenTypeEnum.TermCase);
                case 99: // param_term_case ::= ATTRIBUTE
                    return Retype(Tok(0), QueryTokenTypeEnum.ParamTermCase);
                case 100: // param_size ::= SIZE
                    return Retype(Tok(0), QueryTokenTypeEnum.Size);
                case 101: // param_size ::= ATTRIBUTE
                    return Retype(Tok(0), QueryTokenTypeEnum.ParamSize);
                case 102: // param_num ::= ATTRIBUTE
                    return Retype(Tok(0), QueryTokenTypeEnum.ParamNumeric);
                case 103: // param_num ::= MINUS ATTRIBUTE
                    {
                        QueryToken a = Retype(Tok(0), QueryTokenTypeEnum.ParamNumeric);
                        a.Sign = -1;
                        return a;
                    }
                case 104: // param_num ::= num
                    return Retype(Tok(0), QueryTokenTypeEnum.Numeric);
                case 105: // exclusive_param_num ::= LP num
                    {
                        QueryToken a = Tok(-1).Copy();
                        a.NumVal = Tok(0).NumVal;
                        a.Type = QueryTokenTypeEnum.Numeric;
                        return a;
                    }
                case 106: // exclusive_param_num ::= LP ATTRIBUTE
                    return Retype(Tok(0), QueryTokenTypeEnum.ParamNumeric);
                case 107: // exclusive_param_num ::= LP MINUS ATTRIBUTE
                    {
                        QueryToken a = Retype(Tok(0), QueryTokenTypeEnum.ParamNumeric);
                        a.Sign = -1;
                        return a;
                    }
                case 108: // star ::= STAR
                case 109: // star ::= LP star RP
                case 110: // as ::= AS_T
                    return null;
                default:
                    return null;
            }
        }

        #endregion

        #region Private-Methods

        private static QueryToken Retype(QueryToken t, QueryTokenTypeEnum type)
        {
            QueryToken a = t.Copy();
            a.Type = type;
            return a;
        }

        private QueryNode Range(QueryToken b, QueryToken c, bool incMin, bool incMax)
        {
            QueryToken min = b.Copy();
            QueryToken max = c.Copy();
            if (min.Type == QueryTokenTypeEnum.ParamNumeric) min.Type = QueryTokenTypeEnum.ParamNumericMinRange;
            if (max.Type == QueryTokenTypeEnum.ParamNumeric) max.Type = QueryTokenTypeEnum.ParamNumericMaxRange;
            return QueryNodes.NumericFilterWithParams(State, min, max, incMin, incMax);
        }

        private void SetScoreField(QueryNode b, QueryToken d)
        {
            if (b.Vector == null) return;
            QueryVectorFilter vq = b.Vector;
            vq.ScoreField = null;
            if (b.Params == null) b.Params = new List<QueryParam>();
            QueryNodes.SetParam(State, b.Params, d, "score", v => vq.ScoreField = v, null, null, null);
        }

        private static void SetVectorParams(QueryNode b, List<VectorAttribute>? c)
        {
            if (b.Vector == null || c == null) return;
            b.Vector.Attributes.Clear();
            b.Vector.AttributeNeedsResolve.Clear();
            foreach (VectorAttribute v in c)
            {
                b.Vector.Attributes.Add(new KeyValuePair<string, string>(v.Name, v.Value));
                b.Vector.AttributeNeedsResolve.Add(v.NeedResolve);
            }
        }

        private QueryToken UnescapeFieldName(QueryToken tok)
        {
            QueryToken t = tok.Copy();
            bool hasBackslash = false;
            for (int i = 0; i < t.Len && t.S + i < t.Buffer.Length; i++)
            {
                if (t.Buffer[t.S + i] == '\\')
                {
                    hasBackslash = true;
                    break;
                }
            }
            if (!hasBackslash) return t;
            byte[] copy = new byte[t.Len + 1];
            int n = Math.Min(t.Len, t.Buffer.Length - t.S);
            for (int i = 0; i < n; i++)
            {
                byte b = t.Buffer[t.S + i];
                if (b == 0) break;
                copy[i] = b;
            }
            int len = Unescapen(copy, 0, t.Len);
            t.Buffer = copy;
            t.S = 0;
            t.Len = len;
            return t;
        }

        /// <summary>
        /// <c>unescapen</c>: remove backslashes before punctuation and spaces, in place.
        /// </summary>
        internal static int Unescapen(byte[] s, int start, int sz)
        {
            int dst = start;
            int src = start;
            int end = start + sz;
            while (src < end)
            {
                if (s[src] == '\\' && src + 1 < end && (SearchText.IsPunct(s[src + 1]) || SearchText.IsSpace(s[src + 1])))
                {
                    ++src;
                    continue;
                }
                s[dst++] = s[src++];
            }
            return dst - start;
        }

        private static bool FieldIs(SearchFieldDefinition? fs, SearchFieldTypeEnum type)
        {
            return fs != null && (fs.Type & type) != 0;
        }

        private void WrongFieldType(FieldName f, string typeName)
        {
            ReportSyntaxError(f.Tok, "Expected a " + typeName + " field");
        }

        private void ReportSyntaxError(QueryToken tok, string msg)
        {
            if (tok.Type == QueryTokenTypeEnum.Term || tok.Type == QueryTokenTypeEnum.TermCase)
            {
                State.Status.Set(QueryNodes.SyntaxPrefix, msg, " at offset " + tok.Pos + " near " + tok.Text());
            }
            else if (tok.Type == QueryTokenTypeEnum.Numeric)
            {
                State.Status.Set(QueryNodes.SyntaxPrefix, msg, " at offset " + tok.Pos + " near " + QueryNodes.F(tok.NumVal));
            }
            else
            {
                State.Status.Set(QueryNodes.SyntaxPrefix, msg, " at offset " + tok.Pos);
            }
        }

        private static List<string> SplitExact(QueryToken b)
        {
            // toksep2 over the phrase bytes with the parser separator map.
            List<string> words = new List<string>();
            int start = b.S;
            int end = b.S + b.Len;
            if (end > b.Buffer.Length) end = b.Buffer.Length;
            int pos = start;
            int orig = start;
            bool escaped = false;
            while (pos < end && b.Buffer[pos] != 0)
            {
                byte c = b.Buffer[pos];
                if (IsParserSeparator(c) && !escaped)
                {
                    if (pos - orig > 0) words.Add(Encoding.UTF8.GetString(b.Buffer, orig, pos - orig));
                    pos++;
                    orig = pos;
                    escaped = false;
                    continue;
                }
                escaped = !escaped && c == '\\';
                pos++;
            }
            if (pos - orig > 0) words.Add(Encoding.UTF8.GetString(b.Buffer, orig, pos - orig));
            return words;
        }

        private static bool IsParserSeparator(byte c)
        {
            switch ((char)c)
            {
                case ' ': case '\t': case ',': case '.': case '/': case '(': case ')': case '{': case '}':
                case '[': case ']': case ':': case ';': case '~': case '!': case '@': case '#': case '%':
                case '^': case '&': case '*': case '-': case '=': case '+': case '|': case '\'': case '`':
                case '"': case '<': case '>': case '?':
                    return true;
                default:
                    return false;
            }
        }

        private static QueryNode? IntersectionStep(QueryNode? b, QueryNode? c)
        {
            if (b != null && c != null)
            {
                QueryNode a;
                QueryNode child;
                if (b.Type == QueryNodeTypeEnum.Phrase && !b.Exact && b.FieldMask == QueryNode.AllFields)
                {
                    a = b;
                    child = c;
                }
                else if (c.Type == QueryNodeTypeEnum.Phrase && !c.Exact && c.FieldMask == QueryNode.AllFields)
                {
                    a = c;
                    child = b;
                }
                else
                {
                    a = QueryNodes.Phrase(false);
                    QueryNodes.AddChild(a, b);
                    child = c;
                }
                QueryNodes.AddChild(a, child);
                return a;
            }
            return b ?? c;
        }

        private static QueryNode? UnionStep(QueryNode? b, QueryNode? c)
        {
            if (b != null && c != null)
            {
                QueryNode a;
                QueryNode child;
                if (b.Type == QueryNodeTypeEnum.Union && b.FieldMask == QueryNode.AllFields)
                {
                    a = b;
                    child = c;
                }
                else if (c.Type == QueryNodeTypeEnum.Union && c.FieldMask == QueryNode.AllFields)
                {
                    a = c;
                    child = b;
                }
                else
                {
                    a = QueryNodes.Union();
                    QueryNodes.AddChild(a, b);
                    child = c;
                }
                QueryNodes.AddChild(a, child);
                return a;
            }
            return b ?? c;
        }

        /// <summary>
        /// <c>not_step</c>: NOT(NOT(A)) is A.
        /// </summary>
        internal static QueryNode? NotStep(QueryNode? child)
        {
            if (child == null) return null;
            if (child.Type == QueryNodeTypeEnum.Not && child.Children.Count > 0) return child.Children[0];
            return QueryNodes.Not(child);
        }

        #endregion

        #region Nested-Types

        /// <summary>
        /// A field reference (<c>FieldName</c>).
        /// </summary>
        internal sealed class FieldName
        {
            internal QueryToken Tok = new QueryToken();
            internal SearchFieldDefinition? Fs = null;
        }

        /// <summary>
        /// A vector query attribute (<c>SingleVectorQueryParam</c>).
        /// </summary>
        internal sealed class VectorAttribute
        {
            internal string Name = String.Empty;
            internal string Value = String.Empty;
            internal bool NeedResolve = false;
        }

        #endregion
    }
}
