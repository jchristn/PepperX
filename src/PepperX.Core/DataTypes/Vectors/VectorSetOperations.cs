namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Reference implementations of the vector set commands over a <see cref="VectorSet"/>, ported from Redis
    /// 8.12.1's <c>vset.c</c>. Both engines call these after resolving the key: a null set means the key is
    /// missing; the engine raises <c>WRONGTYPE</c> itself for a key of another type, and stores, replaces, or
    /// deletes the value as the write methods direct (a <c>ref</c> set that becomes null means delete the key).
    /// Writers need the key lock; readers may run concurrently.
    /// </summary>
    public static class VectorSetOperations
    {
        #region Public-Members

        /// <summary>
        /// Default <c>VSIM</c> exploration factor (<c>VSET_DEFAULT_SEARCH_EF</c>).
        /// </summary>
        public static int DefaultSearchEf => 100;

        #endregion

        #region Public-Methods

        /// <summary>
        /// <c>VADD</c>.
        /// </summary>
        /// <param name="set">The set, or null for a missing key; on return the set to store (created when null).</param>
        /// <param name="request">Request.</param>
        /// <param name="seed">Seed for a newly created set's graph, or null.</param>
        /// <returns>True when the element is new.</returns>
        public static BooleanResult Add(ref VectorSet? set, VectorAddRequest request, int? seed = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            float[] vector = request.Vector;
            int dim = vector.Length;
            int reduce = request.ReduceDimension;

            if (set == null)
            {
                VectorSet created = new VectorSet(reduce != 0 ? reduce : dim, request.Quantization, request.M, reduce != 0 ? dim : 0, seed);
                if (created.Projection != null) vector = created.Projection.Apply(vector);
                bool added = created.Upsert(vector, request.Element, request.Attributes, request.Ef);
                set = created;
                return new BooleanResult { Value = added };
            }

            if (set.Quantization != request.Quantization) throw new CommandException(VectorSetErrors.QuantizationMismatch);
            if (set.M != request.M) throw new CommandException(VectorSetErrors.MMismatch);
            if ((set.Projection == null && set.Dimension != dim) || (set.Projection != null && set.Dimension != reduce))
            {
                throw new CommandException(VectorSetErrors.DimensionMismatch(dim, set.Dimension));
            }
            if (reduce != 0)
            {
                if (set.Projection == null) throw new CommandException(VectorSetErrors.ProjectionOnSetWithout);
                if (reduce != set.Dimension) throw new CommandException(VectorSetErrors.ProjectionDimensionMismatch);
            }
            if (set.Projection != null)
            {
                if (dim != set.Projection.InputDimension) throw new CommandException(VectorSetErrors.ProjectionInputMismatch(dim, set.Projection.InputDimension));
                vector = set.Projection.Apply(vector);
            }

            bool isNew = set.Upsert(vector, request.Element, request.Attributes, request.Ef);
            return new BooleanResult { Value = isNew };
        }

        /// <summary>
        /// <c>VREM</c>.
        /// </summary>
        /// <param name="set">The set or null; set to null when its last element is removed (delete the key).</param>
        /// <param name="request">Request.</param>
        /// <returns>True when the element was removed.</returns>
        public static BooleanResult Remove(ref VectorSet? set, VectorElementRequest request)
        {
            if (set == null) return new BooleanResult { Value = false };
            bool removed = set.Remove(request.Element);
            if (removed && set.Count == 0) set = null;
            return new BooleanResult { Value = removed };
        }

        /// <summary>
        /// <c>VSIM</c>, raising the request's deferred argument errors in Redis's order.
        /// </summary>
        /// <param name="set">The set or null.</param>
        /// <param name="request">Request.</param>
        /// <param name="exactScanThreshold">Sets with fewer elements are searched exactly (Durable
        /// <c>Storage.VectorExactScanThreshold</c>; 0 for Redis's behavior).</param>
        /// <returns>Result.</returns>
        public static VectorSimilarityResult Similarity(VectorSet? set, VectorSimilarityRequest request, int exactScanThreshold = 0)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            VectorSimilarityResult result = new VectorSimilarityResult();
            if (set == null) return result;
            result.Exists = true;

            float[] query = QueryVector(set, request);
            List<HnswSearchHit> hits = Search(set, query, request, exactScanThreshold);
            Collect(hits, request, result);
            return result;
        }

        /// <summary>
        /// The query vector of a <c>VSIM</c> request (the <c>ELE</c> element's reported vector, or the given vector
        /// projected when the set uses <c>REDUCE</c>), raising the request's errors in Redis's order: element
        /// missing, invalid vector specification, projection input mismatch, dimension mismatch, option error.
        /// </summary>
        /// <param name="set">The set.</param>
        /// <param name="request">Request.</param>
        /// <returns>Query vector of the set's dimension.</returns>
        public static float[] QueryVector(VectorSet set, VectorSimilarityRequest request)
        {
            if (set == null) throw new ArgumentNullException(nameof(set));
            float[] vector;
            if (request.Element != null)
            {
                HnswNode? node;
                if (!set.TryGet(request.Element, out node) || node == null) throw new CommandException(VectorSetErrors.ElementNotFound);
                vector = set.Graph.GetVector(node);
            }
            else
            {
                if (request.VectorSpecificationError != null || request.Vector == null)
                {
                    throw new CommandException(request.VectorSpecificationError ?? VectorSetErrors.InvalidVectorSpecification);
                }
                vector = request.Vector;
                if (set.Projection != null && vector.Length != set.Dimension)
                {
                    if (vector.Length != set.Projection.InputDimension)
                    {
                        throw new CommandException(VectorSetErrors.ProjectionInputMismatch(vector.Length, set.Projection.InputDimension));
                    }
                    vector = set.Projection.Apply(vector);
                }
            }
            if (vector.Length != set.Dimension) throw new CommandException(VectorSetErrors.DimensionMismatch(vector.Length, set.Dimension));
            if (request.OptionError != null) throw new CommandException(request.OptionError);
            return vector;
        }

        /// <summary>
        /// The <c>EF</c> a <c>VSIM</c> request searches with: the given value or 100, raised to <c>COUNT</c>, capped at
        /// the set size.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="size">Set size.</param>
        /// <returns>EF.</returns>
        public static int EffectiveEf(VectorSimilarityRequest request, long size)
        {
            ulong ef = request.Ef == 0 ? (ulong)DefaultSearchEf : (ulong)request.Ef;
            ulong count = (ulong)request.Count;
            if (count > ef) ef = count;
            if (ef > (ulong)size) ef = (ulong)size;
            return (int)Math.Min(ef, (ulong)Int32.MaxValue);
        }

        /// <summary>
        /// <c>VCARD</c>.
        /// </summary>
        /// <param name="set">The set or null.</param>
        /// <returns>Count.</returns>
        public static CountResult Cardinality(VectorSet? set)
        {
            return new CountResult { Count = set != null ? set.Count : 0 };
        }

        /// <summary>
        /// <c>VDIM</c>.
        /// </summary>
        /// <param name="set">The set or null.</param>
        /// <returns>Dimension.</returns>
        public static CountResult Dimension(VectorSet? set)
        {
            if (set == null) throw new CommandException(VectorSetErrors.KeyDoesNotExist);
            return new CountResult { Count = set.Dimension };
        }

        /// <summary>
        /// <c>VEMB</c>.
        /// </summary>
        /// <param name="set">The set or null.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static VectorEmbeddingResult Embedding(VectorSet? set, VectorEmbeddingRequest request)
        {
            VectorEmbeddingResult result = new VectorEmbeddingResult();
            HnswNode? node;
            if (set == null || !set.TryGet(request.Element, out node) || node == null) return result;
            result.Exists = true;
            result.Quantization = set.Quantization;
            if (request.Raw)
            {
                result.RawBytes = node.Vector;
                result.L2 = node.L2;
                result.Range = node.QuantsRange;
            }
            else
            {
                result.Values = set.Graph.GetVector(node);
            }
            return result;
        }

        /// <summary>
        /// <c>VGETATTR</c>.
        /// </summary>
        /// <param name="set">The set or null.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static VectorAttributeResult GetAttribute(VectorSet? set, VectorElementRequest request)
        {
            VectorAttributeResult result = new VectorAttributeResult();
            HnswNode? node;
            if (set == null || !set.TryGet(request.Element, out node) || node == null) return result;
            result.Attributes = node.Attributes;
            return result;
        }

        /// <summary>
        /// <c>VSETATTR</c>.
        /// </summary>
        /// <param name="set">The set or null.</param>
        /// <param name="request">Request.</param>
        /// <returns>True when the element exists (and was updated).</returns>
        public static BooleanResult SetAttribute(VectorSet? set, VectorSetAttributeRequest request)
        {
            if (set == null) return new BooleanResult { Value = false };
            return new BooleanResult { Value = set.SetAttributes(request.Element, request.Attributes) };
        }

        /// <summary>
        /// <c>VINFO</c>.
        /// </summary>
        /// <param name="set">The set or null.</param>
        /// <returns>Result.</returns>
        public static VectorInfoResult Info(VectorSet? set)
        {
            VectorInfoResult result = new VectorInfoResult();
            if (set == null) return result;
            result.Exists = true;
            result.Quantization = set.Quantization;
            result.M = set.M;
            result.Dimension = set.Dimension;
            result.ProjectionInputDimension = set.ProjectionInputDimension;
            result.Size = set.Count;
            result.MaxLevel = set.Graph.MaxLevel;
            result.AttributesCount = set.AttributeCount;
            result.Uid = set.Uid;
            result.MaxNodeUid = (long)set.Graph.LastId;
            return result;
        }

        /// <summary>
        /// <c>VLINKS</c>.
        /// </summary>
        /// <param name="set">The set or null.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static VectorLinksResult Links(VectorSet? set, VectorLinksRequest request)
        {
            VectorLinksResult result = new VectorLinksResult();
            HnswNode? node;
            if (set == null || !set.TryGet(request.Element, out node) || node == null) return result;
            result.Exists = true;
            for (int level = node.Level; level >= 0; level--)
            {
                HnswLayer layer = node.Layers[level];
                List<VectorSimilarityItem> items = new List<VectorSimilarityItem>(layer.NumLinks);
                for (int j = 0; j < layer.NumLinks; j++)
                {
                    HnswNode link = layer.Links[j];
                    VectorSimilarityItem item = new VectorSimilarityItem { Element = link.Element };
                    if (request.WithScores) item.Score = VectorQuantizer.LinkSimilarity(set.Graph.Distance(node, link));
                    items.Add(item);
                }
                result.Levels.Add(items);
            }
            return result;
        }

        /// <summary>
        /// <c>VRANDMEMBER</c>, picking elements as Redis does: random walks for one element, for repeated elements
        /// (negative count), and for distinct elements up to 20% of the set; above that, a walk along the node list
        /// from a random start.
        /// </summary>
        /// <param name="set">The set or null.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static VectorElementsResult RandomMember(VectorSet? set, VectorRandomMemberRequest request)
        {
            VectorElementsResult result = new VectorElementsResult();
            if (set == null || set.Count == 0) return result;
            HnswGraph graph = set.Graph;

            if (!request.Count.HasValue)
            {
                HnswNode? one = graph.RandomNode();
                if (one != null) result.Elements.Add(one.Element);
                return result;
            }

            long count = request.Count.Value;
            if (count == 0) return result;
            bool duplicates = count < 0;
            long absCount = duplicates ? -count : count;
            long size = set.Count;
            if (!duplicates && absCount > size) absCount = size;

            if (duplicates)
            {
                if (absCount < 0 || absCount > size)
                {
                    List<byte[]> all = new List<byte[]>();
                    for (HnswNode? node = graph.Head; node != null; node = node.Next) all.Add(node.Element);
                    result.Draws = new RandomDraws<byte[]>(all, count);
                    return result;
                }
                for (long i = 0; i < absCount; i++) result.Elements.Add(graph.RandomNode()!.Element);
                return result;
            }

            if (absCount <= size * 0.2)
            {
                HashSet<byte[]> returned = new HashSet<byte[]>(ByteOrder.Instance);
                while (returned.Count < absCount)
                {
                    HnswNode node = graph.RandomNode()!;
                    if (returned.Add(node.Element)) result.Elements.Add(node.Element);
                }
                return result;
            }

            HnswNode? current = graph.RandomNode();
            for (long i = 0; i < absCount; i++)
            {
                if (current == null) current = graph.Head!;
                result.Elements.Add(current.Element);
                current = current.Next;
            }
            return result;
        }

        /// <summary>
        /// <c>VISMEMBER</c>.
        /// </summary>
        /// <param name="set">The set or null.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static BooleanResult IsMember(VectorSet? set, VectorElementRequest request)
        {
            return new BooleanResult { Value = set != null && set.Contains(request.Element) };
        }

        /// <summary>
        /// <c>VRANGE</c>.
        /// </summary>
        /// <param name="set">The set or null.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static VectorElementsResult Range(VectorSet? set, VectorRangeRequest request)
        {
            VectorElementsResult result = new VectorElementsResult();
            if (set == null) return result;
            foreach (byte[] e in set.ElementsFrom(request.Start, request.StartInclusive))
            {
                if (request.Count >= 0 && result.Elements.Count >= request.Count) break;
                if (!InEndRange(e, request.End, request.EndInclusive)) break;
                result.Elements.Add(e);
            }
            return result;
        }

        /// <summary>
        /// Whether an element is within a <c>VRANGE</c> end bound.
        /// </summary>
        /// <param name="element">Element.</param>
        /// <param name="end">End element, or null for <c>+</c>.</param>
        /// <param name="inclusive">Inclusive bound.</param>
        /// <returns>True when in range.</returns>
        public static bool InEndRange(byte[] element, byte[]? end, bool inclusive)
        {
            if (end == null) return true;
            int cmp = ByteOrder.CompareBytes(element, end);
            return inclusive ? cmp <= 0 : cmp < 0;
        }

        #endregion

        #region Private-Methods

        private static List<HnswSearchHit> Search(VectorSet set, float[] query, VectorSimilarityRequest request, int exactScanThreshold)
        {
            int ef = EffectiveEf(request, set.Count);
            VectorFilterExpression? filter = request.Filter;
            Func<HnswNode, bool>? predicate = null;
            if (filter != null) predicate = n => filter.Matches(n.Attributes);

            if (request.Truth || set.Count < exactScanThreshold) return set.Graph.GroundTruth(query, ef, predicate);
            if (predicate == null) return set.Graph.Search(query, ef, null, 0);
            return set.Graph.Search(query, ef, predicate, FilterEf(request));
        }

        /// <summary>
        /// The filtered search effort: <c>FILTER-EF</c> or <c>COUNT * 100</c>, truncated to 32 bits as Redis passes it.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>Most candidates to evaluate (0 for no limit).</returns>
        internal static uint FilterEf(VectorSimilarityRequest request)
        {
            long filterEf = request.FilterEf;
            if (filterEf == 0) filterEf = unchecked(request.Count * 100);
            return unchecked((uint)(ulong)filterEf);
        }

        internal static void Collect(List<HnswSearchHit> hits, VectorSimilarityRequest request, VectorSimilarityResult result)
        {
            float epsilon = (float)request.Epsilon;
            for (int i = 0; i < hits.Count && (ulong)i < (ulong)request.Count; i++)
            {
                HnswSearchHit hit = hits[i];
                if (hit.Distance / 2 > epsilon) break;
                VectorSimilarityItem item = new VectorSimilarityItem { Element = hit.Node.Element };
                if (request.WithScores) item.Score = hit.Score;
                if (request.WithAttributes) item.Attributes = hit.Node.Attributes;
                result.Items.Add(item);
            }
        }

        #endregion
    }
}
