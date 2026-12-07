namespace PepperX.Core.DataTypes.Vectors
{
    /// <summary>
    /// Redis's bounded candidate queue (<c>pqueue</c> in <c>hnsw.c</c>): a sorted array with the farthest item first
    /// and the nearest last, keeping only the <c>capacity</c> nearest items. Ported exactly, including how ties are
    /// placed, because search results with equal distances come out in this order.
    /// </summary>
    internal sealed class HnswPriorityQueue
    {
        #region Internal-Members

        /// <summary>
        /// Items held.
        /// </summary>
        internal int Count { get; private set; }

        /// <summary>
        /// Capacity.
        /// </summary>
        internal int Capacity { get; }

        #endregion

        #region Private-Members

        private readonly HnswNode[] _Nodes;
        private readonly float[] _Distances;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="capacity">Capacity (at least 1).</param>
        internal HnswPriorityQueue(int capacity)
        {
            if (capacity < 1) capacity = 1;
            Capacity = capacity;
            _Nodes = new HnswNode[capacity];
            _Distances = new float[capacity];
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Insert an item (Redis <c>pq_push</c>).
        /// </summary>
        /// <param name="node">Node.</param>
        /// <param name="distance">Distance.</param>
        internal void Push(HnswNode node, float distance)
        {
            if (Count < Capacity)
            {
                int i = Count;
                while (i > 0 && _Distances[i - 1] < distance)
                {
                    _Nodes[i] = _Nodes[i - 1];
                    _Distances[i] = _Distances[i - 1];
                    i--;
                }
                _Nodes[i] = node;
                _Distances[i] = distance;
                Count++;
            }
            else
            {
                if (distance >= _Distances[0]) return;
                int i = 0;
                while (i < Capacity - 1 && _Distances[i + 1] > distance)
                {
                    _Nodes[i] = _Nodes[i + 1];
                    _Distances[i] = _Distances[i + 1];
                    i++;
                }
                _Nodes[i] = node;
                _Distances[i] = distance;
            }
        }

        /// <summary>
        /// Remove and return the nearest item (Redis <c>pq_pop</c>).
        /// </summary>
        /// <param name="distance">Its distance.</param>
        /// <returns>Node, or null when empty.</returns>
        internal HnswNode? Pop(out float distance)
        {
            distance = 0;
            if (Count == 0) return null;
            Count--;
            distance = _Distances[Count];
            HnswNode node = _Nodes[Count];
            _Nodes[Count] = null!;
            return node;
        }

        /// <summary>
        /// Distance of the farthest item, or infinity when empty (Redis <c>pq_max_distance</c>).
        /// </summary>
        /// <returns>Distance.</returns>
        internal float MaxDistance()
        {
            if (Count == 0) return float.PositiveInfinity;
            return _Distances[0];
        }

        /// <summary>
        /// The i-th nearest node (Redis <c>pq_get_node</c>).
        /// </summary>
        /// <param name="i">Index from the nearest (0).</param>
        /// <returns>Node.</returns>
        internal HnswNode NodeAt(int i)
        {
            return _Nodes[Count - (i + 1)];
        }

        /// <summary>
        /// The i-th nearest distance (Redis <c>pq_get_distance</c>).
        /// </summary>
        /// <param name="i">Index from the nearest (0).</param>
        /// <returns>Distance.</returns>
        internal float DistanceAt(int i)
        {
            return _Distances[Count - (i + 1)];
        }

        #endregion
    }
}
