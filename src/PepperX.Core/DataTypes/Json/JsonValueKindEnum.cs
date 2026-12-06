namespace PepperX.Core.DataTypes.Json
{
    /// <summary>
    /// The kind of a JSON node, with RedisJSON's number split (signed 64-bit, unsigned 64-bit above
    /// <see cref="long.MaxValue"/>, and double).
    /// </summary>
    public enum JsonValueKindEnum
    {
        /// <summary>
        /// <c>null</c>.
        /// </summary>
        Null,

        /// <summary>
        /// <c>true</c> or <c>false</c>.
        /// </summary>
        Boolean,

        /// <summary>
        /// A number without a decimal point that fits a signed 64-bit integer.
        /// </summary>
        Integer,

        /// <summary>
        /// A number without a decimal point above <see cref="long.MaxValue"/> (up to <see cref="ulong.MaxValue"/>).
        /// </summary>
        Unsigned,

        /// <summary>
        /// A number with a decimal point or exponent (a finite double).
        /// </summary>
        Double,

        /// <summary>
        /// A string.
        /// </summary>
        String,

        /// <summary>
        /// An array.
        /// </summary>
        Array,

        /// <summary>
        /// An object (ordered members).
        /// </summary>
        Object
    }
}
