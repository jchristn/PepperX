namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Keeps the first <c>N</c> hits of a query in Redis's default order (score descending, ties by document id
    /// ascending) in a bounded heap, so a query with <c>LIMIT</c> does not keep, sort, or allocate a hit for every
    /// match (PF6.3). The order is total (document ids are unique), so the kept hits and their order are exactly the
    /// first <c>N</c> of a full sort.
    /// </summary>
    internal sealed class SearchHitCollector
    {
        #region Internal-Members

        /// <summary>
        /// Most hits kept.
        /// </summary>
        internal int Capacity { get; }

        /// <summary>
        /// Hits currently kept.
        /// </summary>
        internal int Count => _Heap.Count;

        #endregion

        #region Private-Members

        // The worst kept hit is at the root, ready to be displaced by a better one.
        private static readonly IComparer<MemorySearchHit> _WorstFirst = Comparer<MemorySearchHit>.Create((a, b) => Compare(b, a));

        private readonly PriorityQueue<MemorySearchHit, MemorySearchHit> _Heap = new PriorityQueue<MemorySearchHit, MemorySearchHit>(_WorstFirst);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="capacity">Most hits kept (0 keeps none).</param>
        internal SearchHitCollector(int capacity)
        {
            if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            Capacity = capacity;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The default hit order: score descending, then document id ascending.
        /// </summary>
        /// <param name="a">Hit.</param>
        /// <param name="b">Hit.</param>
        /// <returns>Negative when <paramref name="a"/> ranks first.</returns>
        internal static int Compare(MemorySearchHit a, MemorySearchHit b)
        {
            return Compare(a.Score, a.Document.DocId, b.Score, b.Document.DocId);
        }

        /// <summary>
        /// The default hit order over a score and document id each.
        /// </summary>
        /// <param name="scoreA">Score of the first hit.</param>
        /// <param name="docIdA">Document id of the first hit.</param>
        /// <param name="scoreB">Score of the second hit.</param>
        /// <param name="docIdB">Document id of the second hit.</param>
        /// <returns>Negative when the first ranks first.</returns>
        internal static int Compare(double scoreA, long docIdA, double scoreB, long docIdB)
        {
            int c = scoreB.CompareTo(scoreA);
            if (c != 0) return c;
            return docIdA.CompareTo(docIdB);
        }

        /// <summary>
        /// Whether a hit with this score and document id would be kept; call before building the hit.
        /// </summary>
        /// <param name="score">Score.</param>
        /// <param name="docId">Document id.</param>
        /// <returns>True when <see cref="Add"/> would keep it.</returns>
        internal bool Accepts(double score, long docId)
        {
            if (_Heap.Count < Capacity) return true;
            if (Capacity == 0) return false;
            MemorySearchHit worst = _Heap.Peek();
            return Compare(score, docId, worst.Score, worst.Document.DocId) < 0;
        }

        /// <summary>
        /// Keep a hit that <see cref="Accepts"/> approved, displacing the worst kept hit when full.
        /// </summary>
        /// <param name="hit">Hit.</param>
        internal void Add(MemorySearchHit hit)
        {
            if (hit == null) throw new ArgumentNullException(nameof(hit));
            if (_Heap.Count < Capacity) _Heap.Enqueue(hit, hit);
            else if (Capacity > 0) _Heap.EnqueueDequeue(hit, hit);
        }

        /// <summary>
        /// The kept hits in order, best first; the collector is empty afterwards.
        /// </summary>
        /// <returns>Hits.</returns>
        internal List<MemorySearchHit> Drain()
        {
            List<MemorySearchHit> hits = new List<MemorySearchHit>(_Heap.Count);
            while (_Heap.Count > 0) hits.Add(_Heap.Dequeue());
            hits.Reverse();
            return hits;
        }

        #endregion
    }
}
