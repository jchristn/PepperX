namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The pre-filter of a hybrid (KNN or vector range) query, applied inside the vector scan (PF8). A filter made
    /// only of tokens, tags, numeric ranges, intersections without slop or order, unions, negations, optionals, and
    /// wildcards is tested per document while the scan runs, against the document's own terms, tags, and numbers,
    /// instead of being evaluated into a tree of records first. The scan walks the smallest posting list the filter
    /// offers (a tag value, a term, or a numeric range) or, when there is none, every document. Records are then
    /// built for the filter only for the documents the vector search keeps, with the same contents the full
    /// evaluation gives them, so scores, explanations, and yields do not change.
    /// </summary>
    public sealed partial class MemorySearchIndex
    {
        #region Private-Methods-Probe

        /// <summary>
        /// Whether every node of a filter can be tested per document by <see cref="ProbeMatches"/>.
        /// </summary>
        private bool CanProbe(QueryNode node, MemorySearchRequest req)
        {
            switch (node.Type)
            {
                case QueryNodeTypeEnum.Token:
                case QueryNodeTypeEnum.Wildcard:
                case QueryNodeTypeEnum.Null:
                    return true;
                case QueryNodeTypeEnum.Numeric:
                    return node.Numeric != null;
                case QueryNodeTypeEnum.Tag:
                    foreach (QueryNode c in node.Children)
                    {
                        if (c.Type != QueryNodeTypeEnum.Token && c.Type != QueryNodeTypeEnum.Phrase) return false;
                    }
                    return true;
                case QueryNodeTypeEnum.Phrase:
                    if (node.Children.Count >= 2)
                    {
                        // An intersection that checks slop or order needs the positions of every record.
                        if (node.Exact) return false;
                        int slop = node.MaxSlop == -1 ? req.Slop : node.MaxSlop;
                        if (slop >= 0 || req.InOrder || node.InOrder) return false;
                    }
                    foreach (QueryNode c in node.Children) if (!CanProbe(c, req)) return false;
                    return true;
                case QueryNodeTypeEnum.Union:
                case QueryNodeTypeEnum.Not:
                case QueryNodeTypeEnum.Optional:
                    foreach (QueryNode c in node.Children) if (!CanProbe(c, req)) return false;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The per-query probe state for a filter that <see cref="CanProbe"/> accepted: each tag node's normalized
        /// values.
        /// </summary>
        private SearchFilterProbe PrepareProbe(QueryNode filter, MemorySearchRequest req)
        {
            SearchFilterProbe probe = new SearchFilterProbe(req);
            AddProbeTags(filter, probe);
            return probe;
        }

        private void AddProbeTags(QueryNode node, SearchFilterProbe probe)
        {
            if (node.Type == QueryNodeTypeEnum.Tag)
            {
                int fieldIndex = ResolveField(node.FieldName, node.FieldIndex);
                bool caseSensitive = fieldIndex >= 0 && fieldIndex < Definition.Fields.Count && Definition.Fields[fieldIndex].CaseSensitive;
                string[] values = new string[node.Children.Count];
                for (int i = 0; i < values.Length; i++) values[i] = ProbeTagValue(node.Children[i], caseSensitive);
                probe.TagValues[node] = values;
                return;
            }
            foreach (QueryNode c in node.Children) AddProbeTags(c, probe);
        }

        /// <summary>
        /// Whether a document matches a filter that <see cref="CanProbe"/> accepted: the same answer as whether the
        /// full evaluation of the filter yields a record for the document. <paramref name="mask"/> is the field mask
        /// <see cref="Eval(QueryNode, MemorySearchRequest, UInt128, bool)"/> would receive for the node.
        /// </summary>
        private bool ProbeMatches(SearchFilterProbe probe, QueryNode node, SearchDocumentEntry entry, UInt128 mask)
        {
            if (ReferenceEquals(node, probe.Implied)) return true;
            UInt128 effective = node.FieldMask & mask;
            switch (node.Type)
            {
                case QueryNodeTypeEnum.Token:
                    {
                        SearchTermPosting? p;
                        return entry.Terms.TryGetValue(node.Term, out p) && (p.FieldMask & effective & probe.Request.FieldMask) != UInt128.Zero;
                    }
                case QueryNodeTypeEnum.Wildcard:
                case QueryNodeTypeEnum.Optional:
                    return true;
                case QueryNodeTypeEnum.Null:
                    return false;
                case QueryNodeTypeEnum.Numeric:
                    {
                        QueryNumericFilter nf = node.Numeric!;
                        List<double>? nums;
                        if (!entry.Numerics.TryGetValue(ResolveField(nf.FieldName, nf.FieldIndex), out nums)) return false;
                        foreach (double d in nums) if (nf.Matches(d)) return true;
                        return false;
                    }
                case QueryNodeTypeEnum.Tag:
                    {
                        int fieldIndex = ResolveField(node.FieldName, node.FieldIndex);
                        if (fieldIndex < 0 || fieldIndex >= Definition.Fields.Count) return false;
                        List<string>? tags;
                        if (!entry.Tags.TryGetValue(fieldIndex, out tags)) return false;
                        foreach (string value in probe.TagValues[node])
                        {
                            for (int i = 0; i < tags.Count; i++) if (String.Equals(tags[i], value, StringComparison.Ordinal)) return true;
                        }
                        return false;
                    }
                case QueryNodeTypeEnum.Phrase:
                    if (node.Children.Count == 0) return false;
                    foreach (QueryNode c in node.Children) if (!ProbeMatches(probe, c, entry, effective)) return false;
                    return true;
                case QueryNodeTypeEnum.Union:
                    foreach (QueryNode c in node.Children) if (ProbeMatches(probe, c, entry, effective)) return true;
                    return false;
                case QueryNodeTypeEnum.Not:
                    return node.Children.Count == 0 || !ProbeMatches(probe, node.Children[0], entry, effective);
                default:
                    return false;
            }
        }

        /// <summary>
        /// The document ids a filter accepted by <see cref="CanProbe"/> can match, without duplicates, or null when
        /// it can match any document. <paramref name="size"/> is the number of ids (an upper bound for a numeric
        /// range, which is not counted, so any posting list is preferred to it). <paramref name="implied"/> is the
        /// node every one of the ids matches (a tag), or null.
        /// </summary>
        private IEnumerable<long>? ProbeSource(SearchFilterProbe probe, QueryNode node, UInt128 mask, out long size, out QueryNode? implied)
        {
            UInt128 effective = node.FieldMask & mask;
            size = 0;
            implied = null;
            switch (node.Type)
            {
                case QueryNodeTypeEnum.Token:
                    {
                        SearchPostingList? postings;
                        if (!_Terms.TryGetValue(node.Term, out postings) || postings.Count == 0) return Array.Empty<long>();
                        size = postings.Count;
                        return PostingIds(postings);
                    }
                case QueryNodeTypeEnum.Null:
                    return Array.Empty<long>();
                case QueryNodeTypeEnum.Numeric:
                    {
                        QueryNumericFilter nf = node.Numeric!;
                        size = Int64.MaxValue;
                        return NumericIds(ResolveField(nf.FieldName, nf.FieldIndex), nf);
                    }
                case QueryNodeTypeEnum.Tag:
                    {
                        int fieldIndex = ResolveField(node.FieldName, node.FieldIndex);
                        SortedDictionary<string, SortedSet<long>>? values;
                        if (fieldIndex < 0 || fieldIndex >= Definition.Fields.Count || !_TagIndex.TryGetValue(fieldIndex, out values)) return Array.Empty<long>();
                        List<IEnumerable<long>> sets = new List<IEnumerable<long>>();
                        foreach (string value in probe.TagValues[node])
                        {
                            SortedSet<long>? ids;
                            if (!values.TryGetValue(value, out ids) || ids.Count == 0) continue;
                            sets.Add(TagIds(ids));
                            size += ids.Count;
                        }
                        implied = node;
                        if (sets.Count == 0) return Array.Empty<long>();
                        return sets.Count == 1 ? sets[0] : MergeIds(sets);
                    }
                case QueryNodeTypeEnum.Phrase:
                    {
                        if (node.Children.Count == 0) return Array.Empty<long>();
                        IEnumerable<long>? best = null;
                        long bestSize = 0;
                        foreach (QueryNode c in node.Children)
                        {
                            long childSize;
                            QueryNode? childImplied;
                            IEnumerable<long>? source = ProbeSource(probe, c, effective, out childSize, out childImplied);
                            if (source == null) continue;
                            if (best == null || childSize < bestSize)
                            {
                                best = source;
                                bestSize = childSize;
                                implied = childImplied;
                            }
                        }
                        size = bestSize;
                        return best;
                    }
                case QueryNodeTypeEnum.Union:
                    {
                        if (node.Children.Count == 0) return Array.Empty<long>();
                        List<IEnumerable<long>> sources = new List<IEnumerable<long>>();
                        foreach (QueryNode c in node.Children)
                        {
                            long childSize;
                            QueryNode? childImplied;
                            IEnumerable<long>? source = ProbeSource(probe, c, effective, out childSize, out childImplied);
                            if (source == null) return null;
                            sources.Add(source);
                            size = childSize > Int64.MaxValue - size ? Int64.MaxValue : size + childSize;
                        }
                        return sources.Count == 1 ? sources[0] : MergeIds(sources);
                    }
                default:
                    return null;
            }
        }

        /// <summary>
        /// A tag value's document ids in order: the set itself, or its sorted-array copy once walks of the set since
        /// it last changed add up to its size (walking a tree visits scattered nodes; an array is read in order).
        /// </summary>
        private IEnumerable<long> TagIds(SortedSet<long> ids)
        {
            lock (_TagIdsSync)
            {
                long[]? array;
                if (_TagIdArrays.TryGetValue(ids, out array)) return array;
                long walked = _TagIdsWalked.GetValueOrDefault(ids);
                if (walked < ids.Count)
                {
                    _TagIdsWalked[ids] = walked + ids.Count;
                    return ids;
                }
                array = new long[ids.Count];
                ids.CopyTo(array);
                _TagIdArrays[ids] = array;
                _TagIdsWalked.Remove(ids);
                return array;
            }
        }

        private void InvalidateTagIds(SortedSet<long> ids)
        {
            lock (_TagIdsSync)
            {
                if (_TagIdArrays.Count > 0) _TagIdArrays.Remove(ids);
                if (_TagIdsWalked.Count > 0) _TagIdsWalked.Remove(ids);
            }
        }

        private static string ProbeTagValue(QueryNode child, bool caseSensitive)
        {
            if (child.Type == QueryNodeTypeEnum.Token) return NormalizeTag(child.Term, caseSensitive);
            List<string> parts = new List<string>();
            foreach (QueryNode c in child.Children) parts.Add(c.Term);
            return NormalizeTag(String.Join(" ", parts), caseSensitive);
        }

        private static IEnumerable<long> PostingIds(SearchPostingList postings)
        {
            for (int i = 0; i < postings.Length; i++)
            {
                SearchPostingSlot slot = postings.Slots[i];
                if (slot.Posting != null) yield return slot.DocId;
            }
        }

        private IEnumerable<long> NumericIds(int fieldIndex, QueryNumericFilter nf)
        {
            foreach (SearchDocumentEntry e in NumericCandidates(fieldIndex, nf)) yield return e.Metadata.DocId;
        }

        private static IEnumerable<long> MergeIds(List<IEnumerable<long>> sources)
        {
            List<long> all = new List<long>();
            foreach (IEnumerable<long> source in sources) all.AddRange(source);
            all.Sort();
            for (int i = 0; i < all.Count; i++)
            {
                if (i > 0 && all[i] == all[i - 1]) continue;
                yield return all[i];
            }
        }

        /// <summary>
        /// Every indexed document id ascending, or those of <paramref name="only"/> that are indexed.
        /// </summary>
        private IEnumerable<long> DocumentIds(long[]? only)
        {
            if (only == null) return _Docs.Keys;
            List<long> ids = new List<long>(only.Length);
            foreach (long id in only) if (_DocsById.ContainsKey(id)) ids.Add(id);
            return ids;
        }

        private static List<long> TagIdsWithin(SortedSet<long> ids, long[] only)
        {
            List<long> within = new List<long>(only.Length);
            foreach (long id in only) if (ids.Contains(id)) within.Add(id);
            return within;
        }

        /// <summary>
        /// A numeric range's records for the documents of <paramref name="only"/>, with the emptiness and estimate
        /// (the number of matching documents) of the full evaluation.
        /// </summary>
        private SearchEvalSet EvalNumericOnly(int fieldIndex, QueryNumericFilter nf, long[] only)
        {
            long count = 0;
            if (!_NumericMultiValued.ContainsKey(fieldIndex))
            {
                count = CountNumericMatches(fieldIndex, nf, Int64.MaxValue);
            }
            else
            {
                foreach (SearchDocumentEntry e in NumericCandidates(fieldIndex, nf))
                {
                    List<double>? nums;
                    if (!e.Numerics.TryGetValue(fieldIndex, out nums)) continue;
                    foreach (double d in nums)
                    {
                        if (!nf.Matches(d)) continue;
                        count++;
                        break;
                    }
                }
            }
            if (count == 0) return SearchEvalSet.Empty();
            SearchEvalSet set = new SearchEvalSet();
            foreach (long id in only)
            {
                SearchDocumentEntry? e;
                if (!_DocsById.TryGetValue(id, out e)) continue;
                List<double>? nums;
                if (!e.Numerics.TryGetValue(fieldIndex, out nums)) continue;
                foreach (double d in nums)
                {
                    if (!nf.Matches(d)) continue;
                    SearchIndexResult r = new SearchIndexResult();
                    r.Kind = SearchResultKindEnum.Numeric;
                    r.DocId = id;
                    r.Value = d;
                    r.Frequency = 1;
                    r.Weight = 1.0;
                    r.FieldMask = UInt128.MaxValue;
                    set.Results[id] = r;
                    break;
                }
            }
            set.Estimate = count;
            return set;
        }

        /// <summary>
        /// The filter's records for the documents a vector search kept (ascending ids), built only for them.
        /// </summary>
        private SearchEvalSet ProbeRecords(QueryNode filter, MemorySearchRequest req, UInt128 mask, bool inNot, List<KeyValuePair<long, double>> kept)
        {
            long[] ids = new long[kept.Count];
            for (int i = 0; i < kept.Count; i++) ids[i] = kept[i].Key;
            Array.Sort(ids);
            SearchEvalSet set = Eval(filter, req, mask, inNot, ids);
            foreach (long id in ids)
            {
                if (!set.Results.ContainsKey(id)) throw new InvalidOperationException("Hybrid pre-filter mismatch for document " + id + ".");
            }
            return set;
        }

        #endregion
    }
}
