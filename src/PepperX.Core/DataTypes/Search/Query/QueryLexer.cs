namespace PepperX.Core.DataTypes.Search.Query
{
    using System;

    /// <summary>
    /// A port of RediSearch's Ragel query scanners (<c>lexer.c</c> for dialect 1 and for dialects 2 to 4): the
    /// table-driven longest-match automaton runs over the query's UTF-8 bytes (as C <c>signed char</c>) and each
    /// pattern's action feeds tokens to the Lemon parser. Pattern actions are identified by their source line.
    /// </summary>
    internal sealed class QueryLexer
    {
        #region Private-Members

        private readonly QueryParseState _State;
        private readonly LemonParser _Parser;
        private readonly RagelTables _T;
        private readonly bool _V2;
        private readonly byte[] _Raw;
        private readonly int _Len;
        private readonly QueryToken _Tok;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">Parse state (its <c>Raw</c> ends with an extra NUL byte).</param>
        /// <param name="parser">Parser.</param>
        /// <param name="v2">Use the v2 scanner.</param>
        internal QueryLexer(QueryParseState state, LemonParser parser, bool v2)
        {
            _State = state;
            _Parser = parser;
            _V2 = v2;
            _T = v2 ? RagelTables.V2 : RagelTables.V1;
            _Raw = state.Raw;
            _Len = state.Raw.Length - 1;
            _Tok = new QueryToken();
            _Tok.Buffer = _Raw;
            _Tok.Sign = v2 ? 1 : 0;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Scan the whole query, then send the end of input when no error occurred.
        /// </summary>
        internal void Run()
        {
            int cs = _T.Start;
            int act = 0;
            int ts = -1;
            int te = 0;
            int p = 0;
            int pe = _Len;
            int eof = pe;
            int trans = 0;

            if (p == pe) goto TestEof;

            Resume:
            {
                int acts = _T.FromStateActions[cs];
                int nacts = _T.Actions[acts++];
                while (nacts-- > 0)
                {
                    int a = _T.Actions[acts++];
                    if (a == 1) ts = p;
                }
            }
            {
                int c = (sbyte)_Raw[p];
                int keys = _T.KeyOffsets[cs];
                trans = _T.IndexOffsets[cs];
                int klen = _T.SingleLengths[cs];
                bool matched = false;
                if (klen > 0)
                {
                    int lower = keys;
                    int upper = keys + klen - 1;
                    while (upper >= lower)
                    {
                        int mid = lower + ((upper - lower) >> 1);
                        if (c < _T.TransKeys[mid]) upper = mid - 1;
                        else if (c > _T.TransKeys[mid]) lower = mid + 1;
                        else
                        {
                            trans += mid - keys;
                            matched = true;
                            break;
                        }
                    }
                    if (!matched)
                    {
                        keys += klen;
                        trans += klen;
                    }
                }
                if (!matched)
                {
                    klen = _T.RangeLengths[cs];
                    if (klen > 0)
                    {
                        int lower = keys;
                        int upper = keys + (klen << 1) - 2;
                        while (upper >= lower)
                        {
                            int mid = lower + (((upper - lower) >> 1) & ~1);
                            if (c < _T.TransKeys[mid]) upper = mid - 2;
                            else if (c > _T.TransKeys[mid + 1]) lower = mid + 2;
                            else
                            {
                                trans += (mid - keys) >> 1;
                                matched = true;
                                break;
                            }
                        }
                        if (!matched) trans += klen;
                    }
                }
                trans = _T.Indicies[trans];
            }

            EofTrans:
            cs = _T.TransTargs[trans];
            if (_T.TransActions[trans] != 0)
            {
                int acts = _T.TransActions[trans];
                int nacts = _T.Actions[acts++];
                while (nacts-- > 0)
                {
                    int a = _T.Actions[acts++];
                    int kind = _T.ActionKind[a];
                    int arg = _T.ActionArg[a];
                    switch (kind)
                    {
                        case 2:
                            te = p + 1;
                            break;
                        case 3:
                            act = arg;
                            break;
                        case 4:
                            te = p + 1;
                            if (!Body(arg, ts, te)) goto Out;
                            break;
                        case 5:
                            te = p;
                            p--;
                            if (!Body(arg, ts, te)) goto Out;
                            break;
                        case 6:
                            p = te - 1;
                            if (!Body(arg, ts, te)) goto Out;
                            break;
                        case 7:
                            p = te - 1;
                            {
                                int line = act >= 0 && act < _T.ActBodyLine.Length ? _T.ActBodyLine[act] : 0;
                                if (line != 0 && !Body(line, ts, te)) goto Out;
                            }
                            break;
                        default:
                            break;
                    }
                }
            }

            {
                int acts = _T.ToStateActions[cs];
                int nacts = _T.Actions[acts++];
                while (nacts-- > 0)
                {
                    int a = _T.Actions[acts++];
                    if (a == 0) ts = -1;
                }
            }

            if (++p != pe) goto Resume;

            TestEof:
            if (p == eof)
            {
                if (_T.EofTrans[cs] > 0)
                {
                    trans = _T.EofTrans[cs] - 1;
                    goto EofTrans;
                }
            }

            Out:
            if (_State.Status.Ok)
            {
                _Parser.Parse(0, _Tok);
            }
            if (!_State.Status.Ok) _State.Root = null;
        }

        #endregion

        #region Private-Methods

        private int RawAt(int i)
        {
            return i >= 0 && i < _Raw.Length ? _Raw[i] : 0;
        }

        private void SetS(int s)
        {
            _Tok.Buffer = _Raw;
            _Tok.S = s;
        }

        private bool Emit(int major, QueryToken tok)
        {
            _Parser.Parse(major, tok);
            return _State.Status.Ok;
        }

        private bool Body(int line, int ts, int te)
        {
            return _V2 ? BodyV2(line, ts, te) : BodyV1(line, ts, te);
        }

        private bool BodyV1(int line, int ts, int te)
        {
            QueryToken tok = _Tok;
            int consumed;
            bool outOfRange;
            switch (line)
            {
                case 63:
                    SetS(ts);
                    tok.Len = te - ts;
                    tok.NumVal = FastFloat.Parse(_Raw, ts, _Len, out consumed, out outOfRange);
                    tok.Pos = ts;
                    return Emit(V1.NUMBER, tok);
                case 75:
                    tok.Pos = ts;
                    tok.Len = te - (ts + 1);
                    SetS(ts + 1);
                    return Emit(V1.MODIFIER, tok);
                case 84:
                    tok.Pos = ts;
                    tok.Len = te - (ts + 1);
                    SetS(ts + 1);
                    return Emit(V1.ATTRIBUTE, tok);
                case 93:
                    tok.Pos = ts;
                    tok.Len = te - ts;
                    SetS(ts + 1);
                    return Emit(V1.ARROW, tok);
                case 102:
                    tok.Pos = ts;
                    SetS(ts);
                    tok.Len = te - ts;
                    tok.NumVal = RawAt(ts) == '-' ? Double.NegativeInfinity : Double.PositiveInfinity;
                    return Emit(V1.NUMBER, tok);
                case 113: tok.Pos = ts; return Emit(V1.QUOTE, tok);
                case 120: tok.Pos = ts; return Emit(V1.OR, tok);
                case 127: tok.Pos = ts; return Emit(V1.LP, tok);
                case 135: tok.Pos = ts; return Emit(V1.RP, tok);
                case 142: tok.Pos = ts; return Emit(V1.LB, tok);
                case 149: tok.Pos = ts; return Emit(V1.RB, tok);
                case 156: tok.Pos = ts; return Emit(V1.COLON, tok);
                case 163: tok.Pos = ts; return Emit(V1.SEMICOLON, tok);
                case 171: tok.Pos = ts; return Emit(V1.MINUS, tok);
                case 178: tok.Pos = ts; return Emit(V1.TILDE, tok);
                case 185: tok.Pos = ts; return Emit(V1.STAR, tok);
                case 192: tok.Pos = ts; return Emit(V1.PERCENT, tok);
                case 199: tok.Pos = ts; return Emit(V1.LSQB, tok);
                case 206: tok.Pos = ts; return Emit(V1.RSQB, tok);
                case 213:
                case 214:
                case 215:
                    return true;
                case 217:
                    tok.Len = te - ts;
                    SetS(ts);
                    tok.NumVal = 0;
                    tok.Pos = ts;
                    return Emit(_State.IsStopWord(tok) ? V1.STOPWORD : V1.TERM, tok);
                case 231:
                    tok.Len = te - ts - 1;
                    SetS(ts);
                    tok.NumVal = 0;
                    tok.Pos = ts;
                    return Emit(V1.PREFIX, tok);
                case 243:
                    {
                        int isAttr = RawAt(ts + 1) == '$' ? 1 : 0;
                        tok.Type = isAttr == 1 ? QueryTokenTypeEnum.ParamTerm : QueryTokenTypeEnum.Term;
                        tok.Len = te - (ts + 1 + isAttr);
                        SetS(ts + 1 + isAttr);
                        tok.NumVal = 0;
                        tok.Pos = ts;
                        return Emit(V1.SUFFIX, tok);
                    }
                case 256:
                    {
                        int isAttr = RawAt(ts + 1) == '$' ? 1 : 0;
                        tok.Type = isAttr == 1 ? QueryTokenTypeEnum.ParamTerm : QueryTokenTypeEnum.Term;
                        tok.Len = te - (ts + 2 + isAttr);
                        SetS(ts + 1 + isAttr);
                        tok.NumVal = 0;
                        tok.Pos = ts;
                        return Emit(V1.CONTAINS, tok);
                    }
                default:
                    return true;
            }
        }

        private bool BodyV2(int line, int ts, int te)
        {
            QueryToken tok = _Tok;
            int consumed;
            bool outOfRange;
            switch (line)
            {
                case 147:
                case 158:
                    SetS(ts);
                    tok.Len = te - ts;
                    tok.NumVal = FastFloat.Parse(_Raw, ts, te, out consumed, out outOfRange);
                    tok.Pos = ts;
                    return Emit(line == 147 ? V2.SIZE : V2.NUMBER, tok);
                case 169:
                    tok.Pos = ts;
                    tok.Len = te - (ts + 1);
                    SetS(ts + 1);
                    return Emit(V2.MODIFIER, tok);
                case 178:
                    tok.Pos = ts;
                    tok.Len = te - (ts + 1);
                    SetS(ts + 1);
                    return Emit(V2.ATTRIBUTE, tok);
                case 188: return NumericOp(V2.NOT_EQUAL, ts, te, '!', 2);
                case 194: return NumericOp(V2.EQUALS, ts, te, '=', 2);
                case 200: return NumericOp(V2.GT, ts, te, '>', 1);
                case 206: return NumericOp(V2.GE, ts, te, '>', 2);
                case 212: return NumericOp(V2.LT, ts, te, '<', 1);
                case 218: return NumericOp(V2.LE, ts, te, '<', 2);
                case 224:
                    tok.Pos = ts;
                    tok.Len = te - ts;
                    SetS(ts + 1);
                    return Emit(V2.ARROW, tok);
                case 233:
                    tok.Pos = ts;
                    tok.Len = te - ts;
                    SetS(ts);
                    return Emit(V2.AS_T, tok);
                case 242:
                    tok.Pos = ts;
                    SetS(ts);
                    tok.Len = te - ts;
                    tok.NumVal = RawAt(ts) == '-' ? Double.NegativeInfinity : Double.PositiveInfinity;
                    return Emit(V2.NUMBER, tok);
                case 253:
                    tok.Pos = ts;
                    tok.Buffer = new byte[1];
                    tok.S = 0;
                    tok.Len = 0;
                    return Emit(V2.TERM, tok);
                case 263:
                    tok.Pos = ts;
                    SetS(ts);
                    tok.Len = te - ts;
                    return Emit(V2.QUOTE, tok);
                case 270: tok.Pos = ts; return Emit(V2.OR, tok);
                case 277: tok.Pos = ts; return Emit(V2.LP, tok);
                case 285: tok.Pos = ts; return Emit(V2.RP, tok);
                case 292: tok.Pos = ts; return Emit(V2.LB, tok);
                case 299: tok.Pos = ts; return Emit(V2.RB, tok);
                case 306: tok.Pos = ts; return Emit(V2.COLON, tok);
                case 313: tok.Pos = ts; return Emit(V2.SEMICOLON, tok);
                case 321: tok.Pos = ts; return Emit(V2.MINUS, tok);
                case 328: tok.Pos = ts; return Emit(V2.TILDE, tok);
                case 335: tok.Pos = ts; return Emit(V2.STAR, tok);
                case 342: tok.Pos = ts; return Emit(V2.PERCENT, tok);
                case 349: tok.Pos = ts; return Emit(V2.LSQB, tok);
                case 356: tok.Pos = ts; return Emit(V2.RSQB, tok);
                case 363:
                case 364:
                case 365:
                    return true;
                case 367:
                    tok.Pos = ts;
                    tok.Len = te - ts;
                    SetS(ts);
                    return Emit(V2.ISMISSING, tok);
                case 376:
                    tok.Len = te - ts;
                    SetS(ts);
                    tok.NumVal = 0;
                    tok.Pos = ts;
                    return Emit(V2.TERM, tok);
                case 387:
                    tok.Len = te - (ts + 2);
                    SetS(ts + 1);
                    tok.NumVal = 0;
                    tok.Pos = ts;
                    return Emit(V2.EXACT, tok);
                case 398:
                    {
                        int isAttr = RawAt(ts) == '$' ? 1 : 0;
                        tok.Type = isAttr == 1 ? QueryTokenTypeEnum.ParamTerm : QueryTokenTypeEnum.Term;
                        tok.Len = te - (ts + 1 + isAttr);
                        SetS(ts + isAttr);
                        tok.NumVal = 0;
                        tok.Pos = ts;
                        return Emit(V2.PREFIX, tok);
                    }
                case 413:
                    tok.Type = QueryTokenTypeEnum.Term;
                    tok.Len = te - (ts + 3);
                    SetS(ts + 1);
                    tok.NumVal = 0;
                    tok.Pos = ts;
                    return Emit(V2.PREFIX, tok);
                case 427:
                    {
                        int isAttr = RawAt(ts + 1) == '$' ? 1 : 0;
                        tok.Type = isAttr == 1 ? QueryTokenTypeEnum.ParamTerm : QueryTokenTypeEnum.Term;
                        tok.Len = te - (ts + 1 + isAttr);
                        SetS(ts + 1 + isAttr);
                        tok.NumVal = 0;
                        tok.Pos = ts;
                        return Emit(V2.SUFFIX, tok);
                    }
                case 442:
                    tok.Type = QueryTokenTypeEnum.Term;
                    tok.Len = te - (ts + 3);
                    SetS(ts + 2);
                    tok.NumVal = 0;
                    tok.Pos = ts;
                    return Emit(V2.SUFFIX, tok);
                case 456:
                    {
                        int isAttr = RawAt(ts + 1) == '$' ? 1 : 0;
                        tok.Type = isAttr == 1 ? QueryTokenTypeEnum.ParamTerm : QueryTokenTypeEnum.Term;
                        tok.Len = te - (ts + 2 + isAttr);
                        SetS(ts + 1 + isAttr);
                        tok.NumVal = 0;
                        tok.Pos = ts;
                        return Emit(V2.CONTAINS, tok);
                    }
                case 471:
                    tok.Type = QueryTokenTypeEnum.Term;
                    tok.Len = te - (ts + 4);
                    SetS(ts + 2);
                    tok.NumVal = 0;
                    tok.Pos = ts;
                    return Emit(V2.CONTAINS, tok);
                case 498:
                    {
                        int isAttr = RawAt(ts + 2) == '$' ? 1 : 0;
                        tok.Type = isAttr == 1 ? QueryTokenTypeEnum.ParamWildcard : QueryTokenTypeEnum.Wildcard;
                        tok.Pos = ts + 2;
                        tok.Len = te - (ts + 3 + isAttr);
                        SetS(ts + 2 + isAttr);
                        tok.NumVal = 0;
                        return Emit(V2.WILDCARD, tok);
                    }
                default:
                    return true;
            }
        }

        private bool NumericOp(int operatorType, int ts, int te, char c1, int opLen)
        {
            // RSQuery_ParseNumericOp_v2 receives the token by value.
            QueryToken tok = _Tok.Copy();
            tok.Len = te - (ts + 1);
            tok.Pos = ts;
            tok.Buffer = _Raw;
            tok.S = ts + 1;

            int op = tok.S;
            while (op < _Raw.Length && _Raw[op] != 0 && _Raw[op] != c1) op++;
            int end1 = op - 1;
            int start2 = end1 + opLen + 1;
            int m = tok.S;
            bool escaped = RawAt(m) == '\\';
            while (m < end1)
            {
                if (SearchText.IsSpace(RawAt(m + 1)) && !escaped)
                {
                    end1 = m;
                    break;
                }
                ++m;
                escaped = !escaped && RawAt(m) == '\\';
            }
            tok.Len = end1 - tok.S + 1;
            _Parser.Parse(V2.MODIFIER, tok);
            if (!_State.Status.Ok) return false;

            tok.S = start2 - opLen;
            tok.Len = opLen;
            _Parser.Parse(operatorType, tok);
            if (!_State.Status.Ok) return false;

            while (SearchText.IsSpace(RawAt(start2))) ++start2;
            if ((RawAt(start2) == '+' || RawAt(start2) == '-') && RawAt(start2 + 1) == '$')
            {
                tok.Sign = RawAt(start2) == '-' ? -1 : 1;
                ++start2;
            }
            int isAttr = RawAt(start2) == '$' ? 1 : 0;
            tok.S = start2 + isAttr;
            tok.Len = te - tok.S;
            if (isAttr == 1)
            {
                _Parser.Parse(V2.ATTRIBUTE, tok);
            }
            else
            {
                int consumed;
                bool outOfRange;
                tok.NumVal = FastFloat.Parse(_Raw, tok.S, te, out consumed, out outOfRange);
                _Parser.Parse(V2.NUMBER, tok);
            }
            return _State.Status.Ok;
        }

        #endregion

        #region Token-Codes

        /// <summary>
        /// v1 token codes (<c>v1/parser.h</c>).
        /// </summary>
        internal static class V1
        {
            internal const int LOWEST = 1;
            internal const int TILDE = 2;
            internal const int TAGLIST = 3;
            internal const int QUOTE = 4;
            internal const int COLON = 5;
            internal const int MINUS = 6;
            internal const int NUMBER = 7;
            internal const int STOPWORD = 8;
            internal const int TERMLIST = 9;
            internal const int TERM = 10;
            internal const int PREFIX = 11;
            internal const int SUFFIX = 12;
            internal const int CONTAINS = 13;
            internal const int PERCENT = 14;
            internal const int ATTRIBUTE = 15;
            internal const int LP = 16;
            internal const int RP = 17;
            internal const int MODIFIER = 18;
            internal const int AND = 19;
            internal const int OR = 20;
            internal const int ORX = 21;
            internal const int ARROW = 22;
            internal const int STAR = 23;
            internal const int SEMICOLON = 24;
            internal const int LB = 25;
            internal const int RB = 26;
            internal const int LSQB = 27;
            internal const int RSQB = 28;
        }

        /// <summary>
        /// v2 token codes (<c>v2/parser.h</c>).
        /// </summary>
        internal static class V2
        {
            internal const int LOWEST = 1;
            internal const int TEXTEXPR = 2;
            internal const int ORX = 3;
            internal const int OR = 4;
            internal const int ISMISSING = 5;
            internal const int MODIFIER = 6;
            internal const int RP = 7;
            internal const int RB = 8;
            internal const int RSQB = 9;
            internal const int EXACT = 10;
            internal const int TERM = 11;
            internal const int QUOTE = 12;
            internal const int SQUOTE = 13;
            internal const int LP = 14;
            internal const int LB = 15;
            internal const int LSQB = 16;
            internal const int TILDE = 17;
            internal const int MINUS = 18;
            internal const int AND = 19;
            internal const int ARROW = 20;
            internal const int COLON = 21;
            internal const int NOT_EQUAL = 22;
            internal const int EQUALS = 23;
            internal const int GE = 24;
            internal const int GT = 25;
            internal const int LE = 26;
            internal const int LT = 27;
            internal const int NUMBER = 28;
            internal const int SIZE = 29;
            internal const int STAR = 30;
            internal const int TAGLIST = 31;
            internal const int TERMLIST = 32;
            internal const int PREFIX = 33;
            internal const int SUFFIX = 34;
            internal const int CONTAINS = 35;
            internal const int PERCENT = 36;
            internal const int ATTRIBUTE = 37;
            internal const int VERBATIM = 38;
            internal const int WILDCARD = 39;
            internal const int AS_T = 40;
            internal const int SEMICOLON = 41;
        }

        #endregion
    }
}
