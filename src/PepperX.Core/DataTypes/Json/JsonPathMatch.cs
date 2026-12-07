namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One node selected by a JSONPath, with the concrete path that leads to it from the root (object keys and
    /// array indexes, indexes written in decimal, as RedisJSON's path tracker records them).
    /// </summary>
    public sealed class JsonPathMatch
    {
        #region Public-Members

        /// <summary>
        /// The selected node.
        /// </summary>
        public JsonValue Value { get; }

        /// <summary>
        /// The concrete path (empty for the root).
        /// </summary>
        public IReadOnlyList<string> Path { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="value">Node.</param>
        /// <param name="path">Concrete path.</param>
        public JsonPathMatch(JsonValue value, IReadOnlyList<string> path)
        {
            Value = value ?? throw new ArgumentNullException(nameof(value));
            Path = path ?? throw new ArgumentNullException(nameof(path));
        }

        #endregion
    }
}
