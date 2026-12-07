namespace PepperX.Core.DataTypes.Json
{
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// A node of a JSONPath parse tree (the equivalent of a pest <c>Pair</c>): a grammar rule matched over a byte
    /// range of the path, with the pairs of its non-silent inner rules.
    /// </summary>
    internal sealed class JsonPathPair
    {
        #region Public-Members

        /// <summary>
        /// Rule.
        /// </summary>
        public JsonPathRuleEnum Rule { get; }

        /// <summary>
        /// Start byte offset.
        /// </summary>
        public int Start { get; }

        /// <summary>
        /// End byte offset (exclusive).
        /// </summary>
        public int End { get; }

        /// <summary>
        /// Inner pairs.
        /// </summary>
        public List<JsonPathPair> Inner { get; }

        #endregion

        #region Private-Members

        private readonly byte[] _Input;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="rule">Rule.</param>
        /// <param name="input">Path bytes.</param>
        /// <param name="start">Start.</param>
        /// <param name="end">End.</param>
        /// <param name="inner">Inner pairs.</param>
        public JsonPathPair(JsonPathRuleEnum rule, byte[] input, int start, int end, List<JsonPathPair> inner)
        {
            Rule = rule;
            _Input = input;
            Start = start;
            End = end;
            Inner = inner;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The matched text.
        /// </summary>
        /// <returns>Text.</returns>
        public string AsStr()
        {
            return Encoding.UTF8.GetString(_Input, Start, End - Start);
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Rule.ToString() + "(" + AsStr() + ")";
        }

        #endregion
    }
}
