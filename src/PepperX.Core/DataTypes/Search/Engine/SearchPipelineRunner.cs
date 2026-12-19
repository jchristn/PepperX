namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Search.Aggregate;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using AggValue = PepperX.Core.DataTypes.Search.Aggregate.SearchValue;
    using AggReducer = PepperX.Core.DataTypes.Search.Aggregate.SearchReducer;

    /// <summary>
    /// Runs an <c>FT.AGGREGATE</c> pipeline (<see cref="SearchQueryRequestBase.Steps"/>) over query matches the way
    /// RediSearch's result processors do: properties form one ordered lookup (emitted in that order), sortable
    /// attributes and <c>GROUPBY</c>/<c>SORTBY</c>/reducer properties load implicitly, an <c>APPLY</c> or
    /// <c>FILTER</c> on a property that is neither loaded nor sortable fails, and <c>total_results</c> counts what the
    /// last blocking step saw (a plain <c>LIMIT</c> stops the scan early).
    /// </summary>
    internal sealed class SearchPipelineRunner
    {
        #region Internal-Members

        // Hash values up to this many bytes are decoded once per distinct value during an implicit load, up to this
        // many distinct values a step (PF7).
        private const int _DecodedValueChars = 128;
        private const int _DecodedValueLimit = 4096;

        /// <summary>Rows kept by a <c>SORTBY</c> without <c>MAX</c> or <c>LIMIT</c>.</summary>
        internal long DefaultSortMax { get; set; } = 10;

        /// <summary>The result count Redis reports.</summary>
        internal long Total { get; private set; } = 0;

        /// <summary>Lookup names in emission order.</summary>
        internal List<string> Names { get; private set; } = new List<string>();

        #endregion

        #region Private-Members

        private readonly SearchIndexDefinition _Definition;
        private readonly Dictionary<string, SearchLoadedDocument> _Documents;
        private readonly Dictionary<long, SearchQueryHit> _Hits;
        private readonly int _Dialect;
        private bool _Grouped = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create a runner.
        /// </summary>
        /// <param name="definition">Index definition.</param>
        /// <param name="hits">Matches by document id.</param>
        /// <param name="documents">Loaded documents by key (may be filled lazily by the caller before <see cref="Run"/>).</param>
        /// <param name="dialect">Query dialect.</param>
        internal SearchPipelineRunner(SearchIndexDefinition definition, Dictionary<long, SearchQueryHit> hits, Dictionary<string, SearchLoadedDocument> documents, int dialect)
        {
            _Definition = definition;
            _Hits = hits;
            _Documents = documents;
            _Dialect = dialect;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether a pipeline needs document values (any load, implicit load of a non-sortable property, or
        /// <c>LOAD *</c>).
        /// </summary>
        /// <param name="steps">Steps.</param>
        /// <returns>True when documents must be loaded.</returns>
        internal static bool NeedsDocuments(List<SearchPipelineStep> steps)
        {
            foreach (SearchPipelineStep s in steps)
            {
                if (s.Type == SearchPipelineStepTypeEnum.GroupBy) return true;
                if (s.Type == SearchPipelineStepTypeEnum.Load) return true;
                if (s.Type == SearchPipelineStepTypeEnum.Arrange && s.SortKeys.Count > 0) return true;
                if (s.Type == SearchPipelineStepTypeEnum.Apply || s.Type == SearchPipelineStepTypeEnum.Filter) return true;
            }
            return false;
        }

        /// <summary>
        /// The hash fields a pipeline can read from documents, as stored field names: what <c>LOAD</c> names, and
        /// the properties of <c>GROUPBY</c>, reducers, and <c>SORTBY</c> that load implicitly. A SORTABLE schema
        /// field is left out unless <c>LOAD</c> names it, because those steps read it from the index (as Redis reads
        /// its sorting vector); <c>APPLY</c> and <c>FILTER</c> read only pipeline and SORTABLE properties, so they
        /// add nothing. Null when the pipeline needs whole documents (<c>LOAD *</c> or a JSON index); an empty set
        /// when it needs none.
        /// </summary>
        /// <param name="definition">Index definition.</param>
        /// <param name="steps">Steps.</param>
        /// <returns>Field names, or null for all.</returns>
        internal static HashSet<string>? DocumentFields(SearchIndexDefinition definition, List<SearchPipelineStep> steps)
        {
            if (definition.Target != SearchIndexTargetEnum.Hash) return null;
            HashSet<string> fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (SearchPipelineStep s in steps)
            {
                switch (s.Type)
                {
                    case SearchPipelineStepTypeEnum.Load:
                        if (s.LoadAll) return null;
                        foreach (SearchLoadField lf in s.LoadFields) AddDocumentField(definition, fields, lf.Path, false);
                        break;
                    case SearchPipelineStepTypeEnum.GroupBy:
                        foreach (string p in s.GroupProperties) AddDocumentField(definition, fields, p, true);
                        foreach (PepperX.Core.DataTypes.Search.SearchReducer rd in s.Reducers)
                        {
                            foreach (string a in rd.Arguments) AddDocumentField(definition, fields, a, true);
                        }
                        break;
                    case SearchPipelineStepTypeEnum.Apply:
                    case SearchPipelineStepTypeEnum.Filter:
                        break;
                    default:
                        foreach (SearchSortKey k in s.SortKeys) AddDocumentField(definition, fields, k.Name, true);
                        break;
                }
            }
            return fields;
        }

        private static void AddDocumentField(SearchIndexDefinition definition, HashSet<string> fields, string property, bool sortableFromIndex)
        {
            string name = Strip(property);
            if (name.Length == 0 || name == "__key" || name == "__score") return;
            SearchFieldDefinition? field = definition.GetField(name);
            if (field != null && field.Sortable && sortableFromIndex) return;
            fields.Add(field != null ? field.Path : name);
        }

        /// <summary>
        /// Run the pipeline.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="ordered">Matches in document id order.</param>
        /// <returns>Rows.</returns>
        internal List<AggregateRow> Run(SearchQueryRequestBase request, List<SearchQueryHit> ordered)
        {
            List<AggregateRow> rows = new List<AggregateRow>(ordered.Count);
            foreach (SearchQueryHit h in ordered)
            {
                AggregateRow row = new AggregateRow { DocId = h.DocId, Key = h.Key, Score = h.Score };
                foreach (KeyValuePair<string, double> yv in h.Yields)
                {
                    if (!Names.Contains(yv.Key)) Names.Add(yv.Key);
                    row.Set(yv.Key, yv.Value);
                }
                rows.Add(row);
            }
            Total = rows.Count;
            bool blocked = false;
            if (request.AddScores)
            {
                Names.Add("__score");
                foreach (AggregateRow r in rows) r.Set("__score", r.Score);
            }
            try
            {
                foreach (SearchPipelineStep step in request.Steps)
                {
                    switch (step.Type)
                    {
                        case SearchPipelineStepTypeEnum.Load:
                            RunLoad(step, rows);
                            break;
                        case SearchPipelineStepTypeEnum.GroupBy:
                            rows = RunGroup(step, rows);
                            Total = rows.Count;
                            blocked = true;
                            break;
                        case SearchPipelineStepTypeEnum.Apply:
                            {
                                ApplyExpression e = ApplyExpression.Parse(step.Expression);
                                foreach (string p in e.Properties) Ensure(p, _UseExpression, rows);
                                string alias = step.Alias ?? step.Expression;
                                foreach (AggregateRow r in rows)
                                {
                                    long held = CommandBudget.Held;
                                    AggValue made = e.Evaluate(r);
                                    // What the expression made on the way is gone.
                                    CommandBudget.ReleaseTo(held);
                                    CommandBudget.Hold(_ValueSize + 2L * (made.Text?.Length ?? 0) + ItemsSize(made));
                                    r.Set(alias, made);
                                }
                                AddName(alias);
                                break;
                            }
                        case SearchPipelineStepTypeEnum.Filter:
                            {
                                ApplyExpression e = ApplyExpression.Parse(step.Expression);
                                foreach (string p in e.Properties) Ensure(p, _UseExpression, rows);
                                List<AggregateRow> kept = new List<AggregateRow>();
                                foreach (AggregateRow r in rows)
                                {
                                    long held = CommandBudget.Held;
                                    if (e.Evaluate(r).BoolTest()) kept.Add(r);
                                    CommandBudget.ReleaseTo(held);
                                }
                                Total -= rows.Count - kept.Count;
                                rows = kept;
                                break;
                            }
                        default:
                            rows = RunArrange(step, rows, ref blocked);
                            break;
                    }
                }
            }
            catch (SearchExpressionException e)
            {
                throw new CommandException(e.Message);
            }
            return rows;
        }

        /// <summary>
        /// A row's fields in lookup order.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <returns>Fields.</returns>
        internal List<SearchResultField> Fields(AggregateRow row)
        {
            List<SearchResultField> fields = new List<SearchResultField>();
            foreach (string name in Names)
            {
                AggValue? v = row.Get(name);
                if (v == null) continue;
                CommandBudget.Hold(_ValueSize + name.Length);
                fields.Add(new SearchResultField { Name = Encoding.UTF8.GetBytes(name), Value = SearchValues.FromAggregate(v) });
            }
            return fields;
        }

        #endregion

        #region Private-Methods

        // A value and its place in the row, and a group with its row and collections.
        private const long _ValueSize = 96;
        private const long _GroupSize = 320;
        private const int _UseExpression = 0;
        private const int _UseGroup = 1;
        // MAX_AGGREGATE_GROUPS of Redis 8.12.1, for the groups of a step and for those of one row.
        private const int _MaxGroups = 1000000;
        private const int _UseReducer = 2;
        private const int _UseSort = 3;

        private static long ItemsSize(AggValue value)
        {
            if (value.Items == null) return 0;
            long size = 0;
            foreach (AggValue i in value.Items) size += _ValueSize + 8 + 2L * (i.Text?.Length ?? 0);
            return size;
        }

        private void AddName(string name)
        {
            if (!Names.Contains(name)) Names.Add(name);
        }

        private static string Strip(string name)
        {
            return name.StartsWith("@", StringComparison.Ordinal) ? name.Substring(1) : name;
        }

        /// <summary>
        /// Make a property available to a step, loading it implicitly where Redis does, or fail with Redis's error for
        /// that kind of step: GROUPBY needs a pipeline or schema property ("No such property"); reducers load schema
        /// properties ("Property not loaded nor in pipeline"); SORTBY loads schema properties ("not loaded nor in
        /// schema"); APPLY and FILTER see only the pipeline and SORTABLE properties.
        /// </summary>
        private void Ensure(string name, int use, List<AggregateRow> rows)
        {
            if (Names.Contains(name)) return;
            bool implicitLoad = use != _UseExpression;
            SearchFieldDefinition? schema = _Definition.GetField(name);
            if (use == _UseGroup && (_Grouped || (schema == null && name != "__key" && name != "__score")))
            {
                throw new CommandException("SEARCH_PROP_NOT_FOUND No such property `" + name + "`");
            }
            if (use == _UseReducer && (_Grouped || (schema == null && name != "__key" && name != "__score")))
            {
                throw new CommandException("SEARCH_PROP_NOT_FOUND Property not loaded nor in pipeline: `" + name + "`");
            }
            if (_Grouped && use == _UseSort) throw new CommandException("SEARCH_PROP_NOT_FOUND Property `" + name + "` not loaded nor in schema");
            if (_Grouped) throw new CommandException("SEARCH_PROP_NOT_FOUND Property not loaded nor in pipeline: `" + name + "`");
            if (name == "__key")
            {
                foreach (AggregateRow r in rows) if (r.Key != null) r.Set("__key", r.Key);
                AddName(name);
                return;
            }
            if (name == "__score")
            {
                foreach (AggregateRow r in rows) r.Set("__score", r.Score);
                AddName(name);
                return;
            }
            SearchFieldDefinition? field = _Definition.GetField(name);
            if (field != null && field.Sortable)
            {
                foreach (AggregateRow r in rows)
                {
                    AggValue? v = SortableValue(r, field);
                    if (v != null) r.Set(name, v);
                }
                AddName(name);
                return;
            }
            if (!implicitLoad)
            {
                throw new CommandException("SEARCH_PROP_NOT_FOUND Property not loaded nor in pipeline: `" + name + "`");
            }
            if (field == null && _Definition.Target == SearchIndexTargetEnum.Json && !name.StartsWith("$", StringComparison.Ordinal))
            {
                throw new CommandException("SEARCH_PROP_NOT_FOUND Property `" + name + "` not loaded nor in schema");
            }
            if (field == null && _Definition.Target == SearchIndexTargetEnum.Hash && !AnyDocumentHas(name))
            {
                throw new CommandException("SEARCH_PROP_NOT_FOUND Property `" + name + "` not loaded nor in schema");
            }
            string path = field != null ? field.Path : name;
            // PF7: rows of a GROUPBY over a tag hold a few distinct values; each is decoded once per pipeline
            // step, not once per row (values are immutable, so rows share them).
            Dictionary<string, AggValue> decoded = new Dictionary<string, AggValue>(StringComparer.Ordinal);
            Dictionary<string, AggValue>.AlternateLookup<ReadOnlySpan<char>> decodedByChars = decoded.GetAlternateLookup<ReadOnlySpan<char>>();
            Span<char> chars = stackalloc char[_DecodedValueChars];
            foreach (AggregateRow r in rows)
            {
                AggValue? v = LoadValue(r, path, decoded, decodedByChars, chars);
                if (v != null) r.Set(name, v);
            }
            AddName(name);
        }

        private bool AnyDocumentHas(string name)
        {
            foreach (SearchLoadedDocument d in _Documents.Values) if (d.Field(name) != null) return true;
            return false;
        }

        private AggValue? SortableValue(AggregateRow row, SearchFieldDefinition field)
        {
            SearchQueryHit? hit;
            if (!_Hits.TryGetValue(row.DocId, out hit)) return null;
            IReadOnlyList<PepperX.Core.DataTypes.Search.Index.SearchFieldValue> values;
            if (hit.Document == null || !hit.Document.TryGetValues(field, out values) || values.Count == 0) return null;
            PepperX.Core.DataTypes.Search.Index.SearchFieldValue v = values[0];
            if ((field.Type & SearchFieldTypeEnum.Numeric) != 0)
            {
                double d;
                if (v.Number.HasValue) return AggValue.FromNumber(v.Number.Value);
                string? t = SearchValues.FieldText(v);
                if (t != null && Double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return AggValue.FromNumber(d);
                return null;
            }
            string? text = SearchValues.FieldText(v);
            if (text == null) return null;
            if (!field.Unf && (field.Type & (SearchFieldTypeEnum.Text | SearchFieldTypeEnum.Tag)) != 0) text = SearchText.ToLower(text);
            return AggValue.FromString(text);
        }

        private AggValue? LoadValue(AggregateRow row, string path, Dictionary<string, AggValue> decoded, Dictionary<string, AggValue>.AlternateLookup<ReadOnlySpan<char>> decodedByChars, Span<char> chars)
        {
            if (row.Key == null) return null;
            SearchLoadedDocument? doc;
            if (!_Documents.TryGetValue(row.Key, out doc)) return null;
            if (doc.ValueType != ValueTypeEnum.Hash) return LoadValue(row, path);
            byte[]? b = doc.Field(path);
            if (b == null) return null;
            if (b.Length > _DecodedValueChars || decoded.Count >= _DecodedValueLimit) return AggValue.FromString(Encoding.UTF8.GetString(b));
            // UTF-8 decodes to at most one char per byte (an invalid byte to one U+FFFD), so the value fits.
            ReadOnlySpan<char> text = chars.Slice(0, Encoding.UTF8.GetChars(b, chars));
            AggValue? known;
            if (decodedByChars.TryGetValue(text, out known)) return known;
            string s = new string(text);
            AggValue made = AggValue.FromString(s);
            decoded[s] = made;
            return made;
        }

        private AggValue? LoadValue(AggregateRow row, string path)
        {
            if (row.Key == null) return null;
            SearchLoadedDocument? doc;
            if (!_Documents.TryGetValue(row.Key, out doc)) return null;
            if (doc.ValueType == ValueTypeEnum.Hash)
            {
                byte[]? b = doc.Field(path);
                return b == null ? null : AggValue.FromString(Encoding.UTF8.GetString(b));
            }
            if (doc.Json == null) return null;
            string p = path.StartsWith("$", StringComparison.Ordinal) ? path : "$." + path;
            IReadOnlyList<JsonValue> matches = JsonSearchDocument.Select(doc.Json, p);
            if (matches.Count == 0) return null;
            if (_Dialect >= 3) return AggValue.FromString(JsonFormatter.SerializeList(ToNullable(matches)));
            JsonValue first = matches[0];
            if (first.Kind == JsonValueKindEnum.String) return AggValue.FromString(first.String);
            if (first.IsNumber) return AggValue.FromNumber(first.ToDouble());
            return AggValue.FromString(JsonFormatter.Serialize(first));
        }

        private static List<JsonValue?> ToNullable(IReadOnlyList<JsonValue> values)
        {
            List<JsonValue?> list = new List<JsonValue?>(values.Count);
            foreach (JsonValue v in values) list.Add(v);
            return list;
        }

        private void RunLoad(SearchPipelineStep step, List<AggregateRow> rows)
        {
            if (step.LoadAll)
            {
                foreach (AggregateRow r in rows)
                {
                    SearchLoadedDocument? doc;
                    if (r.Key == null || !_Documents.TryGetValue(r.Key, out doc)) continue;
                    if (doc.ValueType == ValueTypeEnum.Hash)
                    {
                        foreach (KeyValuePair<byte[], byte[]> f in doc.Fields)
                        {
                            string name = Encoding.UTF8.GetString(f.Key);
                            r.Set(name, Encoding.UTF8.GetString(f.Value));
                            AddName(name);
                        }
                    }
                    else if (doc.Json != null)
                    {
                        r.Set("$", _Dialect >= 3 ? "[" + JsonFormatter.Serialize(doc.Json) + "]" : JsonFormatter.Serialize(doc.Json));
                        AddName("$");
                    }
                }
                return;
            }
            foreach (SearchLoadField lf in step.LoadFields)
            {
                string path = Strip(lf.Path);
                string name = lf.Name ?? path;
                if (path == "__key")
                {
                    foreach (AggregateRow r in rows) if (r.Key != null) r.Set(name, r.Key);
                    AddName(name);
                    continue;
                }
                SearchFieldDefinition? field = _Definition.GetField(path);
                string source = field != null ? field.Path : path;
                foreach (AggregateRow r in rows)
                {
                    AggValue? v = LoadValue(r, source);
                    if (v != null) r.Set(name, v);
                }
                AddName(name);
            }
        }

        private List<AggregateRow> RunGroup(SearchPipelineStep step, List<AggregateRow> rows)
        {
            List<string> fields = new List<string>();
            foreach (string p in step.GroupProperties)
            {
                string f = Strip(p);
                Ensure(f, _UseGroup, rows);
                fields.Add(f);
            }
            List<AggReducer> reducers = new List<AggReducer>();
            List<string> aliases = new List<string>();
            foreach (PepperX.Core.DataTypes.Search.SearchReducer rd in step.Reducers)
            {
                string? err;
                AggReducer? r = AggReducer.Create(rd.Name, rd.Arguments, out err);
                if (r == null) throw new CommandException(err ?? SearchErrors.ParseArgs("Bad reducer"));
                if (r.Property != null) Ensure(Strip(r.Property), _UseReducer, rows);
                foreach (string a in rd.Arguments) if (a.StartsWith("@", StringComparison.Ordinal)) Ensure(a.Substring(1), _UseReducer, rows);
                reducers.Add(r);
                aliases.Add(rd.Alias.Length > 0 ? rd.Alias : AggReducer.GeneratedAlias(rd.Name, rd.Arguments));
            }
            Dictionary<string, KeyValuePair<AggregateRow, object[]>> groups = new Dictionary<string, KeyValuePair<AggregateRow, object[]>>(StringComparer.Ordinal);
            List<string> order = new List<string>();
            AggValue[] values = new AggValue[fields.Count];
            StringBuilder sb = new StringBuilder();
            Dictionary<string, KeyValuePair<AggregateRow, object[]>>.AlternateLookup<ReadOnlySpan<char>> byChars = groups.GetAlternateLookup<ReadOnlySpan<char>>();
            char[] keyChars = new char[64];
            foreach (AggregateRow row in rows)
            {
                // A row whose group values are all scalars falls in exactly one group; its key is built in one
                // reused builder (the same text as joining each value's distinct key with U+0001).
                bool scalar = true;
                for (int i = 0; i < fields.Count; i++)
                {
                    AggValue v = row.Get(fields[i]) ?? AggValue.NullValue;
                    if (v.Kind == PepperX.Core.DataTypes.Search.Aggregate.SearchValueKindEnum.Array) scalar = false;
                    values[i] = v;
                }
                if (scalar)
                {
                    sb.Clear();
                    for (int i = 0; i < values.Length; i++)
                    {
                        if (i > 0) sb.Append('\u0001');
                        values[i].AppendDistinctKey(sb);
                    }
                    // PF7: most rows fall in a group that exists already; look it up by the key's characters and
                    // make the key a string only for a new group.
                    if (keyChars.Length < sb.Length) keyChars = new char[Math.Max(sb.Length, keyChars.Length * 2)];
                    sb.CopyTo(0, keyChars, 0, sb.Length);
                    KeyValuePair<AggregateRow, object[]> existing;
                    if (byChars.TryGetValue(new ReadOnlySpan<char>(keyChars, 0, sb.Length), out existing))
                    {
                        for (int i = 0; i < reducers.Count; i++) reducers[i].Add(existing.Value[i], row);
                        continue;
                    }
                    AddToGroup(groups, order, sb.ToString(), fields, values, reducers, row);
                    continue;
                }
                long combinations = 1;
                foreach (AggValue v in values)
                {
                    if (v.Kind == PepperX.Core.DataTypes.Search.Aggregate.SearchValueKindEnum.Array) combinations *= Math.Max(1, v.Items!.Count);
                    if (combinations > _MaxGroups) throw TooManyGroups();
                }
                List<List<AggValue>> combos = new List<List<AggValue>>();
                combos.Add(new List<AggValue>());
                foreach (AggValue v in values)
                {
                    List<AggValue> choices = new List<AggValue>();
                    if (v.Kind == PepperX.Core.DataTypes.Search.Aggregate.SearchValueKindEnum.Array && v.Items!.Count > 0) choices.AddRange(v.Items);
                    else choices.Add(v.Kind == PepperX.Core.DataTypes.Search.Aggregate.SearchValueKindEnum.Array ? AggValue.NullValue : v);
                    List<List<AggValue>> next = new List<List<AggValue>>();
                    foreach (List<AggValue> c in combos)
                    {
                        foreach (AggValue ch in choices)
                        {
                            CommandBudget.Hold(_ValueSize + 8L * c.Count);
                            CommandBudget.Work(32);
                            List<AggValue> n = new List<AggValue>(c);
                            n.Add(ch);
                            next.Add(n);
                        }
                    }
                    combos = next;
                }
                foreach (List<AggValue> combo in combos)
                {
                    List<string> parts = new List<string>();
                    foreach (AggValue v in combo) parts.Add(v.DistinctKey());
                    AddToGroup(groups, order, String.Join("\u0001", parts), fields, combo, reducers, row);
                }
            }
            List<AggregateRow> ret = new List<AggregateRow>();
            foreach (string key in order)
            {
                KeyValuePair<AggregateRow, object[]> g = groups[key];
                for (int i = 0; i < reducers.Count; i++) g.Key.Set(aliases[i], reducers[i].Finalize(g.Value[i]));
                ret.Add(g.Key);
            }
            _Grouped = true;
            Names = new List<string>(fields);
            foreach (string a in aliases) AddName(a);
            return ret;
        }

        private static CommandException TooManyGroups()
        {
            return new CommandException("SEARCH_LIMIT_OVER Aggregate GROUPBY exceeded MAX_AGGREGATE_GROUPS limit of " + _MaxGroups.ToString(CultureInfo.InvariantCulture) + " groups");
        }

        private static void AddToGroup(Dictionary<string, KeyValuePair<AggregateRow, object[]>> groups, List<string> order, string key, List<string> fields, IReadOnlyList<AggValue> combo, List<AggReducer> reducers, AggregateRow row)
        {
            KeyValuePair<AggregateRow, object[]> g;
            if (!groups.TryGetValue(key, out g))
            {
                if (groups.Count >= _MaxGroups) throw TooManyGroups();
                CommandBudget.Hold(_GroupSize + 2L * key.Length + _ValueSize * (fields.Count + (long)reducers.Count));
                AggregateRow outRow = new AggregateRow();
                for (int i = 0; i < fields.Count; i++) outRow.Set(fields[i], combo[i]);
                object[] states = new object[reducers.Count];
                for (int i = 0; i < states.Length; i++) states[i] = reducers[i].CreateState();
                g = new KeyValuePair<AggregateRow, object[]>(outRow, states);
                groups[key] = g;
                order.Add(key);
            }
            for (int i = 0; i < reducers.Count; i++) reducers[i].Add(g.Value[i], row);
        }

        private List<AggregateRow> RunArrange(SearchPipelineStep step, List<AggregateRow> rows, ref bool blocked)
        {
            List<AggregateRow> cur = rows;
            if (step.SortKeys.Count > 0)
            {
                List<string> names = new List<string>();
                foreach (SearchSortKey k in step.SortKeys)
                {
                    string n = Strip(k.Name);
                    Ensure(n, _UseSort, rows);
                    names.Add(n);
                }
                List<KeyValuePair<int, AggregateRow>> indexed = new List<KeyValuePair<int, AggregateRow>>();
                for (int i = 0; i < rows.Count; i++) indexed.Add(new KeyValuePair<int, AggregateRow>(i, rows[i]));
                indexed.Sort((a, b) =>
                {
                    for (int i = 0; i < names.Count; i++)
                    {
                        AggValue? va = a.Value.Get(names[i]);
                        AggValue? vb = b.Value.Get(names[i]);
                        if (va == null && vb == null) continue;
                        if (va == null) return 1;
                        if (vb == null) return -1;
                        int c = AggValue.CompareLenient(va, vb);
                        if (c != 0) return step.SortKeys[i].Ascending ? c : -c;
                    }
                    return a.Key.CompareTo(b.Key);
                });
                long keep = step.IsLimited ? step.Offset + step.Limit : (step.SortMax.HasValue && step.SortMax.Value > 0 ? step.SortMax.Value : DefaultSortMax);
                if (step.SortMax.HasValue && step.SortMax.Value > 0 && step.IsLimited) keep = Math.Min(keep, step.SortMax.Value);
                cur = new List<AggregateRow>();
                foreach (KeyValuePair<int, AggregateRow> kv in indexed)
                {
                    if (cur.Count >= keep) break;
                    cur.Add(kv.Value);
                }
                blocked = true;
            }
            else if (step.IsLimited && !blocked)
            {
                Total = Math.Min(Total, step.Offset + step.Limit);
            }
            if (!step.IsLimited) return cur;
            List<AggregateRow> page = new List<AggregateRow>();
            for (long i = step.Offset; i < cur.Count && page.Count < step.Limit; i++) page.Add(cur[(int)i]);
            return page;
        }

        #endregion
    }
}
