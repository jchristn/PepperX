namespace PepperX.Core.DataTypes.Vectors
{
    /// <summary>
    /// How a vector set stores its vectors. The numeric values are Redis's <c>HNSW_QUANT_*</c> codes (also the low
    /// byte of the RDB <c>hnsw_config</c> word).
    /// </summary>
    public enum VectorQuantizationEnum
    {
        /// <summary>
        /// 32-bit floats (<c>NOQUANT</c>; <c>VINFO</c> reports <c>f32</c>).
        /// </summary>
        NoQuant = 0,

        /// <summary>
        /// Signed 8-bit integers with a per-vector range (<c>Q8</c>, the default; <c>VINFO</c> reports <c>int8</c>).
        /// </summary>
        Q8 = 1,

        /// <summary>
        /// One bit per component, the sign (<c>BIN</c>; <c>VINFO</c> reports <c>bin</c>).
        /// </summary>
        Bin = 2
    }
}
