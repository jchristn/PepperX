namespace PepperX.Core.Scripting.Libraries
{
    /// <summary>
    /// Options of one instance of the Lua library <c>cjson</c>. Scripts change them. Not thread safe.
    /// </summary>
    internal sealed class CjsonOptions
    {
        #region Internal-Members

        /// <summary>Whether a sparse array becomes an object. Otherwise it is an error. Default false.</summary>
        internal bool ConvertSparseArrays { get; set; }

        /// <summary>An array is sparse if its highest index is above this many times its number of elements. Default 2, minimum 0, which means never.</summary>
        internal int SparseRatio { get; set; }

        /// <summary>Arrays up to this highest index are never sparse. Default 10, minimum 0.</summary>
        internal int SparseSafe { get; set; }

        /// <summary>Deepest nesting that can be encoded. Default 1000, minimum 1.</summary>
        internal int EncodeMaxDepth { get; set; }

        /// <summary>Deepest nesting that can be decoded. Default 1000, minimum 1.</summary>
        internal int DecodeMaxDepth { get; set; }

        /// <summary>Significant digits of encoded numbers. Default 14, minimum 1, maximum 14.</summary>
        internal int NumberPrecision { get; set; }

        /// <summary>What encoding does with NaN and infinity. Default <see cref="CjsonInvalidNumbersEnum.Off"/>.</summary>
        internal CjsonInvalidNumbersEnum EncodeInvalidNumbers { get; set; }

        /// <summary>Whether numbers that are not valid JSON, such as hexadecimal ones, can be decoded. Default true.</summary>
        internal bool DecodeInvalidNumbers { get; set; }

        /// <summary>Accepted for compatibility. It has no effect. Default true.</summary>
        internal bool KeepBuffer { get; set; }

        /// <summary>Whether decoded arrays get a metatable that makes them arrays again when encoded. Default false.</summary>
        internal bool DecodeArrayWithMetatable { get; set; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with the defaults.
        /// </summary>
        internal CjsonOptions()
        {
            Reset();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Give every option its default.
        /// </summary>
        internal void Reset()
        {
            ConvertSparseArrays = false;
            SparseRatio = 2;
            SparseSafe = 10;
            EncodeMaxDepth = 1000;
            DecodeMaxDepth = 1000;
            NumberPrecision = 14;
            EncodeInvalidNumbers = CjsonInvalidNumbersEnum.Off;
            DecodeInvalidNumbers = true;
            KeepBuffer = true;
            DecodeArrayWithMetatable = false;
        }

        #endregion
    }
}
