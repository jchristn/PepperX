namespace PepperX.Warden.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Requests;

    /// <summary>
    /// One page of a collection (<c>BACKEND_ARCHITECTURE.md</c>, EnumerationResult). <see cref="Objects"/> is always
    /// serialized last.
    /// </summary>
    /// <typeparam name="T">Record type.</typeparam>
    public class EnumerationResult<T>
    {
        /// <summary>
        /// Whether the query succeeded.
        /// </summary>
        [JsonPropertyOrder(0)]
        public bool Success { get; set; } = true;

        /// <summary>
        /// The effective page size.
        /// </summary>
        [JsonPropertyOrder(1)]
        public int MaxResults { get; set; } = 100;

        /// <summary>
        /// The effective offset (0 when a continuation token was used).
        /// </summary>
        [JsonPropertyOrder(2)]
        public int Skip { get; set; } = 0;

        /// <summary>
        /// Token for the next page; null on the last page.
        /// </summary>
        [JsonPropertyOrder(3)]
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// True when no records follow this page.
        /// </summary>
        [JsonPropertyOrder(4)]
        public bool EndOfResults { get; set; } = true;

        /// <summary>
        /// Records matching the filters.
        /// </summary>
        [JsonPropertyOrder(5)]
        public long TotalRecords { get; set; } = 0;

        /// <summary>
        /// Matching records after this page.
        /// </summary>
        [JsonPropertyOrder(6)]
        public long RecordsRemaining { get; set; } = 0;

        /// <summary>
        /// Server time spent, in milliseconds.
        /// </summary>
        [JsonPropertyOrder(7)]
        public double TotalMs { get; set; } = 0;

        /// <summary>
        /// The records. At most <see cref="MaxResults"/>. Never null.
        /// </summary>
        [JsonPropertyOrder(999)]
        public List<T> Objects
        {
            get
            {
                return _Objects;
            }
            set
            {
                _Objects = value ?? new List<T>();
            }
        }

        private List<T> _Objects = new List<T>();

        /// <summary>
        /// Build a result.
        /// </summary>
        /// <param name="query">The query.</param>
        /// <param name="totalRecords">Records matching the filters.</param>
        /// <param name="remaining">Records after this page.</param>
        /// <param name="objects">The page.</param>
        /// <param name="continuationToken">Token for the next page, used only when records remain.</param>
        /// <returns>The result. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
        public static EnumerationResult<T> Build(EnumerationQuery query, long totalRecords, long remaining, List<T> objects, string? continuationToken)
        {
            ArgumentNullException.ThrowIfNull(query);
            EnumerationResult<T> result = new EnumerationResult<T>();
            result.MaxResults = query.MaxResults;
            result.Skip = query.ContinuationToken == null ? query.Skip : 0;
            result.TotalRecords = totalRecords;
            result.RecordsRemaining = remaining < 0 ? 0 : remaining;
            result.EndOfResults = result.RecordsRemaining <= 0;
            result.ContinuationToken = result.EndOfResults ? null : continuationToken;
            result.Objects = objects ?? new List<T>();
            return result;
        }
    }
}
