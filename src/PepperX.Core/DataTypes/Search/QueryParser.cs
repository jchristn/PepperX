namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.DataTypes.Search.Query;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses a query string into a <see cref="QueryPlan"/> the way RediSearch 8.12.1 does (<c>AREQ_ApplyContext</c>):
    /// the dialect's scanner and grammar (dialect 1 uses the v1 grammar, dialects 2 to 4 the v2 grammar), parameter
    /// resolution, the legacy <c>FILTER</c>, <c>GEOFILTER</c>, and <c>INKEYS</c> filters, validation, and expansion
    /// (synonyms, phonetics, stemming) unless <c>VERBATIM</c>. Errors are thrown as <see cref="CommandException"/>
    /// with Redis's exact text.
    /// </summary>
    public static class QueryParser
    {
        #region Public-Methods

        /// <summary>
        /// Parse a query.
        /// </summary>
        /// <param name="query">Query string.</param>
        /// <param name="index">Index.</param>
        /// <param name="options">Options.</param>
        /// <param name="context">Context (default dialect, synonyms, document ids), or null.</param>
        /// <returns>Plan.</returns>
        /// <exception cref="CommandException">The query is invalid.</exception>
        public static QueryPlan Parse(string query, SearchIndexDefinition index, SearchQueryOptions options, QueryParseContext? context = null)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            return Parse(Encoding.UTF8.GetBytes(query), index, options, context);
        }

        /// <summary>
        /// Parse a query given as bytes.
        /// </summary>
        /// <param name="query">Query bytes.</param>
        /// <param name="index">Index.</param>
        /// <param name="options">Options.</param>
        /// <param name="context">Context, or null.</param>
        /// <returns>Plan.</returns>
        /// <exception cref="CommandException">The query is invalid.</exception>
        public static QueryPlan Parse(byte[] query, SearchIndexDefinition index, SearchQueryOptions options, QueryParseContext? context = null)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            if (index == null) throw new ArgumentNullException(nameof(index));
            if (options == null) throw new ArgumentNullException(nameof(options));

            int dialect = options.Dialect ?? (context != null ? context.DefaultDialect : 1);
            SearchLanguageEnum language = options.Language ?? index.Language;

            QueryParseState q = new QueryParseState();
            q.Index = index;
            q.Options = options;
            q.Dialect = dialect;
            q.StopWords = options.NoStopWords ? null : StopWords.For(index.StopWords);
            q.HasPhonetic = index.HasPhonetic();
            q.Synonyms = context?.Synonyms;

            // Dialect 1 parses a private C-string copy (cut at a NUL); both keep a trailing NUL.
            byte[] raw = new byte[query.Length + 1];
            if (dialect < 2)
            {
                for (int i = 0; i < query.Length && query[i] != 0; i++) raw[i] = query[i];
            }
            else
            {
                Buffer.BlockCopy(query, 0, raw, 0, query.Length);
            }
            q.Raw = raw;

            LemonParser parser = dialect >= 2 ? new QueryGrammarV2(q) : new QueryGrammarV1(q);
            QueryLexer lexer = new QueryLexer(q, parser, dialect >= 2);
            lexer.Run();
            q.Status.ThrowIfError();

            QueryNode root = q.Root ?? new QueryNode(QueryNodeTypeEnum.Null);

            if (q.NumParams > 0) EvalParams(root, options.Parameters, dialect, q.Status);
            q.Status.ThrowIfError();

            root = ApplyGlobalFilters(q, root, options, dialect);
            q.Status.ThrowIfError();

            CheckIsValid(q, root);
            q.Status.ThrowIfError();

            if (!options.Verbatim)
            {
                QueryExpander expander = new QueryExpander(q, language, options.Expander);
                root = expander.Expand(root);
                q.Status.ThrowIfError();
            }

            // Evaluation (iterator building, which FT.EXPLAIN also runs) validates geo filters.
            ValidateGeo(root, q.Status);
            q.Status.ThrowIfError();

            // Evaluation also unescapes and case-folds the values of tag nodes whose field has a tag index.
            FoldTags(root, index, context);

            QueryPlan plan = new QueryPlan();
            plan.Root = root;
            plan.Query = Encoding.UTF8.GetString(query);
            plan.Dialect = dialect;
            plan.Language = language;
            plan.TokenCount = q.NumTokens;
            plan.DocumentIdLookup = context?.DocumentIdLookup;
            if (options.InFields != null)
            {
                UInt128 mask = UInt128.Zero;
                foreach (string name in options.InFields)
                {
                    SearchFieldDefinition? fs = index.GetField(name);
                    if (fs != null && !fs.NoIndex) mask |= fs.TextFieldBit();
                }
                plan.FieldMask = mask;
            }
            return plan;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// RediSearch's tag evaluation (<c>tag_strtolower</c>, run in place while building the tag iterator, so
        /// <c>FT.EXPLAIN</c> prints the result): when the field has a tag index, each value under a tag node loses the
        /// backslashes that escape punctuation or white space and is lower-cased unless the field is
        /// <c>CASESENSITIVE</c>. Tag values are never tokenized, so <c>@c:{cold\-chain}</c> looks up the tag
        /// <c>cold-chain</c>. A field without a tag index matches nothing, and its values stay as parsed.
        /// </summary>
        private static void FoldTags(QueryNode n, SearchIndexDefinition index, QueryParseContext? context)
        {
            if (n.Type == QueryNodeTypeEnum.Tag)
            {
                if (n.FieldIndex < 0 || n.FieldIndex >= index.Fields.Count) return;
                if (context != null && context.TagIndexExists != null && !context.TagIndexExists(n.FieldIndex)) return;
                bool caseSensitive = index.Fields[n.FieldIndex].CaseSensitive;
                foreach (QueryNode child in n.Children)
                {
                    if (child.Type == QueryNodeTypeEnum.Phrase)
                    {
                        foreach (QueryNode word in child.Children) word.Term = FoldTag(word.Term, caseSensitive);
                    }
                    else
                    {
                        child.Term = FoldTag(child.Term, caseSensitive);
                    }
                }
                return;
            }
            foreach (QueryNode child in n.Children) FoldTags(child, index, context);
        }

        private static string FoldTag(string value, bool caseSensitive)
        {
            string unescaped = SearchText.Unescape(value);
            return caseSensitive ? unescaped : SearchText.ToLower(unescaped);
        }

        private static void EvalParams(QueryNode n, Dictionary<string, byte[]>? parameters, int dialect, QueryStatus status)
        {
            bool withChildren = true;
            bool ok = true;
            if (n.Type == QueryNodeTypeEnum.Null || n.Type == QueryNodeTypeEnum.Missing)
            {
                withChildren = false;
            }
            else if (n.Type != QueryNodeTypeEnum.Union && n.Params != null)
            {
                foreach (QueryParam p in n.Params)
                {
                    int res = QueryNodes.Resolve(p, parameters, dialect, status);
                    if (res < 0)
                    {
                        ok = false;
                        break;
                    }
                    if (res == 2 && n.Type != QueryNodeTypeEnum.Vector) n.Verbatim = true;
                }
            }
            if (ok && n.Type == QueryNodeTypeEnum.Vector && n.Vector != null)
            {
                QueryVectorFilter vq = n.Vector;
                for (int i = 0; i < vq.Attributes.Count && ok; i++)
                {
                    if (i >= vq.AttributeNeedsResolve.Count || !vq.AttributeNeedsResolve[i]) continue;
                    string name = vq.Attributes[i].Value;
                    byte[]? val = null;
                    if (parameters == null || !parameters.TryGetValue(name, out val) || val == null)
                    {
                        status.Set(QueryNodes.NoParamPrefix, "Parameter not found", " `" + name + "`");
                        ok = false;
                        break;
                    }
                    vq.Attributes[i] = new KeyValuePair<string, string>(vq.Attributes[i].Key, QueryNodes.CString(Encoding.UTF8.GetString(val)));
                }
            }
            if (withChildren && ok)
            {
                foreach (QueryNode child in n.Children)
                {
                    EvalParams(child, parameters, dialect, status);
                    if (!status.Ok) break;
                }
            }
        }

        private static void ValidateGeo(QueryNode n, QueryStatus status)
        {
            if (!status.Ok) return;
            if (n.Type == QueryNodeTypeEnum.Geo && n.Geo != null)
            {
                QueryGeoFilter gf = n.Geo;
                if (gf.Unit == "<badunit>") status.Set(QueryNodes.SyntaxPrefix, "Invalid GeoFilter unit");
                else if (gf.Latitude > 90 || gf.Latitude < -90 || gf.Longitude > 180 || gf.Longitude < -180) status.Set(QueryNodes.SyntaxPrefix, "Invalid GeoFilter lat/lon");
                else if (gf.Radius <= 0) status.Set(QueryNodes.SyntaxPrefix, "Invalid GeoFilter radius");
                return;
            }
            foreach (QueryNode child in n.Children) ValidateGeo(child, status);
        }

        private static QueryNode SetFilterNode(QueryParseState q, QueryNode root, QueryNode filter)
        {
            if (root.Type == QueryNodeTypeEnum.Phrase)
            {
                root.Children.Insert(0, filter);
                q.NumTokens++;
                return root;
            }
            if (root.Type == QueryNodeTypeEnum.Vector && root.Vector != null && root.Vector.Knn)
            {
                if (root.Children.Count == 0)
                {
                    root.Children.Add(filter);
                }
                else
                {
                    QueryNode nr = QueryNodes.Phrase(false);
                    nr.Children.Add(filter);
                    nr.Children.Add(root.Children[0]);
                    root.Children[0] = nr;
                }
                return root;
            }
            QueryNode p = QueryNodes.Phrase(false);
            p.Children.Add(filter);
            p.Children.Add(root);
            q.NumTokens++;
            return p;
        }

        private static QueryNode ApplyGlobalFilters(QueryParseState q, QueryNode root, SearchQueryOptions opts, int dialect)
        {
            SearchIndexDefinition index = q.Index;
            foreach (QueryNumericFilter filter in opts.NumericFilters)
            {
                SearchFieldDefinition? fs = index.GetField(filter.FieldName);
                filter.FieldIndex = fs != null ? index.Fields.IndexOf(fs) : -1;
                if (fs == null || fs.Type != SearchFieldTypeEnum.Numeric)
                {
                    if (dialect != 1)
                    {
                        if (fs != null) q.Status.Set(QueryNodes.InvalPrefix, "Field is not a numeric field", ", field: " + filter.FieldName);
                        else q.Status.Set(QueryNodes.InvalPrefix, "Unknown Field", " '" + filter.FieldName + "'");
                        return root;
                    }
                    root = SetFilterNode(q, root, new QueryNode(QueryNodeTypeEnum.Null));
                    continue;
                }
                QueryNode n = new QueryNode(QueryNodeTypeEnum.Numeric);
                n.Numeric = filter;
                n.FieldIndex = filter.FieldIndex;
                n.FieldName = fs.Name;
                root = SetFilterNode(q, root, n);
            }
            foreach (QueryGeoFilter gf in opts.GeoFilters)
            {
                SearchFieldDefinition? fs = index.GetField(gf.FieldName);
                gf.FieldIndex = fs != null ? index.Fields.IndexOf(fs) : -1;
                if (fs == null || fs.Type != SearchFieldTypeEnum.Geo)
                {
                    if (dialect != 1)
                    {
                        q.Status.Set(QueryNodes.InvalPrefix, fs != null ? "Field is not a geo field" : "Unknown Field", ", field: " + gf.FieldName);
                        return root;
                    }
                    root = SetFilterNode(q, root, new QueryNode(QueryNodeTypeEnum.Null));
                    continue;
                }
                QueryNode n = new QueryNode(QueryNodeTypeEnum.Geo);
                n.Geo = gf;
                n.FieldIndex = gf.FieldIndex;
                n.FieldName = fs.Name;
                root = SetFilterNode(q, root, n);
            }
            if (opts.InKeys != null)
            {
                QueryNode n = new QueryNode(QueryNodeTypeEnum.Ids);
                n.Keys = new List<string>(opts.InKeys);
                root = SetFilterNode(q, root, n);
            }
            return root;
        }

        private static void CheckIsValid(QueryParseState q, QueryNode root)
        {
            bool hasNonEmpty = false;
            foreach (SearchFieldDefinition f in q.Index.Fields)
            {
                if ((f.Type == SearchFieldTypeEnum.Text || f.Type == SearchFieldTypeEnum.Tag) && !f.IndexEmpty) hasNonEmpty = true;
            }
            if (!hasNonEmpty) return;
            ValidationFlags flags = new ValidationFlags();
            CheckNode(q, root, flags);
        }

        private static bool CheckNode(QueryParseState q, QueryNode n, ValidationFlags flags)
        {
            bool withChildren = true;
            bool ok = true;
            switch (n.Type)
            {
                case QueryNodeTypeEnum.Null:
                case QueryNodeTypeEnum.Missing:
                    withChildren = false;
                    break;
                case QueryNodeTypeEnum.Tag:
                    flags.IsTag = true;
                    if (n.FieldIndex >= 0 && n.FieldIndex < q.Index.Fields.Count && q.Index.Fields[n.FieldIndex].IndexEmpty) flags.IndexesEmpty = true;
                    break;
                case QueryNodeTypeEnum.Token:
                    if (n.Term.Length == 0 && !DoesIndexEmpty(q, n, flags))
                    {
                        q.Status.Set(QueryNodes.SyntaxPrefix, "Use `INDEXEMPTY` in field creation in order to index and query for empty strings");
                    }
                    break;
                case QueryNodeTypeEnum.Numeric:
                    if (n.Numeric != null && n.Numeric.Min > n.Numeric.Max)
                    {
                        string name = n.FieldIndex >= 0 && n.FieldIndex < q.Index.Fields.Count ? q.Index.Fields[n.FieldIndex].Name : n.Numeric.FieldName;
                        q.Status.Set(QueryNodes.SyntaxPrefix, "Invalid numeric range (min > max)",
                            ": @" + name + ":[" + FastFloat.FormatF(n.Numeric.Min) + " " + FastFloat.FormatF(n.Numeric.Max) + "]");
                        ok = false;
                    }
                    break;
            }
            if (withChildren && ok)
            {
                foreach (QueryNode child in n.Children)
                {
                    if (!CheckNode(q, child, flags)) return false;
                }
            }
            return ok;
        }

        private static bool DoesIndexEmpty(QueryParseState q, QueryNode n, ValidationFlags flags)
        {
            if (flags.IsTag) return flags.IndexesEmpty;
            if (n.FieldMask == QueryNode.AllFields) return true;
            bool any = false;
            foreach (SearchFieldDefinition fs in q.Index.Fields)
            {
                if ((fs.Type & SearchFieldTypeEnum.Text) == 0 || (fs.TextFieldBit() & n.FieldMask) == UInt128.Zero) continue;
                any = true;
                if (fs.IndexEmpty) return true;
            }
            return !any;
        }

        #endregion

        #region Nested-Types

        private sealed class ValidationFlags
        {
            internal bool IsTag = false;
            internal bool IndexesEmpty = false;
        }

        #endregion
    }
}
