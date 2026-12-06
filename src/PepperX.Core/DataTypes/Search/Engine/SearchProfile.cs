namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// Timings collected while running a query under <c>FT.PROFILE</c>, shaped like RediSearch's single-shard profile
    /// (<c>Shards</c> with one entry, empty <c>Coordinator</c>). Iterator and processor timings are measured over the
    /// in-memory evaluation, so they are not comparable with Redis's.
    /// </summary>
    internal sealed class SearchProfile
    {
        #region Internal-Members

        /// <summary>Total milliseconds.</summary>
        internal double TotalMs { get; set; } = 0;

        /// <summary>Parse milliseconds.</summary>
        internal double ParseMs { get; set; } = 0;

        /// <summary>Iterator milliseconds.</summary>
        internal double IteratorMs { get; set; } = 0;

        /// <summary>Sort and load milliseconds.</summary>
        internal double SortMs { get; set; } = 0;

        /// <summary>Matches.</summary>
        internal long Matches { get; set; } = 0;

        /// <summary>The query's root node.</summary>
        internal QueryNode? Root { get; set; } = null;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Build the profile reply.
        /// </summary>
        /// <param name="limited">Whether <c>LIMITED</c> was given (child iterators summarized).</param>
        /// <param name="search">FT.SEARCH (true) or FT.AGGREGATE.</param>
        /// <returns>Value.</returns>
        internal SearchValue Build(bool limited, bool search)
        {
            List<KeyValuePair<string, SearchValue>> shard = new List<KeyValuePair<string, SearchValue>>();
            shard.Add(Entry("Total profile time", SearchValues.InfoDouble(Round(TotalMs))));
            shard.Add(Entry("Parsing time", SearchValues.InfoDouble(Round(ParseMs))));
            shard.Add(Entry("Workers queue time", SearchValues.InfoDouble(0)));
            shard.Add(Entry("Pipeline creation time", SearchValues.InfoDouble(0)));
            shard.Add(Entry("Total GIL time", SearchValues.InfoDouble(Round(IteratorMs + SortMs))));
            shard.Add(Entry("Warning", SearchValues.Arr(SearchValues.Simple("None"))));
            shard.Add(Entry("Iterators profile", Root != null ? Iterator(Root, limited) : SearchValues.Null()));
            List<SearchValue> processors = new List<SearchValue>();
            processors.Add(Processor("Index", IteratorMs));
            if (search)
            {
                processors.Add(Processor("Scorer", 0));
                processors.Add(Processor("Sorter", SortMs));
            }
            shard.Add(Entry("Result processors profile", SearchValues.Array(processors)));
            List<KeyValuePair<string, SearchValue>> root = new List<KeyValuePair<string, SearchValue>>();
            root.Add(Entry("Shards", SearchValues.Arr(SearchValues.Map(shard))));
            root.Add(Entry("Coordinator", SearchValues.Array(new List<SearchValue>())));
            return SearchValues.Map(root);
        }

        #endregion

        #region Private-Methods

        private static double Round(double ms)
        {
            return Math.Round(ms, 6);
        }

        private static KeyValuePair<string, SearchValue> Entry(string key, SearchValue value)
        {
            return new KeyValuePair<string, SearchValue>(key, value);
        }

        private SearchValue Processor(string type, double ms)
        {
            return SearchValues.Map(new List<KeyValuePair<string, SearchValue>>
            {
                Entry("Type", SearchValues.Simple(type)),
                Entry("Time", SearchValues.InfoDouble(Round(ms))),
                Entry("Results processed", SearchValues.Int(Matches))
            });
        }

        private SearchValue Iterator(QueryNode node, bool limited)
        {
            List<KeyValuePair<string, SearchValue>> map = new List<KeyValuePair<string, SearchValue>>();
            switch (node.Type)
            {
                case QueryNodeTypeEnum.Token:
                    map.Add(Entry("Type", SearchValues.Simple("TEXT")));
                    map.Add(Entry("Term", SearchValues.Bulk(node.Term)));
                    break;
                case QueryNodeTypeEnum.Numeric:
                    map.Add(Entry("Type", SearchValues.Simple("NUMERIC")));
                    if (node.Numeric != null)
                    {
                        map.Add(Entry("Term", SearchValues.Bulk(node.Numeric.Min.ToString("R", CultureInfo.InvariantCulture) + " - " + node.Numeric.Max.ToString("R", CultureInfo.InvariantCulture))));
                    }
                    break;
                case QueryNodeTypeEnum.Tag:
                    map.Add(Entry("Type", SearchValues.Simple("TAG")));
                    map.Add(Entry("Term", SearchValues.Bulk(node.Term)));
                    break;
                case QueryNodeTypeEnum.Wildcard:
                    map.Add(Entry("Type", SearchValues.Simple("WILDCARD")));
                    break;
                case QueryNodeTypeEnum.Ids:
                    map.Add(Entry("Type", SearchValues.Simple("ID-LIST")));
                    break;
                case QueryNodeTypeEnum.Vector:
                    map.Add(Entry("Type", SearchValues.Simple("VECTOR")));
                    break;
                case QueryNodeTypeEnum.Not:
                    map.Add(Entry("Type", SearchValues.Simple("NOT")));
                    break;
                case QueryNodeTypeEnum.Optional:
                    map.Add(Entry("Type", SearchValues.Simple("OPTIONAL")));
                    break;
                case QueryNodeTypeEnum.Phrase:
                    map.Add(Entry("Type", SearchValues.Simple("INTERSECT")));
                    break;
                case QueryNodeTypeEnum.Null:
                    map.Add(Entry("Type", SearchValues.Simple("EMPTY")));
                    break;
                default:
                    map.Add(Entry("Type", SearchValues.Simple("UNION")));
                    map.Add(Entry("Query type", SearchValues.Simple(node.Type.ToString().ToUpperInvariant())));
                    break;
            }
            map.Add(Entry("Time", SearchValues.InfoDouble(0)));
            map.Add(Entry("Number of reading operations", SearchValues.Int(Matches)));
            if (node.Children.Count > 0)
            {
                if (limited)
                {
                    map.Add(Entry("Child iterators", SearchValues.Simple("The number of iterators in the union is " + node.Children.Count.ToString(CultureInfo.InvariantCulture))));
                }
                else
                {
                    List<SearchValue> children = new List<SearchValue>();
                    foreach (QueryNode c in node.Children) children.Add(Iterator(c, limited));
                    map.Add(Entry("Child iterators", SearchValues.Array(children)));
                }
            }
            else
            {
                map.Add(Entry("Estimated number of matches", SearchValues.Int(Matches)));
            }
            return SearchValues.Map(map);
        }

        #endregion
    }
}
