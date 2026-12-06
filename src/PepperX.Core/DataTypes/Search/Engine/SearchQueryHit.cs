namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Search.Index;
    using PepperX.Core.DataTypes.Search.Scoring;

    /// <summary>
    /// One query match, copied out of the index under its read lock.
    /// </summary>
    internal sealed class SearchQueryHit
    {
        #region Internal-Members

        /// <summary>Key.</summary>
        internal string Key { get; set; } = String.Empty;

        /// <summary>Document id.</summary>
        internal long DocId { get; set; } = 0;

        /// <summary>Score.</summary>
        internal double Score { get; set; } = 0;

        /// <summary>Score explanation (<c>EXPLAINSCORE</c>).</summary>
        internal SearchScoreExplanation? Explanation { get; set; } = null;

        /// <summary>Document payload.</summary>
        internal byte[]? Payload { get; set; } = null;

        /// <summary>Indexed attribute values by attribute name.</summary>
        internal Dictionary<string, IReadOnlyList<SearchFieldValue>> Values { get; set; } = new Dictionary<string, IReadOnlyList<SearchFieldValue>>(StringComparer.Ordinal);

        /// <summary>Matched index result (highlighting).</summary>
        internal SearchIndexResult? Result { get; set; } = null;

        /// <summary>Yielded vector distances by name, in yield order.</summary>
        internal List<KeyValuePair<string, double>> Yields { get; set; } = new List<KeyValuePair<string, double>>();

        #endregion
    }
}
