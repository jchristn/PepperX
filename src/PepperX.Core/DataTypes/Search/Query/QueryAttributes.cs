namespace PepperX.Core.DataTypes.Search.Query
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// <c>QueryNode_ApplyAttributes</c>: <c>$slop</c>, <c>$inorder</c>, <c>$weight</c>, <c>$phonetic</c>,
    /// <c>$yield_distance_as</c>, and the vector attributes, with Redis's errors.
    /// </summary>
    internal static class QueryAttributes
    {
        #region Internal-Methods

        /// <summary>
        /// Apply attributes in order, stopping at the first failure.
        /// </summary>
        /// <param name="qn">Node.</param>
        /// <param name="attrs">Attributes.</param>
        /// <param name="status">Status.</param>
        /// <returns>True when all applied.</returns>
        internal static bool Apply(QueryNode qn, List<QueryAttribute> attrs, QueryStatus status)
        {
            foreach (QueryAttribute a in attrs)
            {
                if (!ApplyOne(qn, a, status)) return false;
            }
            return true;
        }

        #endregion

        #region Private-Methods

        private static string Prefix(string s, int len)
        {
            byte[] b = Encoding.UTF8.GetBytes(s);
            if (len < 0 || len >= b.Length) return s;
            return Encoding.UTF8.GetString(b, 0, len);
        }

        private static void InvalidValue(QueryAttribute attr, QueryStatus status)
        {
            status.Set(QueryNodes.SyntaxPrefix, "Invalid value", " (" + Prefix(attr.Value, attr.ValueLen) + ") for `" + attr.Name + "`");
        }

        private static bool ApplyOne(QueryNode qn, QueryAttribute attr, QueryStatus status)
        {
            bool res = false;
            if (attr.ValueLen == 0)
            {
                InvalidValue(attr, status);
                return false;
            }
            if (QueryNodes.EqIgnoreCase(attr.Name, "slop"))
            {
                long n;
                if (!FastFloat.ParseInteger(attr.Value, out n) || n < -1)
                {
                    InvalidValue(attr, status);
                    return false;
                }
                qn.MaxSlop = (int)n;
                res = true;
            }
            else if (QueryNodes.EqIgnoreCase(attr.Name, "inorder"))
            {
                bool b;
                if (!FastFloat.ParseBoolean(attr.Value, out b))
                {
                    InvalidValue(attr, status);
                    return false;
                }
                qn.InOrder = b;
                qn.InOrderOverridden = true;
                res = true;
            }
            else if (QueryNodes.EqIgnoreCase(attr.Name, "weight"))
            {
                double d;
                if (!FastFloat.ParseDouble(attr.Value, out d, 1) || d < 0)
                {
                    InvalidValue(attr, status);
                    return false;
                }
                qn.Weight = d;
                qn.ExplicitWeight = true;
                res = true;
            }
            else if (QueryNodes.EqIgnoreCase(attr.Name, "phonetic"))
            {
                bool b;
                if (!FastFloat.ParseBoolean(attr.Value, out b))
                {
                    InvalidValue(attr, status);
                    return false;
                }
                qn.Phonetic = b ? QueryPhoneticEnum.Enabled : QueryPhoneticEnum.Disabled;
                res = true;
            }
            else if (QueryNodes.EqIgnoreCase(attr.Name, "yield_distance_as") && qn.YieldsDistance)
            {
                qn.DistanceField = attr.Value;
                res = true;
            }
            else if (qn.Type == QueryNodeTypeEnum.Vector && qn.Vector != null)
            {
                res = ApplyVector(qn.Vector, attr, status);
            }
            if (!res)
            {
                status.Set(QueryNodes.NoOptionPrefix, "Invalid attribute", " " + attr.Name);
            }
            return res;
        }

        private static bool ApplyVector(QueryVectorFilter vq, QueryAttribute attr, QueryStatus status)
        {
            if (QueryNodes.EqIgnoreCase(attr.Name, "shard_k_ratio"))
            {
                double ratio;
                if (!FastFloat.ParseDouble(attr.Value, out ratio, 1))
                {
                    status.Set(QueryNodes.InvalPrefix, "Invalid shard k ratio value", " '" + attr.Value + "'");
                    return false;
                }
                if (ratio <= 0.0 || ratio > 1.0)
                {
                    status.Set(QueryNodes.InvalPrefix, "Invalid shard k ratio value: Shard k ratio must be greater than 0 and at most 1 (got " + FastFloat.FormatG(ratio) + ")");
                    return false;
                }
                return true;
            }
            if (QueryNodes.EqIgnoreCase(attr.Name, "EF_RUNTIME") || QueryNodes.EqIgnoreCase(attr.Name, "EPSILON")
                || QueryNodes.EqIgnoreCase(attr.Name, "HYBRID_POLICY") || QueryNodes.EqIgnoreCase(attr.Name, "BATCH_SIZE")
                || QueryNodes.EqIgnoreCase(attr.Name, "RERANK"))
            {
                vq.Attributes.Add(new KeyValuePair<string, string>(attr.Name, attr.Value));
                vq.AttributeNeedsResolve.Add(false);
                return true;
            }
            return false;
        }

        #endregion
    }
}
