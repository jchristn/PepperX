namespace PepperX.Core.DataTypes
{
    using System;
    using System.Globalization;

    /// <summary>
    /// A BITFIELD integer type: <c>i1</c> to <c>i64</c> or <c>u1</c> to <c>u63</c>.
    /// </summary>
    public readonly struct BitFieldType
    {
        #region Public-Members

        /// <summary>
        /// Whether the type is signed.
        /// </summary>
        public bool Signed { get; }

        /// <summary>
        /// Width in bits.
        /// </summary>
        public int Bits { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a type.
        /// </summary>
        /// <param name="signed">Signed.</param>
        /// <param name="bits">Width.</param>
        public BitFieldType(bool signed, int bits)
        {
            Signed = signed;
            Bits = bits;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a type (Redis <c>getBitfieldTypeFromArgument</c>).
        /// </summary>
        /// <param name="text">Type text.</param>
        /// <param name="type">Parsed type.</param>
        /// <returns>False when invalid (Redis replies <c>ERR Invalid bitfield type. Use something like i16 u8. Note that u64 is not supported but i64 is.</c>).</returns>
        public static bool TryParse(string text, out BitFieldType type)
        {
            type = default(BitFieldType);
            if (String.IsNullOrEmpty(text) || text.Length < 2) return false;
            char c = text[0];
            bool signed;
            if (c == 'i' || c == 'I') signed = true;
            else if (c == 'u' || c == 'U') signed = false;
            else return false;

            long bits;
            if (!Int64.TryParse(text.Substring(1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out bits)) return false;
            if (bits < 1 || (signed && bits > 64) || (!signed && bits > 63)) return false;
            type = new BitFieldType(signed, (int)bits);
            return true;
        }

        #endregion
    }
}
