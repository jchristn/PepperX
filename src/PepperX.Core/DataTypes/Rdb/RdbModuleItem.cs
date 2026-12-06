namespace PepperX.Core.DataTypes.Rdb
{
    using System;

    /// <summary>
    /// One annotated item of a module value, in the order the module wrote it. The Redis 8 type libraries (M11A to
    /// M11D) read and write their structures as sequences of these.
    /// </summary>
    public sealed class RdbModuleItem
    {
        #region Public-Members

        /// <summary>
        /// Item kind (never <see cref="RdbModuleOpcodeEnum.Eof"/>).
        /// </summary>
        public RdbModuleOpcodeEnum Kind { get; }

        /// <summary>
        /// The integer of a signed or unsigned item (an unsigned item's bits, reinterpreted).
        /// </summary>
        public long Integer { get; }

        /// <summary>
        /// The value of a float or double item.
        /// </summary>
        public double Double { get; }

        /// <summary>
        /// The bytes of a string item.
        /// </summary>
        public byte[] Bytes { get; } = Array.Empty<byte>();

        #endregion

        #region Constructors-and-Factories

        private RdbModuleItem(RdbModuleOpcodeEnum kind, long integer, double d, byte[]? bytes)
        {
            Kind = kind;
            Integer = integer;
            Double = d;
            if (bytes != null) Bytes = bytes;
        }

        /// <summary>
        /// A signed integer item.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Item.</returns>
        public static RdbModuleItem Signed(long value)
        {
            return new RdbModuleItem(RdbModuleOpcodeEnum.SignedInteger, value, 0, null);
        }

        /// <summary>
        /// An unsigned integer item.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Item.</returns>
        public static RdbModuleItem Unsigned(ulong value)
        {
            return new RdbModuleItem(RdbModuleOpcodeEnum.UnsignedInteger, unchecked((long)value), 0, null);
        }

        /// <summary>
        /// A single-precision float item.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Item.</returns>
        public static RdbModuleItem FromFloat(float value)
        {
            return new RdbModuleItem(RdbModuleOpcodeEnum.Float, 0, value, null);
        }

        /// <summary>
        /// A double item.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Item.</returns>
        public static RdbModuleItem FromDouble(double value)
        {
            return new RdbModuleItem(RdbModuleOpcodeEnum.Double, 0, value, null);
        }

        /// <summary>
        /// A string item.
        /// </summary>
        /// <param name="value">Bytes.</param>
        /// <returns>Item.</returns>
        public static RdbModuleItem FromBytes(byte[] value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            return new RdbModuleItem(RdbModuleOpcodeEnum.String, 0, 0, value);
        }

        #endregion
    }
}
