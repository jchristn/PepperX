namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The result of <c>FT.EXPLAIN</c> and <c>FT.EXPLAINCLI</c>.
    /// </summary>
    public sealed class SearchExplainResult
    {
        #region Public-Members

        /// <summary>
        /// The plan text as <c>QueryExplainer.Explain</c> renders it (lines end with a newline).
        /// </summary>
        public string Text { get; set; } = String.Empty;

        #endregion
    }
}
