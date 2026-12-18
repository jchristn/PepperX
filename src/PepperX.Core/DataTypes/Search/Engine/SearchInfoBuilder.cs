namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Search.Index;

    /// <summary>
    /// Builds the <c>FT.INFO</c> reply in RediSearch 8.12.1's layout (<c>fillReplyWithIndexInfo</c>): the same keys in the
    /// same order with the same reply types. Memory figures come from the index's own estimate, so they differ from
    /// Redis's allocator-based numbers.
    /// </summary>
    internal static class SearchInfoBuilder
    {
        #region Internal-Methods

        /// <summary>
        /// Build the reply for an index.
        /// </summary>
        /// <param name="state">Container state (cursor statistics).</param>
        /// <param name="handle">Index.</param>
        /// <returns>Reply value.</returns>
        internal static SearchValue Build(SearchContainerState state, SearchIndexHandle handle)
        {
            SearchIndexDefinition def = handle.Definition;
            int numDocs = 0;
            long maxDocId = 0;
            int numTerms = 0;
            long records = 0;
            long bytes = 0;
            handle.Read(index =>
            {
                numDocs = index.DocumentCount;
                maxDocId = handle.SharedMaxDocId >= 0 ? handle.SharedMaxDocId : index.MaxDocId;
                numTerms = index.TermCount;
                records = index.RecordCount;
                bytes = index.EstimatedBytes;
                return 0;
            });
            double mb = bytes / (1024.0 * 1024.0);

            List<KeyValuePair<string, SearchValue>> map = new List<KeyValuePair<string, SearchValue>>();
            map.Add(Entry("index_name", SearchValues.Simple(handle.Name)));
            map.Add(Entry("index_options", SearchValues.Array(Options(def))));
            map.Add(Entry("index_definition", Definition(def)));
            List<SearchValue> attributes = new List<SearchValue>();
            foreach (SearchFieldDefinition f in def.Fields) attributes.Add(Attribute(f, def));
            map.Add(Entry("attributes", SearchValues.Array(attributes)));
            map.Add(Entry("num_docs", SearchValues.Int(numDocs)));
            map.Add(Entry("max_doc_id", SearchValues.Int(maxDocId)));
            map.Add(Entry("num_terms", SearchValues.Int(numTerms)));
            map.Add(Entry("num_records", SearchValues.Int(records)));
            map.Add(Entry("inverted_sz_mb", SearchValues.InfoDouble(mb)));
            map.Add(Entry("vector_index_sz_mb", SearchValues.InfoDouble(0)));
            map.Add(Entry("total_inverted_index_blocks", SearchValues.Int(numTerms)));
            map.Add(Entry("offset_vectors_sz_mb", SearchValues.InfoDouble(0)));
            map.Add(Entry("doc_table_size_mb", SearchValues.InfoDouble(numDocs * 48 / (1024.0 * 1024.0))));
            map.Add(Entry("sortable_values_size_mb", SearchValues.InfoDouble(0)));
            map.Add(Entry("key_table_size_mb", SearchValues.InfoDouble(0)));
            map.Add(Entry("tag_overhead_sz_mb", SearchValues.InfoDouble(0)));
            map.Add(Entry("text_overhead_sz_mb", SearchValues.InfoDouble(0)));
            map.Add(Entry("total_index_memory_sz_mb", SearchValues.InfoDouble(mb)));
            map.Add(Entry("geoshapes_sz_mb", SearchValues.InfoDouble(0)));
            map.Add(Entry("records_per_doc_avg", SearchValues.InfoDouble(numDocs == 0 ? Double.NaN : (double)records / numDocs)));
            map.Add(Entry("bytes_per_record_avg", SearchValues.InfoDouble(records == 0 ? Double.NaN : (double)bytes / records)));
            map.Add(Entry("offsets_per_term_avg", SearchValues.InfoDouble(records == 0 ? Double.NaN : 1)));
            map.Add(Entry("offset_bits_per_record_avg", SearchValues.InfoDouble(records == 0 ? Double.NaN : 8)));
            map.Add(Entry("hash_indexing_failures", SearchValues.Int(handle.ReportedFailures)));
            map.Add(Entry("total_indexing_time", SearchValues.InfoDouble(Math.Round(handle.IndexingMs, 6))));
            bool indexing = handle.Indexing;
            map.Add(Entry("indexing", SearchValues.Int(indexing ? 1 : 0)));
            double percent = 1;
            if (indexing)
            {
                long total = handle.ScanTotal;
                percent = total <= 0 ? 0 : Math.Min(1.0, (double)handle.ScanDone / total);
            }
            map.Add(Entry("percent_indexed", SearchValues.InfoDouble(percent)));
            map.Add(Entry("number_of_uses", SearchValues.Int(handle.Uses)));
            map.Add(Entry("number_of_admin_ops", SearchValues.Int(handle.AdminOps)));
            map.Add(Entry("cleaning", SearchValues.Int(0)));
            map.Add(Entry("gc_stats", SearchValues.Map(new List<KeyValuePair<string, SearchValue>>
            {
                Entry("bytes_collected", SearchValues.InfoDouble(0)),
                Entry("total_ms_run", SearchValues.InfoDouble(0)),
                Entry("total_cycles", SearchValues.InfoDouble(0)),
                Entry("average_cycle_time_ms", SearchValues.InfoDouble(Double.NaN)),
                Entry("last_run_time_ms", SearchValues.InfoDouble(0)),
                Entry("gc_numeric_trees_missed", SearchValues.InfoDouble(0)),
                Entry("gc_blocks_denied", SearchValues.InfoDouble(0))
            })));
            int forIndex;
            int totalCursors = state.Cursors.Count(handle.Name, out forIndex);
            map.Add(Entry("cursor_stats", SearchValues.Map(new List<KeyValuePair<string, SearchValue>>
            {
                Entry("global_idle", SearchValues.Int(0)),
                Entry("global_total", SearchValues.Int(totalCursors)),
                Entry("index_capacity", SearchValues.Int(SearchConfiguration.IndexCursorLimit)),
                Entry("index_total", SearchValues.Int(forIndex)),
                Entry("index_total_internal", SearchValues.Int(0))
            })));
            List<KeyValuePair<string, SearchValue>> dialects = new List<KeyValuePair<string, SearchValue>>();
            for (int d = 1; d <= 4; d++) dialects.Add(Entry("dialect_" + d.ToString(CultureInfo.InvariantCulture), SearchValues.Int(handle.DialectUses[d] > 0 ? 1 : 0)));
            map.Add(Entry("dialect_stats", SearchValues.Map(dialects)));
            List<KeyValuePair<string, SearchValue>> errors = ErrorMap(handle.ReportedFailures, handle.LastError, handle.LastErrorKey);
            errors.Add(Entry("background indexing status", SearchValues.Simple("OK")));
            map.Add(Entry("Index Errors", SearchValues.Map(errors)));
            List<SearchValue> fieldStats = new List<SearchValue>();
            foreach (SearchFieldDefinition f in def.Fields)
            {
                fieldStats.Add(SearchValues.Map(new List<KeyValuePair<string, SearchValue>>
                {
                    Entry("identifier", SearchValues.Simple(f.Path)),
                    Entry("attribute", SearchValues.Simple(f.Name)),
                    Entry("Index Errors", SearchValues.Map(ErrorMap(0, null, null)))
                }));
            }
            map.Add(Entry("field statistics", SearchValues.Array(fieldStats)));
            return SearchValues.Map(map);
        }

        /// <summary>
        /// The RESP3 layout of a reply from <see cref="Build"/>: the same entries, with each attribute a map whose
        /// value-less flags sit in a <c>flags</c> array (RESP2 lists them inline after the keyed options).
        /// </summary>
        /// <param name="resp2">Reply from <see cref="Build"/>.</param>
        /// <param name="def">Index definition the reply describes.</param>
        /// <returns>Reply value.</returns>
        internal static SearchValue Resp3Layout(SearchValue resp2, SearchIndexDefinition def)
        {
            SearchValue copy = new SearchValue { Kind = resp2.Kind };
            foreach (KeyValuePair<SearchValue, SearchValue> e in resp2.Entries)
            {
                if (e.Key.Kind == SearchValueKindEnum.Simple && e.Key.Bytes != null && Encoding.ASCII.GetString(e.Key.Bytes) == "attributes")
                {
                    List<SearchValue> attributes = new List<SearchValue>();
                    foreach (SearchFieldDefinition f in def.Fields) attributes.Add(AttributeResp3(f));
                    copy.Entries.Add(new KeyValuePair<SearchValue, SearchValue>(e.Key, SearchValues.Array(attributes)));
                }
                else
                {
                    copy.Entries.Add(e);
                }
            }
            return copy;
        }

        #endregion

        #region Private-Methods

        private static KeyValuePair<string, SearchValue> Entry(string key, SearchValue value)
        {
            return new KeyValuePair<string, SearchValue>(key, value);
        }

        private static List<KeyValuePair<string, SearchValue>> ErrorMap(long failures, string? error, string? key)
        {
            return new List<KeyValuePair<string, SearchValue>>
            {
                Entry("indexing failures", SearchValues.Int(failures)),
                Entry("last indexing error", SearchValues.Simple(error ?? "N/A")),
                Entry("last indexing error key", SearchValues.Bulk(key ?? "N/A"))
            };
        }

        private static List<SearchValue> Options(SearchIndexDefinition def)
        {
            List<SearchValue> list = new List<SearchValue>();
            if (def.NoOffsets) list.Add(SearchValues.Simple("NOOFFSETS"));
            if (def.NoFields) list.Add(SearchValues.Simple("NOFIELDS"));
            if (def.NoFrequencies) list.Add(SearchValues.Simple("NOFREQS"));
            if (def.MaxTextFields) list.Add(SearchValues.Simple("MAXTEXTFIELDS"));
            if (def.SkipInitialScan) list.Add(SearchValues.Simple("SKIPINITIALSCAN"));
            return list;
        }

        private static SearchValue Definition(SearchIndexDefinition def)
        {
            List<KeyValuePair<string, SearchValue>> map = new List<KeyValuePair<string, SearchValue>>();
            map.Add(Entry("key_type", SearchValues.Simple(def.Target == SearchIndexTargetEnum.Json ? "JSON" : "HASH")));
            List<SearchValue> prefixes = new List<SearchValue>();
            foreach (string p in def.Prefixes) prefixes.Add(SearchValues.Simple(p));
            if (prefixes.Count == 0) prefixes.Add(SearchValues.Simple(String.Empty));
            map.Add(Entry("prefixes", SearchValues.Array(prefixes)));
            if (!String.IsNullOrEmpty(def.Filter)) map.Add(Entry("filter", SearchValues.Simple(def.Filter!)));
            if (def.Language != SearchLanguageEnum.English) map.Add(Entry("default_language", SearchValues.Simple(SnowballStemmer.LanguageName(def.Language))));
            if (def.LanguageField != null) map.Add(Entry("language_field", SearchValues.Simple(def.LanguageField)));
            map.Add(Entry("default_score", SearchValues.InfoDouble(def.Score)));
            if (def.ScoreField != null) map.Add(Entry("score_field", SearchValues.Simple(def.ScoreField)));
            if (def.PayloadField != null) map.Add(Entry("payload_field", SearchValues.Simple(def.PayloadField)));
            map.Add(Entry("indexes_all", SearchValues.Simple(def.IndexAll ? "true" : "false")));
            return SearchValues.Map(map);
        }

        private static SearchValue Attribute(SearchFieldDefinition f, SearchIndexDefinition def)
        {
            List<SearchValue> flags = new List<SearchValue>();
            SearchValue value = SearchValues.Map(AttributeEntries(f, flags));
            foreach (SearchValue flag in flags) value.Entries.Add(new KeyValuePair<SearchValue, SearchValue>(flag, null!));
            return Flatten(value);
        }

        private static SearchValue AttributeResp3(SearchFieldDefinition f)
        {
            List<SearchValue> flags = new List<SearchValue>();
            List<KeyValuePair<string, SearchValue>> map = AttributeEntries(f, flags);
            map.Add(Entry("flags", SearchValues.Array(flags)));
            return SearchValues.Map(map);
        }

        private static List<KeyValuePair<string, SearchValue>> AttributeEntries(SearchFieldDefinition f, List<SearchValue> flags)
        {
            // RediSearch 8.12.1 order: the type's keyed options, the tag's CASESENSITIVE, then SORTABLE, UNF (also
            // on a sortable NUMERIC field), NOSTEM, NOINDEX, WITHSUFFIXTRIE, INDEXEMPTY, INDEXMISSING. PHONETIC is
            // not reported.
            List<KeyValuePair<string, SearchValue>> map = new List<KeyValuePair<string, SearchValue>>();
            map.Add(Entry("identifier", SearchValues.Simple(f.Path)));
            map.Add(Entry("attribute", SearchValues.Simple(f.Name)));
            map.Add(Entry("type", SearchValues.Simple(TypeName(f.Type))));
            if ((f.Type & SearchFieldTypeEnum.Text) != 0)
            {
                map.Add(Entry("WEIGHT", SearchValues.InfoDouble(f.Weight)));
            }
            if ((f.Type & SearchFieldTypeEnum.Tag) != 0)
            {
                map.Add(Entry("SEPARATOR", SearchValues.Simple(f.Separator == '\0' ? String.Empty : f.Separator.ToString())));
                if (f.CaseSensitive) flags.Add(SearchValues.Simple("CASESENSITIVE"));
            }
            if ((f.Type & SearchFieldTypeEnum.Vector) != 0)
            {
                map.Add(Entry("algorithm", SearchValues.Simple(f.VectorAlgorithm ?? "FLAT")));
                map.Add(Entry("data_type", SearchValues.Simple(f.VectorType ?? "FLOAT32")));
                map.Add(Entry("dim", SearchValues.Int(f.VectorDimension)));
                map.Add(Entry("distance_metric", SearchValues.Simple(f.VectorDistanceMetric ?? "L2")));
            }
            if (f.Sortable) flags.Add(SearchValues.Simple("SORTABLE"));
            if (f.Unf || (f.Sortable && (f.Type & SearchFieldTypeEnum.Numeric) != 0)) flags.Add(SearchValues.Simple("UNF"));
            if (f.NoStem && (f.Type & SearchFieldTypeEnum.Text) != 0) flags.Add(SearchValues.Simple("NOSTEM"));
            if (f.NoIndex) flags.Add(SearchValues.Simple("NOINDEX"));
            if (f.WithSuffixTrie) flags.Add(SearchValues.Simple("WITHSUFFIXTRIE"));
            if (f.IndexEmpty) flags.Add(SearchValues.Simple("INDEXEMPTY"));
            if (f.IndexMissing) flags.Add(SearchValues.Simple("INDEXMISSING"));
            return map;
        }

        private static SearchValue Flatten(SearchValue map)
        {
            List<SearchValue> items = new List<SearchValue>();
            foreach (KeyValuePair<SearchValue, SearchValue> e in map.Entries)
            {
                items.Add(e.Key);
                if (e.Value != null) items.Add(e.Value);
            }
            return SearchValues.Array(items);
        }

        private static string TypeName(SearchFieldTypeEnum type)
        {
            if ((type & SearchFieldTypeEnum.Vector) != 0) return "VECTOR";
            if ((type & SearchFieldTypeEnum.Geometry) != 0) return "GEOSHAPE";
            if ((type & SearchFieldTypeEnum.Geo) != 0) return "GEO";
            if ((type & SearchFieldTypeEnum.Tag) != 0) return "TAG";
            if ((type & SearchFieldTypeEnum.Numeric) != 0) return "NUMERIC";
            return "TEXT";
        }

        #endregion
    }
}
