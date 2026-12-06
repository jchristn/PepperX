namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A similarity query (<c>VSIM</c>). Redis checks the key before the arguments: a missing key replies an empty array whatever the arguments, then the element or vector, then the dimension, then the options. The parser therefore records argument errors in <see cref="VectorSpecificationError"/> and <see cref="OptionError"/>, and <see cref="VectorSetOperations.Similarity"/> raises them in that order.
    /// </summary>
    public sealed class VectorSimilarityRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// <c>ELE</c> element to search around, or null when a vector was given.
        /// </summary>
        public byte[]? Element { get; set; } = null;

        /// <summary>
        /// <c>VALUES</c> or <c>FP32</c> query vector, or null with <c>ELE</c> or an invalid vector specification.
        /// </summary>
        public float[]? Vector { get; set; } = null;

        /// <summary>
        /// Error for an invalid vector specification (raised after the key check), or null.
        /// </summary>
        public string? VectorSpecificationError { get; set; } = null;

        /// <summary>
        /// Error for the first invalid option (raised after the dimension check), or null.
        /// </summary>
        public string? OptionError { get; set; } = null;

        /// <summary>
        /// <c>WITHSCORES</c>.
        /// </summary>
        public bool WithScores { get; set; } = false;

        /// <summary>
        /// <c>WITHATTRIBS</c>.
        /// </summary>
        public bool WithAttributes { get; set; } = false;

        /// <summary>
        /// <c>COUNT</c> (default 10).
        /// </summary>
        public long Count { get; set; } = 10;

        /// <summary>
        /// <c>EPSILON</c>: largest distance / 2 returned (default 2, no limit).
        /// </summary>
        public double Epsilon { get; set; } = 2.0;

        /// <summary>
        /// <c>EF</c>, or 0 for the default (100, raised to <see cref="Count"/>).
        /// </summary>
        public long Ef { get; set; } = 0;

        /// <summary>
        /// <c>FILTER</c> expression, or null.
        /// </summary>
        public VectorFilterExpression? Filter { get; set; } = null;

        /// <summary>
        /// <c>FILTER-EF</c>, or 0 for the default (<see cref="Count"/> * 100).
        /// </summary>
        public long FilterEf { get; set; } = 0;

        /// <summary>
        /// <c>TRUTH</c>: exact linear scan.
        /// </summary>
        public bool Truth { get; set; } = false;

        /// <summary>
        /// <c>NOTHREAD</c> (accepted; no effect).
        /// </summary>
        public bool NoThread { get; set; } = false;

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
