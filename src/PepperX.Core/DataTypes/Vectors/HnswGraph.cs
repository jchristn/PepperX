namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;

    /// <summary>
    /// The HNSW proximity graph of a vector set, a port of Redis 8.12.1's <c>hnsw.c</c>: bidirectional links only,
    /// <c>2 * M</c> links at layer 0 and <c>M</c> above, levels drawn with probability 0.25 per level (at most 16
    /// levels), Redis's neighbor selection with its diversity check and three aggressiveness levels, true deletion
    /// that relinks the deleted node's neighbors among themselves, and search with <c>EF</c>, an optional filter with a
    /// bounded effort, and an exact linear scan (<c>TRUTH</c>).
    /// <para>
    /// Levels and random members use a pseudo-random generator, as Redis does (<c>rand()</c>), so the graph's shape
    /// differs from run to run and from Redis; search results are approximate exactly as in Redis. On a connected
    /// graph searched with <c>EF</c> at least the node count, and with <see cref="GroundTruth"/>, results are exact
    /// and deterministic, including the order of equal distances (the scan runs over the node list newest first, and the queue places later equal distances nearer, so ties come out oldest first).
    /// </para>
    /// <para>
    /// Thread safety: any number of concurrent readers (searches, random members, link reads) is safe; writers
    /// (insert, delete) need exclusive access, which the engines provide with the key lock.
    /// </para>
    /// </summary>
    public sealed class HnswGraph
    {
        #region Public-Members

        /// <summary>
        /// Redis's default M (<c>HNSW_DEFAULT_M</c>).
        /// </summary>
        public static int DefaultM => 16;

        /// <summary>
        /// Smallest M <c>VADD ... M</c> accepts (<c>HNSW_MIN_M</c>).
        /// </summary>
        public static int MinM => 4;

        /// <summary>
        /// Largest M <c>VADD ... M</c> accepts (<c>HNSW_MAX_M</c>).
        /// </summary>
        public static int MaxM => 4096;

        /// <summary>
        /// Number of levels a node may reach (<c>HNSW_MAX_LEVEL</c>).
        /// </summary>
        public static int MaxLevels => 16;

        /// <summary>
        /// Default build exploration factor (<c>HNSW_EF_C</c>, also used to relink after deletions).
        /// </summary>
        public static int DefaultEfConstruction => 200;

        /// <summary>
        /// Capacity of the candidate queue during a layer search (<c>HNSW_MAX_CANDIDATES</c>).
        /// </summary>
        public static int MaxCandidates => 256;

        /// <summary>
        /// M: links per node on layers above 0 (twice that on layer 0).
        /// </summary>
        public int M { get; }

        /// <summary>
        /// Vector dimension.
        /// </summary>
        public int Dimension { get; }

        /// <summary>
        /// Quantization.
        /// </summary>
        public VectorQuantizationEnum Quantization { get; }

        /// <summary>
        /// Highest level in the graph (the entry point's level; <c>VINFO max-level</c>).
        /// </summary>
        public int MaxLevel { get; private set; }

        /// <summary>
        /// Entry point, or null when empty.
        /// </summary>
        public HnswNode? EntryPoint { get; private set; }

        /// <summary>
        /// Number of nodes.
        /// </summary>
        public long Count { get; private set; }

        /// <summary>
        /// Largest node id given out (<c>VINFO hnsw-max-node-uid</c>).
        /// </summary>
        public ulong LastId { get; private set; }

        /// <summary>
        /// Newest node; <see cref="Nodes"/> walks from here to the oldest.
        /// </summary>
        public HnswNode? Head { get; private set; }

        /// <summary>
        /// Incremented on deletions and entry point changes (Redis's optimistic-insert version).
        /// </summary>
        public long Version { get; private set; }

        /// <summary>
        /// Directed links in the graph (each bidirectional link counts twice), for memory accounting.
        /// </summary>
        public long LinkCount { get; private set; }

        /// <summary>
        /// Bytes of one stored vector.
        /// </summary>
        public int QuantBytes => VectorQuantizer.QuantBytes(Quantization, Dimension);

        /// <summary>
        /// Nodes from newest to oldest (Redis's node list order, the order <c>TRUTH</c> scans).
        /// </summary>
        public IEnumerable<HnswNode> Nodes
        {
            get
            {
                HnswNode? n = Head;
                while (n != null)
                {
                    HnswNode? next = n.Next;
                    yield return n;
                    n = next;
                }
            }
        }

        #endregion

        #region Private-Members

        private readonly object _RandomLock = new object();
        private readonly Random _Random;
        private readonly Stack<int> _FreeSlots = new Stack<int>();
        private readonly ConcurrentBag<HnswVisitMarks> _MarksPool = new ConcurrentBag<HnswVisitMarks>();
        private int _SlotCount = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create an empty graph (Redis <c>hnsw_new</c>).
        /// </summary>
        /// <param name="dimension">Vector dimension (at least 1).</param>
        /// <param name="quantization">Quantization.</param>
        /// <param name="m">M; 0 means <see cref="DefaultM"/>, values above <see cref="MaxM"/> are capped.</param>
        /// <param name="seed">Seed for levels and random members, or null for a random seed.</param>
        public HnswGraph(int dimension, VectorQuantizationEnum quantization, int m, int? seed = null)
        {
            if (dimension < 1) throw new ArgumentOutOfRangeException(nameof(dimension));
            if (m < 0) throw new ArgumentOutOfRangeException(nameof(m));
            if (m == 0) m = DefaultM;
            else if (m > MaxM) m = MaxM;
            M = m;
            Dimension = dimension;
            Quantization = quantization;
            _Random = seed.HasValue ? new Random(seed.Value) : new Random();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Insert a vector (Redis <c>hnsw_insert</c>): normalize a copy, quantize it, draw a level, and link the
        /// node with neighbors found using <paramref name="ef"/>.
        /// </summary>
        /// <param name="vector">Vector of <see cref="Dimension"/> components (not modified).</param>
        /// <param name="element">Element.</param>
        /// <param name="attributes">Attributes or null.</param>
        /// <param name="ef">Build exploration factor (<c>VADD ... EF</c>, default 200).</param>
        /// <returns>The new node.</returns>
        public HnswNode Insert(ReadOnlySpan<float> vector, byte[] element, byte[]? attributes, int ef)
        {
            if (vector.Length != Dimension) throw new ArgumentException("The vector does not have the graph's dimension.", nameof(vector));
            if (element == null) throw new ArgumentNullException(nameof(element));
            float[] normalized = vector.ToArray();
            float l2 = VectorQuantizer.Normalize(normalized);
            float range;
            byte[] quants = VectorQuantizer.Quantize(Quantization, normalized, out range);
            HnswNode node = new HnswNode(++LastId, RandomLevel(), quants, l2, range, element, attributes, M);
            Link(node, ef);
            return node;
        }

        /// <summary>
        /// Insert an already normalized and quantized vector (Redis's <c>qvector</c> insert path), for rebuilding a
        /// graph from stored rows or a snapshot without accumulating quantization error.
        /// </summary>
        /// <param name="quants">Stored vector bytes (<see cref="QuantBytes"/> long).</param>
        /// <param name="l2">L2 norm to report the vector with.</param>
        /// <param name="range">Q8 range.</param>
        /// <param name="id">Node id to keep, or 0 to assign the next one.</param>
        /// <param name="element">Element.</param>
        /// <param name="attributes">Attributes or null.</param>
        /// <param name="ef">Build exploration factor.</param>
        /// <returns>The new node.</returns>
        public HnswNode InsertQuantized(byte[] quants, float l2, float range, ulong id, byte[] element, byte[]? attributes, int ef)
        {
            return InsertQuantized(quants, l2, range, id, -1, element, attributes, ef);
        }

        /// <summary>
        /// Insert an already normalized and quantized vector at a given level (a node restored from a <c>DUMP</c>
        /// payload or a live graph keeps its level, so the rebuilt graph links as the original did).
        /// </summary>
        /// <param name="quants">Stored vector bytes (<see cref="QuantBytes"/> long).</param>
        /// <param name="l2">L2 norm to report the vector with.</param>
        /// <param name="range">Q8 range.</param>
        /// <param name="id">Node id to keep, or 0 to assign the next one.</param>
        /// <param name="level">Level (0 to <see cref="MaxLevels"/> - 1), or -1 to draw one.</param>
        /// <param name="element">Element.</param>
        /// <param name="attributes">Attributes or null.</param>
        /// <param name="ef">Build exploration factor.</param>
        /// <returns>The new node.</returns>
        public HnswNode InsertQuantized(byte[] quants, float l2, float range, ulong id, int level, byte[] element, byte[]? attributes, int ef)
        {
            if (level >= MaxLevels) throw new ArgumentOutOfRangeException(nameof(level));
            if (quants == null) throw new ArgumentNullException(nameof(quants));
            if (quants.Length != QuantBytes) throw new ArgumentException("The stored vector has the wrong length for the graph.", nameof(quants));
            if (element == null) throw new ArgumentNullException(nameof(element));
            if (id == 0) id = ++LastId;
            else if (id > LastId) LastId = id;
            HnswNode node = new HnswNode(id, level < 0 ? RandomLevel() : level, (byte[])quants.Clone(), l2, range, element, attributes, M);
            Link(node, ef);
            return node;
        }

        /// <summary>
        /// Delete a node and relink its former neighbors (Redis <c>hnsw_delete_node</c>).
        /// </summary>
        /// <param name="node">Node in this graph.</param>
        public void Delete(HnswNode node)
        {
            if (node == null) throw new ArgumentNullException(nameof(node));
            if (node.Slot < 0) throw new InvalidOperationException("The node is not in a graph.");
            Unlink(node);
            for (int j = 0; j <= node.Level; j++)
            {
                HnswLayer layer = node.Layers[j];
                HnswNode[] orphans = new HnswNode[layer.NumLinks];
                Array.Copy(layer.Links, orphans, layer.NumLinks);
                ReconnectNodes(orphans, j);
            }
        }

        /// <summary>
        /// Approximate nearest neighbors (Redis <c>hnsw_search_with_filter</c>): descend greedily to layer 1, then
        /// search layer 0 keeping <paramref name="k"/> results.
        /// </summary>
        /// <param name="query">Query vector (not normalized; normalized and quantized here like Redis's query).</param>
        /// <param name="k">Results to keep (the effective <c>EF</c>).</param>
        /// <param name="filter">Filter over nodes, or null.</param>
        /// <param name="maxCandidates">With a filter, the most candidates to evaluate (0 for no limit).</param>
        /// <returns>Hits, nearest first.</returns>
        public List<HnswSearchHit> Search(ReadOnlySpan<float> query, int k, Func<HnswNode, bool>? filter, uint maxCandidates)
        {
            List<HnswSearchHit> hits = new List<HnswSearchHit>();
            if (k <= 0 || EntryPoint == null) return hits;
            HnswNode q = CreateQueryNode(query);

            HnswNode current = EntryPoint;
            for (int lc = MaxLevel; lc > 0; lc--)
            {
                HnswPriorityQueue r = SearchLayer(q, current, 1, lc, null, 0);
                if (r.Count > 0) current = r.NodeAt(0);
            }

            HnswPriorityQueue results = SearchLayer(q, current, k, 0, filter, maxCandidates);
            int found = Math.Min(k, results.Count);
            for (int i = 0; i < found; i++) hits.Add(new HnswSearchHit(results.NodeAt(i), results.DistanceAt(i)));
            return hits;
        }

        /// <summary>
        /// Exact nearest neighbors by a linear scan of every node, newest first (Redis
        /// <c>hnsw_ground_truth_with_filter</c>, <c>VSIM ... TRUTH</c>).
        /// </summary>
        /// <param name="query">Query vector (not normalized).</param>
        /// <param name="k">Results to keep.</param>
        /// <param name="filter">Filter over nodes, or null.</param>
        /// <returns>Hits, nearest first.</returns>
        public List<HnswSearchHit> GroundTruth(ReadOnlySpan<float> query, int k, Func<HnswNode, bool>? filter)
        {
            List<HnswSearchHit> hits = new List<HnswSearchHit>();
            if (k <= 0) return hits;
            HnswNode q = CreateQueryNode(query);
            HnswPriorityQueue results = new HnswPriorityQueue(k);
            for (HnswNode? n = Head; n != null; n = n.Next)
            {
                if (filter != null && !filter(n)) continue;
                results.Push(n, Distance(q, n));
            }
            int found = Math.Min(k, results.Count);
            for (int i = 0; i < found; i++) hits.Add(new HnswSearchHit(results.NodeAt(i), results.DistanceAt(i)));
            return hits;
        }

        /// <summary>
        /// A random node by a random walk from the entry point (Redis <c>hnsw_random_node</c>): a random path down to
        /// layer 0, then about <c>3 * log2(N + 1)</c> random steps there.
        /// </summary>
        /// <returns>Node, or null when empty.</returns>
        public HnswNode? RandomNode()
        {
            if (Count == 0 || EntryPoint == null) return null;
            HnswNode current = EntryPoint;
            for (int level = MaxLevel; level > 0; level--)
            {
                if (current.Level < level || current.Layers[level].NumLinks == 0) continue;
                current = current.Layers[level].Links[NextRandom() % current.Layers[level].NumLinks];
            }

            double logN = Math.Log2(Count + 1);
            uint walks = (uint)(logN * 3);
            walks += (uint)(NextRandom() & 1);
            for (uint i = 0; i < walks; i++)
            {
                if (current.Layers[0].NumLinks == 0) return current;
                current = current.Layers[0].Links[NextRandom() % current.Layers[0].NumLinks];
            }
            return current;
        }

        /// <summary>
        /// The vector Redis reports for a node (dequantized and de-normalized).
        /// </summary>
        /// <param name="node">Node.</param>
        /// <returns>Vector.</returns>
        public float[] GetVector(HnswNode node)
        {
            if (node == null) throw new ArgumentNullException(nameof(node));
            return VectorQuantizer.Dequantize(Quantization, Dimension, node.Vector, node.L2, node.QuantsRange);
        }

        /// <summary>
        /// Distance between two nodes of this graph (Redis <c>hnsw_distance</c>).
        /// </summary>
        /// <param name="a">First node.</param>
        /// <param name="b">Second node.</param>
        /// <returns>Distance.</returns>
        public float Distance(HnswNode a, HnswNode b)
        {
            return VectorQuantizer.Distance(Quantization, Dimension, a.Vector, a.QuantsRange, b.Vector, b.QuantsRange);
        }

        /// <summary>
        /// Draw a level as Redis does: each extra level with probability 0.25, at most <see cref="MaxLevels"/> - 1.
        /// </summary>
        /// <returns>Level.</returns>
        public int RandomLevel()
        {
            const int threshold = 536870911;
            int level = 0;
            while (NextRandom() < threshold && level < MaxLevels - 1) level++;
            return level;
        }

        #endregion

        #region Private-Methods

        private int NextRandom()
        {
            lock (_RandomLock)
            {
                return _Random.Next();
            }
        }

        private HnswNode CreateQueryNode(ReadOnlySpan<float> query)
        {
            if (query.Length != Dimension) throw new ArgumentException("The query does not have the graph's dimension.", nameof(query));
            float[] normalized = query.ToArray();
            VectorQuantizer.Normalize(normalized);
            float range;
            byte[] quants = VectorQuantizer.Quantize(Quantization, normalized, out range);
            return new HnswNode(quants, range);
        }

        private void Link(HnswNode node, int ef)
        {
            if (ef < 1) ef = DefaultEfConstruction;
            HnswPriorityQueue?[] queues = new HnswPriorityQueue?[node.Level + 1];

            // Prepare: find the entry point on the new node's top layer, then candidates on each of its layers.
            HnswNode? current = EntryPoint;
            if (current != null)
            {
                for (int lc = MaxLevel; lc > node.Level; lc--)
                {
                    HnswPriorityQueue r = SearchLayer(node, current, 1, lc, null, 0);
                    if (r.Count > 0) current = r.NodeAt(0);
                }
                for (int lc = Math.Min(node.Level, MaxLevel); lc >= 0; lc--)
                {
                    HnswPriorityQueue candidates = SearchLayer(node, current, ef, lc, null, 0);
                    if (candidates.Count > 0) current = candidates.NodeAt(0);
                    queues[lc] = candidates;
                }
            }

            // Commit.
            if (EntryPoint == null)
            {
                Version++;
                EntryPoint = node;
                MaxLevel = node.Level;
                AddNode(node);
                return;
            }

            for (int lc = Math.Min(node.Level, MaxLevel); lc >= 0; lc--)
            {
                HnswPriorityQueue? q = queues[lc];
                if (q == null) continue;
                SelectNeighbors(q, node, lc, M, 0);
                if (lc == 0 && node.Layers[0].NumLinks < M / 2)
                {
                    SelectNeighbors(q, node, lc, M, 1);
                    if (node.Layers[0].NumLinks < M / 4) SelectNeighbors(q, node, lc, M / 4, 2);
                }
            }

            if (node.Level > MaxLevel)
            {
                Version++;
                EntryPoint = node;
                MaxLevel = node.Level;
            }
            AddNode(node);
        }

        private void AddNode(HnswNode node)
        {
            node.Next = Head;
            node.Prev = null;
            if (Head != null) Head.Prev = node;
            Head = node;
            Count++;
            node.Slot = _FreeSlots.Count > 0 ? _FreeSlots.Pop() : _SlotCount++;
        }

        private HnswPriorityQueue SearchLayer(HnswNode query, HnswNode entry, int ef, int layer, Func<HnswNode, bool>? filter, uint maxCandidates)
        {
            HnswVisitMarks? marks;
            if (!_MarksPool.TryTake(out marks)) marks = new HnswVisitMarks();
            try
            {
                marks.Begin(_SlotCount);
                HnswPriorityQueue candidates = new HnswPriorityQueue(MaxCandidates);
                HnswPriorityQueue results = new HnswPriorityQueue(ef);
                uint evaluated = 1;

                float dist = Distance(query, entry);
                candidates.Push(entry, dist);
                if (filter == null || filter(entry)) results.Push(entry, dist);
                marks.Visit(entry);

                while (candidates.Count > 0)
                {
                    if (filter != null && maxCandidates != 0 && evaluated >= maxCandidates) break;

                    float currentDistance;
                    HnswNode current = candidates.Pop(out currentDistance)!;
                    evaluated++;

                    float furthest = results.MaxDistance();
                    if (results.Count >= ef && currentDistance > furthest) break;

                    if (current.Level < layer) continue;
                    HnswLayer l = current.Layers[layer];
                    for (int i = 0; i < l.NumLinks; i++)
                    {
                        HnswNode neighbor = l.Links[i];
                        if (!marks.Visit(neighbor)) continue;
                        float nd = Distance(query, neighbor);

                        furthest = results.MaxDistance();
                        if (filter == null)
                        {
                            if (nd < furthest || results.Count < ef)
                            {
                                candidates.Push(neighbor, nd);
                                results.Push(neighbor, nd);
                            }
                        }
                        else
                        {
                            if (nd < furthest || candidates.Count < ef) candidates.Push(neighbor, nd);
                            if (filter(neighbor))
                            {
                                if (nd < furthest || results.Count < ef) results.Push(neighbor, nd);
                            }
                        }
                    }
                }
                return results;
            }
            finally
            {
                _MarksPool.Add(marks);
            }
        }

        private void UpdateWorst(HnswNode node, int layer)
        {
            HnswLayer l = node.Layers[layer];
            float worstDist = 0;
            int worstIdx = 0;
            for (int i = 0; i < l.NumLinks; i++)
            {
                float dist = Distance(node, l.Links[i]);
                if (dist > worstDist)
                {
                    worstDist = dist;
                    worstIdx = i;
                }
            }
            l.WorstDistance = worstDist;
            l.WorstIndex = worstIdx;
        }

        private static void UpdateWorstOnAdd(HnswNode node, int layer, int addedIndex, float distance)
        {
            HnswLayer l = node.Layers[layer];
            if (l.NumLinks == 1 || distance > l.WorstDistance)
            {
                l.WorstDistance = distance;
                l.WorstIndex = addedIndex;
            }
        }

        private void UpdateWorstOnRemove(HnswNode node, int layer, int removedIndex)
        {
            HnswLayer l = node.Layers[layer];
            if (l.NumLinks == 0)
            {
                l.WorstDistance = 0;
                l.WorstIndex = 0;
            }
            else if (removedIndex == l.WorstIndex)
            {
                UpdateWorst(node, layer);
            }
            else if (removedIndex < l.WorstIndex)
            {
                l.WorstIndex--;
            }
        }

        private void AppendLink(HnswNode node, int layer, HnswNode target, float distance)
        {
            HnswLayer l = node.Layers[layer];
            int n = l.NumLinks;
            l.Links[n] = target;
            l.NumLinks++;
            LinkCount++;
            UpdateWorstOnAdd(node, layer, n, distance);
        }

        private bool RemoveLink(HnswNode node, int layer, HnswNode target)
        {
            HnswLayer l = node.Layers[layer];
            for (int j = 0; j < l.NumLinks; j++)
            {
                if (!ReferenceEquals(l.Links[j], target)) continue;
                Array.Copy(l.Links, j + 1, l.Links, j, l.NumLinks - j - 1);
                l.NumLinks--;
                l.Links[l.NumLinks] = null!;
                LinkCount--;
                UpdateWorstOnRemove(node, layer, j);
                return true;
            }
            return false;
        }

        private void SelectNeighbors(HnswPriorityQueue candidates, HnswNode newNode, int layer, int requiredLinks, int aggressive)
        {
            HnswLayer nl = newNode.Layers[layer];
            for (int i = 0; i < candidates.Count; i++)
            {
                HnswNode neighbor = candidates.NodeAt(i);
                if (ReferenceEquals(neighbor, newNode)) continue;
                float dist = candidates.DistanceAt(i);

                if (nl.NumLinks >= nl.MaxLinks || nl.NumLinks >= requiredLinks) return;

                if (aggressive != 0)
                {
                    bool duplicated = false;
                    for (int j = 0; j < nl.NumLinks; j++)
                    {
                        if (ReferenceEquals(nl.Links[j], neighbor))
                        {
                            duplicated = true;
                            break;
                        }
                    }
                    if (duplicated) continue;
                }
                else
                {
                    bool diversityFailed = false;
                    for (int j = 0; j < nl.NumLinks; j++)
                    {
                        if (Distance(neighbor, nl.Links[j]) < dist)
                        {
                            diversityFailed = true;
                            break;
                        }
                    }
                    if (diversityFailed) continue;
                }

                HnswLayer cl = neighbor.Layers[layer];
                if (cl.NumLinks < cl.MaxLinks)
                {
                    AppendLink(neighbor, layer, newNode, dist);
                    AppendLink(newNode, layer, neighbor, dist);
                    continue;
                }

                // The candidate is full: replace its worst link if allowed.
                if (aggressive == 0 && dist >= cl.WorstDistance) continue;

                HnswNode worstNode = cl.Links[cl.WorstIndex];
                if (aggressive == 0 && worstNode.Layers[layer].NumLinks <= M / 2) continue;
                else if (aggressive == 1 && worstNode.Layers[layer].NumLinks <= M / 4) continue;

                if (aggressive == 2 && worstNode.Layers[layer].NumLinks <= M / 4)
                {
                    HnswNode? drop = null;
                    int dropIdx = 0;
                    float maxDist = 0;
                    for (int j = 0; j < cl.NumLinks; j++)
                    {
                        HnswNode toDrop = cl.Links[j];
                        if (toDrop.Layers[layer].NumLinks <= M / 4) continue;
                        float linkDist = Distance(neighbor, toDrop);
                        if (drop == null || linkDist > maxDist)
                        {
                            drop = toDrop;
                            maxDist = linkDist;
                            dropIdx = j;
                        }
                    }

                    if (drop != null)
                    {
                        worstNode = drop;
                        cl.WorstDistance = maxDist;
                        cl.WorstIndex = dropIdx;
                    }
                    else
                    {
                        int limit = layer == 0 ? M * 3 : M * 2;
                        if (cl.MaxLinks >= limit) continue;
                        HnswNode[] grown = new HnswNode[cl.MaxLinks + 1];
                        Array.Copy(cl.Links, grown, cl.NumLinks);
                        cl.Links = grown;
                        cl.MaxLinks = cl.MaxLinks + 1;
                        AppendLink(neighbor, layer, newNode, dist);
                        AppendLink(newNode, layer, neighbor, dist);
                        continue;
                    }
                }

                // Drop the candidate's worst link (both directions) and link the new node in its place.
                RemoveLink(worstNode, layer, neighbor);
                cl.Links[cl.WorstIndex] = newNode;
                UpdateWorst(neighbor, layer);
                AppendLink(newNode, layer, neighbor, dist);
            }
        }

        private void ReconnectNodes(HnswNode[] nodes, int layer)
        {
            int count = nodes.Length;
            if (count <= 0) return;

            float[] distances = new float[count * count];
            for (int i = 0; i < count; i++)
            {
                distances[i * count + i] = 0;
                for (int j = i + 1; j < count; j++)
                {
                    float dist = Distance(nodes[i], nodes[j]);
                    distances[i * count + j] = dist;
                    distances[j * count + i] = dist;
                }
            }

            float[] rowAvgs = new float[count];
            for (int i = 0; i < count; i++)
            {
                float sum = 0;
                int valid = 0;
                for (int j = 0; j < count; j++)
                {
                    if (i == j) continue;
                    sum = sum + distances[i * count + j];
                    valid++;
                }
                rowAvgs[i] = valid != 0 ? sum / valid : 0;
            }

            const float w1 = 0.7f;
            const float w2 = 0.3f;
            float[] scores = new float[count * count];
            for (int i = 0; i < count; i++)
            {
                for (int j = 0; j < count; j++)
                {
                    if (i == j)
                    {
                        scores[i * count + j] = -1;
                        continue;
                    }
                    bool linked = false;
                    HnswLayer li = nodes[i].Layers[layer];
                    for (int k = 0; k < li.NumLinks; k++)
                    {
                        if (ReferenceEquals(li.Links[k], nodes[j]))
                        {
                            linked = true;
                            break;
                        }
                    }
                    if (linked)
                    {
                        scores[i * count + j] = -1;
                        continue;
                    }

                    float dist = distances[i * count + j];
                    float newAvgI = 0;
                    float newAvgJ = 0;
                    if (count > 2)
                    {
                        newAvgI = (rowAvgs[i] * (count - 1) - dist) / (count - 2);
                        newAvgJ = (rowAvgs[j] * (count - 1) - dist) / (count - 2);
                    }
                    scores[i * count + j] = w1 * (2 - dist) + w2 * ((newAvgI + newAvgJ) / 2);
                }
            }

            bool[] used = new bool[count];
            while (true)
            {
                float maxScore = -1;
                int bestI = -1;
                int bestJ = -1;
                for (int i = 0; i < count; i++)
                {
                    if (used[i]) continue;
                    if (nodes[i].Layers[layer].NumLinks >= nodes[i].Layers[layer].MaxLinks) continue;
                    for (int j = 0; j < count; j++)
                    {
                        if (i == j || used[j]) continue;
                        float score = scores[i * count + j];
                        if (score < 0) continue;
                        if (score > maxScore && nodes[j].Layers[layer].NumLinks < nodes[j].Layers[layer].MaxLinks)
                        {
                            maxScore = score;
                            bestI = i;
                            bestJ = j;
                        }
                    }
                }
                if (bestJ == -1) break;

                float d = distances[bestI * count + bestJ];
                AppendLink(nodes[bestI], layer, nodes[bestJ], d);
                AppendLink(nodes[bestJ], layer, nodes[bestI], d);
                used[bestI] = true;
                used[bestJ] = true;
            }

            for (int i = 0; i < count; i++)
            {
                if (used[i]) continue;
                HnswLayer li = nodes[i].Layers[layer];
                if (li.NumLinks >= li.MaxLinks) continue;

                HnswPriorityQueue local = new HnswPriorityQueue(count);
                for (int j = 0; j < count; j++)
                {
                    if (i != j && nodes[j].Layers[layer].NumLinks < nodes[j].Layers[layer].MaxLinks)
                    {
                        local.Push(nodes[j], distances[i * count + j]);
                    }
                }

                int wanted = li.NumLinks + 1;
                if (local.Count > 0) SelectNeighbors(local, nodes[i], layer, wanted, 1);

                if (li.NumLinks != wanted)
                {
                    HnswNode? current = EntryPoint;
                    if (current == null) continue;
                    for (int lc = MaxLevel; lc > layer; lc--)
                    {
                        HnswPriorityQueue r = SearchLayer(nodes[i], current, 1, lc, null, 0);
                        if (r.Count > 0) current = r.NodeAt(0);
                    }
                    HnswPriorityQueue broader = SearchLayer(nodes[i], current, DefaultEfConstruction, layer, null, 0);
                    int aggressiveness = li.NumLinks > M / 2 ? 1 : 2;
                    SelectNeighbors(broader, nodes[i], layer, wanted, aggressiveness);
                }
            }
        }

        private void Unlink(HnswNode node)
        {
            Version++;

            for (int level = 0; level <= node.Level; level++)
            {
                HnswLayer l = node.Layers[level];
                for (int i = 0; i < l.NumLinks; i++) RemoveLink(l.Links[i], level, node);
                LinkCount -= l.NumLinks;
            }

            if (node.Prev != null) node.Prev.Next = node.Next;
            else Head = node.Next;
            if (node.Next != null) node.Next.Prev = node.Prev;
            Count--;

            if (ReferenceEquals(node, EntryPoint))
            {
                EntryPoint = null;
                MaxLevel = 0;
                for (int level = node.Level; level >= 0; level--)
                {
                    if (node.Layers[level].NumLinks > 0)
                    {
                        EntryPoint = node.Layers[level].Links[0];
                        break;
                    }
                }
                if (EntryPoint == null)
                {
                    int newMax = 0;
                    for (HnswNode? current = Head; current != null; current = current.Next)
                    {
                        if (!ReferenceEquals(current, node) && current.Level >= newMax)
                        {
                            newMax = current.Level;
                            EntryPoint = current;
                        }
                    }
                }
                if (EntryPoint != null) MaxLevel = EntryPoint.Level;
            }

            node.Prev = null;
            node.Next = null;
            _FreeSlots.Push(node.Slot);
            node.Slot = -1;
        }

        #endregion
    }
}
