namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// The match record for one document (<c>RSIndexResult</c>): a term record, or an aggregate whose children are the
    /// records of the sub-queries that matched, in the order RediSearch's iterators keep them (intersections sorted
    /// by estimated size, unions in query order). Scorers walk this tree.
    /// </summary>
    public sealed class SearchIndexResult
    {
        #region Public-Members

        /// <summary>
        /// Kind.
        /// </summary>
        public SearchResultKindEnum Kind { get; set; } = SearchResultKindEnum.Virtual;

        /// <summary>
        /// Document id.
        /// </summary>
        public long DocId { get; set; } = 0;

        /// <summary>
        /// Frequency: for a term, the sum over its occurrences of the field weight (at least 1 each, stems at a fifth);
        /// for an aggregate, the sum of the children's.
        /// </summary>
        public int Frequency { get; set; } = 0;

        /// <summary>
        /// The query node's weight.
        /// </summary>
        public double Weight { get; set; } = 1.0;

        /// <summary>
        /// Text fields the record matched in.
        /// </summary>
        public UInt128 FieldMask { get; set; } = UInt128.Zero;

        /// <summary>
        /// Term records: the term.
        /// </summary>
        public string? Term { get; set; } = null;

        /// <summary>
        /// Term records: TF-IDF inverse document frequency (<c>calculate_idf</c>).
        /// </summary>
        public double Idf { get; set; } = 0;

        /// <summary>
        /// Term records: BM25 inverse document frequency (<c>calculate_idf_bm25</c>).
        /// </summary>
        public double Bm25Idf { get; set; } = 0;

        /// <summary>
        /// Term records: positions of the term in the document, ascending.
        /// </summary>
        public IReadOnlyList<int>? Offsets { get; set; } = null;

        /// <summary>
        /// Numeric and metric records: the value.
        /// </summary>
        public double Value { get; set; } = 0;

        /// <summary>
        /// Vector records: the name the distance is yielded as (<c>__field_score</c>, <c>AS</c>, or
        /// <c>$yield_distance_as</c>), or null.
        /// </summary>
        public string? YieldName { get; set; } = null;

        /// <summary>
        /// Aggregate children.
        /// </summary>
        public List<SearchIndexResult> Children
        {
            get
            {
                // Created on first use: a term match (most results) has none, and a query allocates one per match.
                return _Children ??= new List<SearchIndexResult>();
            }
            set
            {
                _Children = value;
            }
        }

        /// <summary>
        /// True when the result has at least one child; reading it does not create the list.
        /// </summary>
        public bool HasChildren
        {
            get
            {
                return _Children != null && _Children.Count > 0;
            }
        }

        private List<SearchIndexResult>? _Children = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SearchIndexResult()
        {
            CommandBudget.Count(_Size);
            CommandBudget.Work(_WorkUnits);
        }

        #endregion

        #region Private-Members

        // The object, and its share of the collections that hold it.
        private const int _Size = 240;
        private const int _WorkUnits = 32;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether this is a union, intersection, or hybrid aggregate.
        /// </summary>
        /// <returns>True for aggregates.</returns>
        public bool IsAggregate()
        {
            return Kind == SearchResultKindEnum.Union || Kind == SearchResultKindEnum.Intersection || Kind == SearchResultKindEnum.HybridMetric;
        }

        /// <summary>
        /// Whether the record carries positions (<c>RSIndexResult_HasOffsets</c>).
        /// </summary>
        /// <returns>True when it has offsets.</returns>
        public bool HasOffsets()
        {
            if (Kind == SearchResultKindEnum.Term) return Offsets != null && Offsets.Count > 0;
            if (Kind == SearchResultKindEnum.Intersection || Kind == SearchResultKindEnum.Union)
            {
                bool allVirtual = true;
                bool allNumeric = true;
                for (int i = 0; i < Children.Count; i++)
                {
                    if (Children[i].Kind != SearchResultKindEnum.Virtual) allVirtual = false;
                    if (Children[i].Kind != SearchResultKindEnum.Numeric) allNumeric = false;
                }
                return Children.Count > 0 && !allVirtual && !allNumeric;
            }
            return false;
        }

        /// <summary>
        /// All positions of the record, merged ascending (an aggregate merges its children).
        /// </summary>
        /// <returns>Positions.</returns>
        public List<int> AllOffsets()
        {
            List<int> list = new List<int>();
            Collect(list);
            list.Sort();
            return list;
        }

        /// <summary>
        /// <c>IndexResult_MinOffsetDelta</c>: the slop used by TFIDF and BM25 (1 when not computable).
        /// </summary>
        /// <returns>Slop.</returns>
        public int MinOffsetDelta()
        {
            if (!IsAggregate()) return 1;
            int num = Children.Count;
            if (num <= 1) return 1;
            int dist = 0;
            int i = 0;
            while (i < num)
            {
                while (i < num && !Children[i].HasOffsets()) i++;
                if (i == num) break;
                List<int> v1 = Children[i].AllOffsets();
                i++;
                while (i < num && !Children[i].HasOffsets()) i++;
                if (i == num) break;
                List<int> v2 = Children[i].AllOffsets();
                int a = 0;
                int b = 0;
                long p1 = v1.Count > 0 ? v1[0] : -1;
                long p2 = v2.Count > 0 ? v2[0] : -1;
                int cd = (int)Math.Abs(p2 - p1);
                while (cd > 1 && p1 >= 0 && p2 >= 0)
                {
                    cd = Math.Min((int)Math.Abs(p2 - p1), cd);
                    if (p2 > p1)
                    {
                        a++;
                        p1 = a < v1.Count ? v1[a] : -1;
                    }
                    else
                    {
                        b++;
                        p2 = b < v2.Count ? v2[b] : -1;
                    }
                }
                dist += cd * cd;
            }
            return dist != 0 ? (int)Math.Sqrt(dist) : num - 1;
        }

        #endregion

        #region Private-Methods

        private void Collect(List<int> list)
        {
            if (Kind == SearchResultKindEnum.Term)
            {
                if (Offsets != null) list.AddRange(Offsets);
                return;
            }
            if (!HasChildren) return;
            for (int i = 0; i < Children.Count; i++) Children[i].Collect(list);
        }

        #endregion
    }
}
