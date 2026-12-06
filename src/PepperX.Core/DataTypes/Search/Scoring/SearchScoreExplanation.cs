namespace PepperX.Core.DataTypes.Search.Scoring
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One node of an <c>EXPLAINSCORE</c> tree (<c>RSScoreExplain</c>): a text and its children. A node with children
    /// replies as <c>[text, [children...]]</c>, a leaf as its text.
    /// </summary>
    public sealed class SearchScoreExplanation
    {
        #region Public-Members

        /// <summary>
        /// Text (empty when the scorer wrote none).
        /// </summary>
        public string Text { get; set; } = String.Empty;

        /// <summary>
        /// Children.
        /// </summary>
        public List<SearchScoreExplanation> Children { get; set; } = new List<SearchScoreExplanation>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Render as nested lists of strings, for tests and logs: a leaf is its text, a node is
        /// <c>[text, [children]]</c>.
        /// </summary>
        /// <returns>Text form.</returns>
        public override string ToString()
        {
            if (Children.Count == 0) return Text;
            List<string> parts = new List<string>();
            for (int i = 0; i < Children.Count; i++) parts.Add(Children[i].ToString());
            return "[" + Text + ", [" + String.Join(", ", parts) + "]]";
        }

        #endregion
    }
}
