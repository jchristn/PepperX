namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One step of a query pipeline, in command order. Only the members of its <see cref="Type"/> are set.
    /// </summary>
    public sealed class SearchPipelineStep
    {
        #region Public-Members

        /// <summary>
        /// Kind.
        /// </summary>
        public SearchPipelineStepTypeEnum Type { get; set; } = SearchPipelineStepTypeEnum.Load;

        /// <summary>
        /// <c>LOAD</c> fields.
        /// </summary>
        public List<SearchLoadField> LoadFields { get; set; } = new List<SearchLoadField>();

        /// <summary>
        /// <c>LOAD *</c>.
        /// </summary>
        public bool LoadAll { get; set; } = false;

        /// <summary>
        /// <c>GROUPBY</c> properties as given (with <c>@</c>).
        /// </summary>
        public List<string> GroupProperties { get; set; } = new List<string>();

        /// <summary>
        /// <c>GROUPBY</c> reducers.
        /// </summary>
        public List<SearchReducer> Reducers { get; set; } = new List<SearchReducer>();

        /// <summary>
        /// <c>APPLY</c> or <c>FILTER</c> expression.
        /// </summary>
        public string Expression { get; set; } = String.Empty;

        /// <summary>
        /// <c>APPLY ... AS</c> name (the expression itself when absent).
        /// </summary>
        public string? Alias { get; set; } = null;

        /// <summary>
        /// <c>SORTBY</c> keys.
        /// </summary>
        public List<SearchSortKey> SortKeys { get; set; } = new List<SearchSortKey>();

        /// <summary>
        /// <c>SORTBY ... MAX n</c>, or null.
        /// </summary>
        public long? SortMax { get; set; } = null;

        /// <summary>
        /// Whether <c>LIMIT</c> was given for this step.
        /// </summary>
        public bool IsLimited { get; set; } = false;

        /// <summary>
        /// <c>LIMIT</c> offset.
        /// </summary>
        public long Offset { get; set; } = 0;

        /// <summary>
        /// <c>LIMIT</c> count.
        /// </summary>
        public long Limit { get; set; } = 0;

        #endregion
    }
}
