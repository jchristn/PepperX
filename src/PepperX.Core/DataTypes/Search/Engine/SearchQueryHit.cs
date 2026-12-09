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

        /// <summary>
        /// The indexed document, whose values (<see cref="SearchDocumentMetadata.TryGetValues"/>) give sort keys and
        /// sortable fields; null for a hit built without one. Never changed once indexed, so it is read outside the
        /// index's lock.
        /// </summary>
        internal SearchDocumentMetadata? Document { get; set; } = null;

        /// <summary>Matched index result (highlighting).</summary>
        internal SearchIndexResult? Result { get; set; } = null;

        /// <summary>Yielded vector distances by name, in yield order.</summary>
        internal IReadOnlyList<KeyValuePair<string, double>> Yields { get; set; } = Array.Empty<KeyValuePair<string, double>>();

        #endregion
    }
}
