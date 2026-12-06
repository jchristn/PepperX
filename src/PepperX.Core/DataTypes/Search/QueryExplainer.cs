namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Search.Query;

    /// <summary>
    /// Prints a <see cref="QueryPlan"/> as <c>FT.EXPLAIN</c> does (<c>QAST_DumpExplain</c>), byte for byte;
    /// <c>FT.EXPLAINCLI</c> is the same text split on new lines.
    /// </summary>
    public static class QueryExplainer
    {
        #region Public-Methods

        /// <summary>
        /// The <c>FT.EXPLAIN</c> text.
        /// </summary>
        /// <param name="plan">Plan.</param>
        /// <param name="index">Index.</param>
        /// <returns>Text (ends with a new line).</returns>
        public static string Explain(QueryPlan plan, SearchIndexDefinition index)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (index == null) throw new ArgumentNullException(nameof(index));
            StringBuilder sb = new StringBuilder();
            Dump(sb, plan, index, plan.Root, 0);
            return sb.ToString();
        }

        /// <summary>
        /// The <c>FT.EXPLAINCLI</c> lines (the text split on new lines, so the last element is empty).
        /// </summary>
        /// <param name="plan">Plan.</param>
        /// <param name="index">Index.</param>
        /// <returns>Lines.</returns>
        public static List<string> ExplainLines(QueryPlan plan, SearchIndexDefinition index)
        {
            return new List<string>(Explain(plan, index).Split('\n'));
        }

        #endregion

        #region Private-Methods

        private static void Pad(StringBuilder sb, int depth)
        {
            sb.Append(' ', depth * 2);
        }

        private static string FieldName(SearchIndexDefinition index, int fieldIndex, string fallback)
        {
            if (fieldIndex >= 0 && fieldIndex < index.Fields.Count) return index.Fields[fieldIndex].Name;
            return fallback;
        }

        private static void Dump(StringBuilder sb, QueryPlan plan, SearchIndexDefinition index, QueryNode qs, int depth)
        {
            Pad(sb, depth);
            if (qs.FieldMask == UInt128.Zero) sb.Append("@NULL:");
            if (qs.FieldMask != UInt128.Zero && qs.FieldMask != QueryNode.AllFields && qs.Type != QueryNodeTypeEnum.Numeric
                && qs.Type != QueryNodeTypeEnum.Geo && qs.Type != QueryNodeTypeEnum.Ids)
            {
                sb.Append('@');
                int n = 0;
                for (int i = 0; i < 128; i++)
                {
                    UInt128 bit = UInt128.One << i;
                    if ((qs.FieldMask & bit) == UInt128.Zero) continue;
                    SearchFieldDefinition? f = index.GetFieldByBit(bit);
                    if (n > 0) sb.Append('|');
                    sb.Append(f != null ? f.Name : "n/a");
                    n++;
                }
                sb.Append(':');
            }

            switch (qs.Type)
            {
                case QueryNodeTypeEnum.Phrase:
                    sb.Append(qs.Exact ? "EXACT" : "INTERSECT").Append(" {\n");
                    foreach (QueryNode c in qs.Children) Dump(sb, plan, index, c, depth + 1);
                    Pad(sb, depth);
                    sb.Append('}');
                    break;
                case QueryNodeTypeEnum.Token:
                    sb.Append(qs.Term.Length > 0 ? qs.Term : "\"\"").Append(qs.Expanded ? "(expanded)" : "");
                    if (qs.Weight != 1) sb.Append(" => {$weight: ").Append(FastFloat.FormatG(qs.Weight)).Append(";}");
                    sb.Append('\n');
                    return;
                case QueryNodeTypeEnum.Prefix:
                    sb.Append(qs.Prefix && qs.Suffix ? "INFIX" : qs.Prefix ? "PREFIX" : "SUFFIX").Append('{');
                    sb.Append(qs.Suffix ? "*" : "").Append(qs.Term).Append(qs.Prefix ? "*" : "").Append('}');
                    break;
                case QueryNodeTypeEnum.Not:
                    sb.Append("NOT{\n");
                    foreach (QueryNode c in qs.Children) Dump(sb, plan, index, c, depth + 1);
                    Pad(sb, depth);
                    sb.Append('}');
                    break;
                case QueryNodeTypeEnum.Optional:
                    sb.Append("OPTIONAL{\n");
                    foreach (QueryNode c in qs.Children) Dump(sb, plan, index, c, depth + 1);
                    Pad(sb, depth);
                    sb.Append('}');
                    break;
                case QueryNodeTypeEnum.Numeric:
                    {
                        QueryNumericFilter f = qs.Numeric ?? new QueryNumericFilter();
                        sb.Append("NUMERIC {").Append(FastFloat.FormatF(f.Min)).Append(' ').Append(f.MinInclusive ? "<=" : "<");
                        sb.Append(" @").Append(FieldName(index, f.FieldIndex, f.FieldName)).Append(' ');
                        sb.Append(f.MaxInclusive ? "<=" : "<").Append(' ').Append(FastFloat.FormatF(f.Max)).Append('}');
                    }
                    break;
                case QueryNodeTypeEnum.Union:
                    sb.Append("UNION {\n");
                    foreach (QueryNode c in qs.Children) Dump(sb, plan, index, c, depth + 1);
                    Pad(sb, depth);
                    sb.Append('}');
                    break;
                case QueryNodeTypeEnum.Tag:
                    sb.Append("TAG:@").Append(FieldName(index, qs.FieldIndex, qs.FieldName)).Append(" {\n");
                    foreach (QueryNode c in qs.Children)
                    {
                        if (c.Type == QueryNodeTypeEnum.Phrase)
                        {
                            Pad(sb, depth + 1);
                            for (int i = 0; i < c.Children.Count; i++)
                            {
                                if (i > 0) sb.Append(' ');
                                string w = c.Children[i].Term;
                                sb.Append(w.Length > 0 ? w : "\"\"");
                            }
                            sb.Append('\n');
                        }
                        else
                        {
                            Dump(sb, plan, index, c, depth + 1);
                        }
                    }
                    Pad(sb, depth);
                    sb.Append('}');
                    break;
                case QueryNodeTypeEnum.Geo:
                    {
                        QueryGeoFilter g = qs.Geo ?? new QueryGeoFilter();
                        sb.Append("GEO ").Append(FieldName(index, g.FieldIndex, g.FieldName)).Append(":{");
                        sb.Append(FastFloat.FormatF(g.Longitude)).Append(',').Append(FastFloat.FormatF(g.Latitude));
                        sb.Append(" --> ").Append(FastFloat.FormatF(g.Radius)).Append(' ').Append(g.Unit).Append('}');
                    }
                    break;
                case QueryNodeTypeEnum.Ids:
                    sb.Append("IDS {");
                    if (qs.Keys != null && plan.DocumentIdLookup != null)
                    {
                        foreach (string key in qs.Keys)
                        {
                            ulong id = plan.DocumentIdLookup(key);
                            if (id != 0) sb.Append(id.ToString(CultureInfo.InvariantCulture)).Append(',');
                        }
                    }
                    sb.Append('}');
                    break;
                case QueryNodeTypeEnum.Vector:
                    DumpVector(sb, plan, index, qs, depth);
                    break;
                case QueryNodeTypeEnum.Wildcard:
                    sb.Append("<WILDCARD>");
                    break;
                case QueryNodeTypeEnum.Fuzzy:
                    sb.Append("FUZZY{").Append(qs.Term).Append('}');
                    break;
                case QueryNodeTypeEnum.WildcardQuery:
                    sb.Append("WILDCARD{").Append(qs.Term).Append('}');
                    break;
                case QueryNodeTypeEnum.Null:
                    sb.Append("<empty>");
                    break;
                case QueryNodeTypeEnum.Geometry:
                    {
                        QueryGeometryFilter g = qs.Geometry ?? new QueryGeometryFilter();
                        sb.Append("GEOSHAPE{").Append(g.Predicate.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(g.Wkt).Append('}');
                    }
                    break;
                case QueryNodeTypeEnum.Missing:
                    sb.Append("ISMISSING{").Append(FieldName(index, qs.FieldIndex, qs.FieldName)).Append('}');
                    break;
            }

            if (qs.Weight != 1 || qs.MaxSlop != -1 || qs.InOrder)
            {
                sb.Append(" => {");
                if (qs.Weight != 1) sb.Append(" $weight: ").Append(FastFloat.FormatG(qs.Weight)).Append(';');
                if (qs.MaxSlop != -1) sb.Append(" $slop: ").Append(qs.MaxSlop.ToString(CultureInfo.InvariantCulture)).Append(';');
                if (qs.InOrder || qs.MaxSlop != -1) sb.Append(" $inorder: ").Append(qs.InOrder ? "true" : "false").Append(';');
                sb.Append(" }");
            }
            sb.Append('\n');
        }

        private static void DumpVector(StringBuilder sb, QueryPlan plan, SearchIndexDefinition index, QueryNode qs, int depth)
        {
            QueryVectorFilter vq = qs.Vector ?? new QueryVectorFilter();
            sb.Append("VECTOR {");
            if (qs.Children.Count > 0)
            {
                sb.Append('\n');
                foreach (QueryNode c in qs.Children) Dump(sb, plan, index, c, depth + 1);
                Pad(sb, depth);
                sb.Append("} => {");
            }
            string? vecParam = null;
            if (qs.Params != null)
            {
                foreach (QueryParam p in qs.Params)
                {
                    if (p.Type != QueryParamTypeEnum.None && p.Target == "vector")
                    {
                        vecParam = p.Name;
                        break;
                    }
                }
            }
            if (vq.Knn)
            {
                sb.Append("K=").Append(((ulong)vq.K).ToString(CultureInfo.InvariantCulture)).Append(" nearest vectors to ");
                if (vecParam != null) sb.Append("`$").Append(vecParam).Append("` ");
            }
            else
            {
                sb.Append("Vectors that are within ").Append(FastFloat.FormatG(vq.Radius)).Append(" distance radius from");
                if (vecParam != null) sb.Append(" `$").Append(vecParam).Append("` ");
            }
            sb.Append("in vector index associated with field @").Append(FieldName(index, vq.FieldIndex, vq.FieldName));
            foreach (KeyValuePair<string, string> a in vq.Attributes)
            {
                sb.Append(", ").Append(a.Key).Append(" = ").Append(a.Value);
            }
            if (vq.ScoreField != null) sb.Append(", yields distance as `").Append(vq.ScoreField).Append('`');
            sb.Append('}');
        }

        #endregion
    }
}
