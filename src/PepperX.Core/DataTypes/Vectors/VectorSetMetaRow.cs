namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A <c>vset_meta</c> row (Durable mode): the set's parameters.
    /// </summary>
    public sealed class VectorSetMetaRow
    {
        #region Public-Members

        /// <summary>
        /// Extent id.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Input vector dimension (before <c>REDUCE</c>).
        /// </summary>
        public int Dimensions { get; set; } = 0;

        /// <summary>
        /// <c>REDUCE</c> output dimension (the stored dimension), or null without a projection.
        /// </summary>
        public int? ReducedDimensions { get; set; } = null;

        /// <summary>
        /// <c>Q8</c>, <c>BIN</c>, or <c>NOQUANT</c>.
        /// </summary>
        public string Quantization { get; set; } = "Q8";

        /// <summary>
        /// Projection matrix bytes; null, because Redis's projection is a fixed Hadamard pattern rebuilt from the dimensions.
        /// </summary>
        public byte[]? Projection { get; set; } = null;

        /// <summary>
        /// M.
        /// </summary>
        public int M { get; set; } = 16;

        /// <summary>
        /// Build exploration factor used when rebuilding the graph from rows.
        /// </summary>
        public int EfConstruction { get; set; } = 200;

        #endregion
    }
}
