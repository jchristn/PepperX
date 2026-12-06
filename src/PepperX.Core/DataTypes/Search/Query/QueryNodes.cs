namespace PepperX.Core.DataTypes.Search.Query
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// RediSearch's query node constructors (<c>query.c</c>), parameter references (<c>QueryParam_SetParam</c>), and
    /// parameter resolution (<c>QueryParam_Resolve</c>), with Redis's error texts.
    /// </summary>
    internal static class QueryNodes
    {
        #region Internal-Members

        internal const string SyntaxPrefix = "SEARCH_SYNTAX ";
        internal const string NoParamPrefix = "SEARCH_PARAM_NOT_FOUND ";
        internal const string NumericValuePrefix = "SEARCH_NUMERIC_VALUE_INVALID ";
        internal const string ParseArgsPrefix = "SEARCH_PARSE_ARGS ";
        internal const string NoOptionPrefix = "SEARCH_OPTION_INVALID ";
        internal const string InvalPrefix = "SEARCH_QUERY_BAD ";
        internal const string BadOrderPrefix = "SEARCH_ORDER_OPTION_BAD ";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// <c>NewQueryNode</c>.
        /// </summary>
        internal static QueryNode New(QueryNodeTypeEnum type)
        {
            return new QueryNode(type);
        }

        /// <summary>
        /// <c>NewTokenNode</c> with an already-prepared string.
        /// </summary>
        internal static QueryNode Token(QueryParseState q, string s)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Token);
            q.NumTokens++;
            ret.Term = s;
            return ret;
        }

        /// <summary>
        /// <c>NewTokenNode_WithParams</c>.
        /// </summary>
        internal static QueryNode TokenWithParams(QueryParseState q, QueryToken qt)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Token);
            q.NumTokens++;
            if (qt.Type == QueryTokenTypeEnum.Term || qt.Type == QueryTokenTypeEnum.TermCase
                || qt.Type == QueryTokenTypeEnum.Numeric || qt.Type == QueryTokenTypeEnum.Size)
            {
                ret.Term = qt.Type == QueryTokenTypeEnum.Term ? SearchText.Normalize(qt.Text()) : qt.Text();
                if (qt.Type == QueryTokenTypeEnum.Numeric || qt.Type == QueryTokenTypeEnum.Size) ret.Verbatim = true;
            }
            else
            {
                QueryNode node = ret;
                ret.Params = new List<QueryParam>();
                SetParam(q, ret.Params, qt, "term", v => node.Term = v, null, null, null);
            }
            return ret;
        }

        /// <summary>
        /// <c>NewPrefixNode_WithParams</c>.
        /// </summary>
        internal static QueryNode PrefixWithParams(QueryParseState q, QueryToken qt, bool prefix, bool suffix)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Prefix);
            ret.Prefix = prefix;
            ret.Suffix = suffix;
            q.NumTokens++;
            if (qt.Type == QueryTokenTypeEnum.Term)
            {
                ret.Term = SearchText.Unescape(qt.Text());
            }
            else
            {
                QueryNode node = ret;
                ret.Params = new List<QueryParam>();
                SetParam(q, ret.Params, qt, "term", v => node.Term = v, null, null, null);
            }
            return ret;
        }

        /// <summary>
        /// <c>NewWildcardNode_WithParams</c>.
        /// </summary>
        internal static QueryNode WildcardWithParams(QueryParseState q, QueryToken qt)
        {
            QueryNode ret = New(QueryNodeTypeEnum.WildcardQuery);
            q.NumTokens++;
            if (qt.Type == QueryTokenTypeEnum.Wildcard)
            {
                ret.Term = RawText(qt);
            }
            else
            {
                QueryNode node = ret;
                ret.Params = new List<QueryParam>();
                QueryParam? p = SetParam(q, ret.Params, qt, "term", v => node.Term = v, null, null, null);
                if (p != null) p.Type = QueryParamTypeEnum.Wildcard;
            }
            return ret;
        }

        /// <summary>
        /// <c>NewFuzzyNode_WithParams</c>.
        /// </summary>
        internal static QueryNode FuzzyWithParams(QueryParseState q, QueryToken qt, int maxDist)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Fuzzy);
            q.NumTokens++;
            ret.MaxDistance = maxDist;
            if (qt.Type == QueryTokenTypeEnum.Term || qt.Type == QueryTokenTypeEnum.Numeric || qt.Type == QueryTokenTypeEnum.Size)
            {
                ret.Term = SearchText.Normalize(qt.Text());
            }
            else
            {
                QueryNode node = ret;
                ret.Params = new List<QueryParam>();
                SetParam(q, ret.Params, qt, "term", v => node.Term = v, null, null, null);
            }
            return ret;
        }

        /// <summary>
        /// <c>NewPhraseNode</c>.
        /// </summary>
        internal static QueryNode Phrase(bool exact)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Phrase);
            ret.Exact = exact;
            return ret;
        }

        /// <summary>
        /// <c>NewUnionNode</c>.
        /// </summary>
        internal static QueryNode Union()
        {
            return New(QueryNodeTypeEnum.Union);
        }

        /// <summary>
        /// <c>NewNotNode</c>.
        /// </summary>
        internal static QueryNode Not(QueryNode child)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Not);
            ret.Children.Add(child);
            return ret;
        }

        /// <summary>
        /// <c>NewOptionalNode</c>.
        /// </summary>
        internal static QueryNode Optional(QueryNode child)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Optional);
            ret.Children.Add(child);
            return ret;
        }

        /// <summary>
        /// <c>NewTagNode</c>.
        /// </summary>
        internal static QueryNode Tag(SearchIndexDefinition index, SearchFieldDefinition? field)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Tag);
            SetField(ret, index, field);
            return ret;
        }

        /// <summary>
        /// <c>NewMissingNode</c>.
        /// </summary>
        internal static QueryNode Missing(SearchIndexDefinition index, SearchFieldDefinition? field)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Missing);
            SetField(ret, index, field);
            return ret;
        }

        /// <summary>
        /// A pending numeric filter (<c>NewNumericFilterQueryParam_WithParams</c>); <paramref name="min"/> or
        /// <paramref name="max"/> may be null for an open end.
        /// </summary>
        internal static QueryNode NumericFilterWithParams(QueryParseState q, QueryToken? min, QueryToken? max, bool inclusiveMin, bool inclusiveMax)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Numeric);
            QueryNumericFilter nf = new QueryNumericFilter();
            nf.Min = 0;
            nf.Max = 0;
            nf.MinInclusive = inclusiveMin;
            nf.MaxInclusive = inclusiveMax;
            ret.Numeric = nf;
            ret.Params = new List<QueryParam>();
            if (min != null) SetParam(q, ret.Params, min, "min", null, v => nf.Min = v, null, null);
            else nf.Min = Double.NegativeInfinity;
            if (max != null) SetParam(q, ret.Params, max, "max", null, v => nf.Max = v, null, null);
            else nf.Max = Double.PositiveInfinity;
            return ret;
        }

        /// <summary>
        /// <c>NewNumericNode</c>: attach a pending numeric filter to a field.
        /// </summary>
        internal static QueryNode NumericNode(QueryNode pending, SearchIndexDefinition index, SearchFieldDefinition? field)
        {
            if (pending.Numeric != null)
            {
                pending.Numeric.FieldIndex = field != null ? index.Fields.IndexOf(field) : -1;
                pending.Numeric.FieldName = field != null ? field.Name : String.Empty;
            }
            SetField(pending, index, field);
            return pending;
        }

        /// <summary>
        /// A pending geo filter (<c>NewGeoFilterQueryParam_WithParams</c>).
        /// </summary>
        internal static QueryNode GeoFilterWithParams(QueryParseState q, QueryToken lon, QueryToken lat, QueryToken radius, QueryToken unit)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Geo);
            QueryGeoFilter gf = new QueryGeoFilter();
            gf.Unit = "km";
            ret.Geo = gf;
            ret.Params = new List<QueryParam>();
            SetParam(q, ret.Params, lon, "lon", null, v => gf.Longitude = v, null, null);
            SetParam(q, ret.Params, lat, "lat", null, v => gf.Latitude = v, null, null);
            SetParam(q, ret.Params, radius, "radius", null, v => gf.Radius = v, null, null);
            if (unit.Type == QueryTokenTypeEnum.Term && unit.Buffer.Length > 0)
            {
                gf.Unit = ParseUnitBuffer(unit.Text(), unit.Len);
            }
            else if (unit.Type == QueryTokenTypeEnum.ParamGeoUnit)
            {
                SetParam(q, ret.Params, unit, "unit", v => gf.Unit = ParseUnit(v), null, null, null);
            }
            else
            {
                q.Status.Set(SyntaxPrefix, "Invalid GeoFilter unit");
            }
            return ret;
        }

        /// <summary>
        /// Attach a field to a geo filter (<c>GeoFilter_SetField</c>).
        /// </summary>
        internal static void SetGeoField(QueryNode node, SearchIndexDefinition index, SearchFieldDefinition? field)
        {
            if (node.Geo != null)
            {
                node.Geo.FieldIndex = field != null ? index.Fields.IndexOf(field) : -1;
                node.Geo.FieldName = field != null ? field.Name : String.Empty;
            }
            SetField(node, index, field);
        }

        /// <summary>
        /// <c>NewGeometryNode_FromWkt_WithParams</c>; null for an unknown predicate.
        /// </summary>
        internal static QueryNode? GeometryFromWkt(QueryParseState q, string predicate, QueryToken wkt)
        {
            int type = ParseGeometryPredicate(predicate);
            if (type == 0) return null;
            QueryNode ret = New(QueryNodeTypeEnum.Geometry);
            QueryGeometryFilter g = new QueryGeometryFilter();
            g.Predicate = type;
            g.PredicateName = type == 1 ? "CONTAINS" : type == 2 ? "WITHIN" : type == 3 ? "DISJOINT" : "INTERSECTS";
            ret.Geometry = g;
            ret.Params = new List<QueryParam>();
            SetParam(q, ret.Params, wkt, "wkt", v => g.Wkt = v, null, null, null);
            return ret;
        }

        /// <summary>
        /// <c>NewVectorNode_WithParams</c>.
        /// </summary>
        internal static QueryNode VectorWithParams(QueryParseState q, bool knn, QueryToken value, QueryToken vec)
        {
            QueryNode ret = New(QueryNodeTypeEnum.Vector);
            QueryVectorFilter vq = new QueryVectorFilter();
            vq.Knn = knn;
            ret.Vector = vq;
            ret.YieldsDistance = true;
            ret.Params = new List<QueryParam>();
            QueryParam? vp = SetParam(q, ret.Params, vec, "vector", null, null, null, v => vq.Vector = v);
            if (vp != null) vq.VectorParameter = vp.Name;
            if (knn)
            {
                SetParam(q, ret.Params, value, "k", null, null, v => vq.K = v, null);
                vq.KTokenPosition = value.Pos;
            }
            else
            {
                SetParam(q, ret.Params, value, "radius", null, v => vq.Radius = v, null, null);
            }
            return ret;
        }

        /// <summary>
        /// <c>QueryNode_AddChild</c>: a TAG node keeps only token, phrase, prefix, and wildcard children and marks
        /// their parameters case-sensitive.
        /// </summary>
        internal static void AddChild(QueryNode n, QueryNode? ch)
        {
            if (ch == null) return;
            if (n.Type == QueryNodeTypeEnum.Tag)
            {
                if (ch.Type == QueryNodeTypeEnum.Token || ch.Type == QueryNodeTypeEnum.Phrase
                    || ch.Type == QueryNodeTypeEnum.Prefix || ch.Type == QueryNodeTypeEnum.WildcardQuery)
                {
                    n.Children.Add(ch);
                    if (ch.Params != null)
                    {
                        foreach (QueryParam p in ch.Params) p.Type = QueryParamTypeEnum.TermCase;
                    }
                }
            }
            else
            {
                n.Children.Add(ch);
            }
        }

        /// <summary>
        /// <c>QueryParam_SetParam</c>: a literal sets the value now; a parameter reference is recorded.
        /// </summary>
        /// <returns>The recorded reference, or null for a literal.</returns>
        internal static QueryParam? SetParam(QueryParseState q, List<QueryParam> list, QueryToken source, string target,
            Action<string>? text, Action<double>? number, Action<long>? integer, Action<byte[]>? bytes)
        {
            QueryParamTypeEnum type = QueryParamTypeEnum.None;
            switch (source.Type)
            {
                case QueryTokenTypeEnum.Term:
                    text?.Invoke(SearchText.Normalize(source.Text()));
                    return null;
                case QueryTokenTypeEnum.TermCase:
                    text?.Invoke(source.Text());
                    return null;
                case QueryTokenTypeEnum.Numeric:
                    number?.Invoke(source.NumVal);
                    if (number == null) integer?.Invoke(ToSize(source.NumVal));
                    return null;
                case QueryTokenTypeEnum.Size:
                    integer?.Invoke(ToSize(source.NumVal));
                    if (integer == null) number?.Invoke(source.NumVal);
                    return null;
                case QueryTokenTypeEnum.Wildcard:
                    text?.Invoke(RawText(source));
                    return null;
                case QueryTokenTypeEnum.ParamAny: type = QueryParamTypeEnum.Any; break;
                case QueryTokenTypeEnum.ParamTerm: type = QueryParamTypeEnum.Term; break;
                case QueryTokenTypeEnum.ParamTermCase: type = QueryParamTypeEnum.TermCase; break;
                case QueryTokenTypeEnum.ParamNumeric: type = QueryParamTypeEnum.Numeric; break;
                case QueryTokenTypeEnum.ParamNumericMinRange: type = QueryParamTypeEnum.NumericMinRange; break;
                case QueryTokenTypeEnum.ParamNumericMaxRange: type = QueryParamTypeEnum.NumericMaxRange; break;
                case QueryTokenTypeEnum.ParamGeoUnit: type = QueryParamTypeEnum.GeoUnit; break;
                case QueryTokenTypeEnum.ParamGeoCoord: type = QueryParamTypeEnum.GeoCoord; break;
                case QueryTokenTypeEnum.ParamVec: type = QueryParamTypeEnum.Vec; break;
                case QueryTokenTypeEnum.ParamSize: type = QueryParamTypeEnum.Size; break;
                case QueryTokenTypeEnum.ParamWildcard: type = QueryParamTypeEnum.Wildcard; break;
            }
            QueryParam p = new QueryParam();
            p.Type = type;
            p.Name = source.Text();
            p.Sign = source.Sign;
            p.Target = target;
            p.SetText = text;
            p.SetNumber = number;
            p.SetInteger = integer;
            p.SetBytes = bytes;
            list.Add(p);
            q.NumParams++;
            return p;
        }

        /// <summary>
        /// <c>QueryParam_Resolve</c>.
        /// </summary>
        /// <returns>-1 on error, 0 for nothing, 1 when resolved, 2 when a term resolved to a number.</returns>
        internal static int Resolve(QueryParam param, Dictionary<string, byte[]>? parameters, int dialect, QueryStatus status)
        {
            if (param.Type == QueryParamTypeEnum.None) return 0;
            byte[]? raw = null;
            if (parameters == null || !parameters.TryGetValue(param.Name, out raw) || raw == null)
            {
                status.Set(NoParamPrefix, "Parameter not found", " `" + param.Name + "`");
                return -1;
            }
            string val = Encoding.UTF8.GetString(raw);
            string cval = CString(val);
            switch (param.Type)
            {
                case QueryParamTypeEnum.Any:
                case QueryParamTypeEnum.Term:
                    {
                        double d;
                        int numeric = FastFloat.ParseDouble(cval, out d, param.Sign) ? 1 : 0;
                        param.SetText?.Invoke(SearchText.Normalize(val));
                        return 1 + numeric;
                    }
                case QueryParamTypeEnum.Wildcard:
                case QueryParamTypeEnum.TermCase:
                    param.SetText?.Invoke(val);
                    return 1;
                case QueryParamTypeEnum.Numeric:
                case QueryParamTypeEnum.GeoCoord:
                    {
                        double d;
                        if (!(dialect < 2 || cval.Length > 0) || !FastFloat.ParseDouble(cval, out d, param.Sign))
                        {
                            status.Set(NumericValuePrefix, "Invalid numeric value", " (" + cval + ") for parameter `" + param.Name + "`");
                            return -1;
                        }
                        if (param.SetNumber != null) param.SetNumber(d);
                        else param.SetInteger?.Invoke(ToSize(d));
                        return 1;
                    }
                case QueryParamTypeEnum.Size:
                    {
                        long n;
                        if (!(dialect < 2 || cval.Length > 0) || !FastFloat.ParseInteger(cval, out n) || n < 0)
                        {
                            status.Set(NumericValuePrefix, "Invalid numeric value", " (" + cval + ") for parameter `" + param.Name + "`");
                            return -1;
                        }
                        if (param.SetInteger != null) param.SetInteger(n);
                        else param.SetNumber?.Invoke(n);
                        return 1;
                    }
                case QueryParamTypeEnum.NumericMinRange:
                case QueryParamTypeEnum.NumericMaxRange:
                    {
                        if (!(dialect < 2 || cval.Length > 0)) return 1;
                        double d;
                        bool isMin = param.Type == QueryParamTypeEnum.NumericMinRange;
                        if (ParseDoubleRange(cval, isMin, param.Sign, status, out d))
                        {
                            param.SetNumber?.Invoke(d);
                            return 1;
                        }
                        return -1;
                    }
                case QueryParamTypeEnum.GeoUnit:
                    param.SetText?.Invoke(cval);
                    return 1;
                case QueryParamTypeEnum.Vec:
                    param.SetBytes?.Invoke(raw);
                    return 1;
            }
            return -1;
        }

        /// <summary>
        /// <c>parseDoubleRange</c>.
        /// </summary>
        internal static bool ParseDoubleRange(string s, bool isMin, int sign, QueryStatus status, out double target)
        {
            if (s.StartsWith("(", StringComparison.Ordinal)) s = s.Substring(1);
            string noPlus = s.StartsWith("+", StringComparison.Ordinal) ? s.Substring(1) : s;
            if (isMin && ((sign == 1 && EqIgnoreCase(s, "-inf")) || (sign == -1 && EqIgnoreCase(noPlus, "inf"))))
            {
                target = Double.NegativeInfinity;
                return true;
            }
            if (!isMin && ((sign == 1 && EqIgnoreCase(noPlus, "inf")) || (sign == -1 && EqIgnoreCase(s, "-inf"))))
            {
                target = Double.PositiveInfinity;
                return true;
            }
            int consumed;
            int length;
            bool outOfRange;
            target = FastFloat.ParseCString(s, out consumed, out length, out outOfRange);
            if (consumed != length || Double.IsInfinity(target))
            {
                status.Set(ParseArgsPrefix, isMin ? "Bad lower range" : "Bad upper range", ": " + s);
                return false;
            }
            if (sign == -1) target = -target;
            return true;
        }

        /// <summary>
        /// <c>GeoDistance_Parse</c>: the canonical unit name, or <c>&lt;badunit&gt;</c>.
        /// </summary>
        internal static string ParseUnit(string s)
        {
            string c = CString(s);
            if (EqIgnoreCase(c, "km")) return "km";
            if (EqIgnoreCase(c, "m")) return "m";
            if (EqIgnoreCase(c, "ft")) return "ft";
            if (EqIgnoreCase(c, "mi")) return "mi";
            return "<badunit>";
        }

        /// <summary>
        /// <c>GeoDistance_Parse_Buffer</c>.
        /// </summary>
        internal static string ParseUnitBuffer(string s, int len)
        {
            if (len >= 16) return "<badunit>";
            return ParseUnit(s);
        }

        /// <summary>
        /// Text up to the first NUL (a C string).
        /// </summary>
        internal static string CString(string s)
        {
            int nul = s.IndexOf('\0');
            return nul >= 0 ? s.Substring(0, nul) : s;
        }

        /// <summary>
        /// Case-insensitive ASCII equality (<c>strcasecmp</c>).
        /// </summary>
        internal static bool EqIgnoreCase(string a, string b)
        {
            return String.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// C's <c>%f</c> for error texts.
        /// </summary>
        internal static string F(double d)
        {
            return FastFloat.FormatF(d);
        }

        /// <summary>
        /// Format an integer in invariant culture.
        /// </summary>
        internal static string I(long n)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }

        #endregion

        #region Private-Methods

        private static void SetField(QueryNode node, SearchIndexDefinition index, SearchFieldDefinition? field)
        {
            node.FieldIndex = field != null ? index.Fields.IndexOf(field) : -1;
            node.FieldName = field != null ? field.Name : String.Empty;
        }

        private static string RawText(QueryToken qt)
        {
            if (qt.Len <= 0 || qt.S < 0 || qt.S >= qt.Buffer.Length) return String.Empty;
            int len = Math.Min(qt.Len, qt.Buffer.Length - qt.S);
            return Encoding.UTF8.GetString(qt.Buffer, qt.S, len);
        }

        private static long ToSize(double d)
        {
            if (Double.IsNaN(d)) return 0;
            if (d >= 9.2233720368547758E18) return Int64.MaxValue;
            if (d <= -9.2233720368547758E18) return Int64.MinValue;
            return (long)d;
        }

        private static int ParseGeometryPredicate(string p)
        {
            if (EqIgnoreCase(p, "WITHIN")) return 2;
            if (EqIgnoreCase(p, "CONTAINS")) return 1;
            if (EqIgnoreCase(p, "DISJOINT")) return 3;
            if (EqIgnoreCase(p, "INTERSECTS")) return 4;
            return 0;
        }

        #endregion
    }
}
