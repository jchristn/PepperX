namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>VINFO</c> result.
    /// </summary>
    public sealed class VectorInfoResult
    {
        #region Public-Members

        /// <summary>
        /// False when the key is missing (null array reply).
        /// </summary>
        public bool Exists { get; set; } = false;

        /// <summary>
        /// <c>quant-type</c>.
        /// </summary>
        public VectorQuantizationEnum Quantization { get; set; } = VectorQuantizationEnum.Q8;

        /// <summary>
        /// <c>hnsw-m</c>.
        /// </summary>
        public long M { get; set; } = 0;

        /// <summary>
        /// <c>vector-dim</c>.
        /// </summary>
        public long Dimension { get; set; } = 0;

        /// <summary>
        /// <c>projection-input-dim</c> (0 without <c>REDUCE</c>).
        /// </summary>
        public long ProjectionInputDimension { get; set; } = 0;

        /// <summary>
        /// <c>size</c>.
        /// </summary>
        public long Size { get; set; } = 0;

        /// <summary>
        /// <c>max-level</c>.
        /// </summary>
        public long MaxLevel { get; set; } = 0;

        /// <summary>
        /// <c>attributes-count</c>.
        /// </summary>
        public long AttributesCount { get; set; } = 0;

        /// <summary>
        /// <c>vset-uid</c>.
        /// </summary>
        public long Uid { get; set; } = 0;

        /// <summary>
        /// <c>hnsw-max-node-uid</c>.
        /// </summary>
        public long MaxNodeUid { get; set; } = 0;

        #endregion
    }
}
