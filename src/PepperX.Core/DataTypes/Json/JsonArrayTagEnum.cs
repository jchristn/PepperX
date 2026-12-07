namespace PepperX.Core.DataTypes.Json
{
    /// <summary>
    /// The storage tag of a JSON array, mirroring RedisJSON's typed (homogeneous) arrays. The tag is observable:
    /// float arrays print their elements with the shortest text that round-trips through the stored precision
    /// (so <c>[3.140625]</c>, held as half precision, prints <c>[3.14]</c>).
    /// </summary>
    public enum JsonArrayTagEnum
    {
        /// <summary>
        /// Any values.
        /// </summary>
        Heterogeneous,

        /// <summary>
        /// Signed 8-bit integers.
        /// </summary>
        I8,

        /// <summary>
        /// Unsigned 8-bit integers.
        /// </summary>
        U8,

        /// <summary>
        /// Signed 16-bit integers.
        /// </summary>
        I16,

        /// <summary>
        /// Unsigned 16-bit integers.
        /// </summary>
        U16,

        /// <summary>
        /// IEEE half precision floats.
        /// </summary>
        F16,

        /// <summary>
        /// bfloat16 floats.
        /// </summary>
        BF16,

        /// <summary>
        /// Signed 32-bit integers.
        /// </summary>
        I32,

        /// <summary>
        /// Unsigned 32-bit integers.
        /// </summary>
        U32,

        /// <summary>
        /// Single precision floats.
        /// </summary>
        F32,

        /// <summary>
        /// Signed 64-bit integers.
        /// </summary>
        I64,

        /// <summary>
        /// Unsigned 64-bit integers.
        /// </summary>
        U64,

        /// <summary>
        /// Double precision floats.
        /// </summary>
        F64
    }
}
