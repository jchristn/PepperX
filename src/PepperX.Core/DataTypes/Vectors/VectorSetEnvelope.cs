namespace PepperX.Core.DataTypes.Vectors
{
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The envelope of a vector set:
    /// <c>{ "Type": "VectorSet", "Encoding": "Utf8", "Count": 1, "Dimensions": 3, "Quantization": "Q8", "M": 16,
    /// "Value": [ { "Element": "doc:1", "Vector": [ 0.12, -0.4, 0.9 ], "Attributes": { "year": 1999 } } ] }</c>.
    /// Vectors are the stored (quantized) values converted back to floats, so <c>Q8</c> and <c>BIN</c> sets read
    /// back with quantization error, and writing an envelope quantizes again. <c>ProjectionInputDimension</c>
    /// appears for a set created with <c>REDUCE</c> (vectors are then of the reduced dimension). Attributes that are
    /// not valid JSON are carried as the string <c>AttributesText</c>. Elements are in byte order.
    /// </summary>
    public sealed class VectorSetEnvelope : ValueEnvelope
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum ValueType => ValueTypeEnum.VectorSet;

        /// <summary>
        /// Stored vector dimension.
        /// </summary>
        public int Dimensions { get; set; } = 0;

        /// <summary>
        /// Quantization.
        /// </summary>
        public VectorQuantizationEnum Quantization { get; set; } = VectorQuantizationEnum.Q8;

        /// <summary>
        /// M.
        /// </summary>
        public int M { get; set; } = 16;

        /// <summary>
        /// <c>REDUCE</c> input dimension, or 0.
        /// </summary>
        public int ProjectionInputDimension { get; set; } = 0;

        /// <summary>
        /// Elements.
        /// </summary>
        public List<VectorSetEntry> Entries { get; set; } = new List<VectorSetEntry>();

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override long PresentCount() => Entries.Count;

        #endregion
    }
}
