namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Prints a <see cref="QueryPlan"/> as <c>FT.EXPLAIN</c> (one string) and <c>FT.EXPLAINCLI</c> (one line per
    /// element) do, byte for byte (<c>QueryNode_DumpSds</c>).
    /// </summary>
    public static class QueryExplainer
    {
        #region Public-Methods

        /// <summary>
        /// <c>FT.EXPLAIN</c> text.
        /// </summary>
        /// <param name="plan">Plan.</param>
        /// <param name="index">Index definition.</param>
        /// <returns>Text, ending with a newline.</returns>
        public static string Explain(QueryPlan plan, SearchIndexDefinition index)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (index == null) throw new ArgumentNullException(nameof(index));
            throw new NotImplementedException("QueryExplainer is being built (M11E-04).");
        }

        /// <summary>
        /// <c>FT.EXPLAINCLI</c> lines: the <c>FT.EXPLAIN</c> text split on newlines (the last element is empty).
        /// </summary>
        /// <param name="plan">Plan.</param>
        /// <param name="index">Index definition.</param>
        /// <returns>Lines.</returns>
        public static List<string> ExplainLines(QueryPlan plan, SearchIndexDefinition index)
        {
            return new List<string>(Explain(plan, index).Split('\n'));
        }

        #endregion
    }
}
