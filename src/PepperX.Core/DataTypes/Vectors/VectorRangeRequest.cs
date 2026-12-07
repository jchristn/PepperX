namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Elements in byte order between two bounds (<c>VRANGE</c>).
    /// </summary>
    public sealed class VectorRangeRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Start element, or null for <c>-</c> (the first).
        /// </summary>
        public byte[]? Start { get; set; } = null;

        /// <summary>
        /// Whether the start bound is inclusive (<c>[</c>) or exclusive (<c>(</c>).
        /// </summary>
        public bool StartInclusive { get; set; } = true;

        /// <summary>
        /// End element, or null for <c>+</c> (the last).
        /// </summary>
        public byte[]? End { get; set; } = null;

        /// <summary>
        /// Whether the end bound is inclusive (<c>[</c>) or exclusive (<c>(</c>).
        /// </summary>
        public bool EndInclusive { get; set; } = true;

        /// <summary>
        /// Most elements to return; negative for all (Redis treats any negative count as no limit).
        /// </summary>
        public long Count { get; set; } = -1;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
