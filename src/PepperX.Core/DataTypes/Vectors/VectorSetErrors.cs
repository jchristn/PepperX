namespace PepperX.Core.DataTypes.Vectors
{
    using System;

    /// <summary>
    /// Error texts of Redis 8.12.1's vector set commands, verified against the pinned Redis.
    /// </summary>
    public static class VectorSetErrors
    {
        #region Public-Members

        /// <summary>
        /// Invalid <c>VALUES</c>, <c>FP32</c>, or <c>REDUCE</c> specification.
        /// </summary>
        public static string InvalidVectorSpecification => "ERR invalid vector specification";

        /// <summary>
        /// Unknown <c>VADD</c> option, or an option missing its value.
        /// </summary>
        public static string InvalidOptionAfterElement => "ERR invalid option after element";

        /// <summary>
        /// Invalid <c>EF</c> (not an integer, below 1, or above 1,000,000).
        /// </summary>
        public static string InvalidEf => "ERR invalid EF";

        /// <summary>
        /// Invalid <c>M</c> (not an integer, below 4, or above 4096).
        /// </summary>
        public static string InvalidM => "ERR invalid M";

        /// <summary>
        /// <c>VADD</c> quantization differs from the set's.
        /// </summary>
        public static string QuantizationMismatch => "ERR asked quantization mismatch with existing vector set";

        /// <summary>
        /// <c>VADD</c> M differs from the set's (the default 16 is compared when M is not given).
        /// </summary>
        public static string MMismatch => "ERR asked M value mismatch with existing vector set";

        /// <summary>
        /// <c>COPY</c> of a vector set: the module type has no copy callback, so Redis refuses it once the source exists
        /// and the destination check passes.
        /// </summary>
        public static string CopyNotSupported => "ERR not supported for this module key";

        /// <summary>
        /// <c>REDUCE</c> on a set created without it.
        /// </summary>
        public static string ProjectionOnSetWithout => "ERR cannot add projection to existing set without projection";

        /// <summary>
        /// <c>REDUCE</c> dimension differs from the set's.
        /// </summary>
        public static string ProjectionDimensionMismatch => "ERR projection dimension mismatch with existing set";

        /// <summary>
        /// <c>VSIM ... ELE</c> element missing.
        /// </summary>
        public static string ElementNotFound => "ERR element not found in set";

        /// <summary>
        /// Invalid <c>VSIM ... COUNT</c>.
        /// </summary>
        public static string InvalidCount => "ERR invalid COUNT";

        /// <summary>
        /// Invalid <c>VSIM ... EPSILON</c>.
        /// </summary>
        public static string InvalidEpsilon => "ERR invalid EPSILON";

        /// <summary>
        /// Invalid <c>VSIM ... FILTER-EF</c>.
        /// </summary>
        public static string InvalidFilterEf => "ERR invalid FILTER-EF";

        /// <summary>
        /// Unknown <c>VSIM</c> option.
        /// </summary>
        public static string VsimSyntax => "ERR syntax error in VSIM command";

        /// <summary>
        /// <c>VDIM</c> on a missing key.
        /// </summary>
        public static string KeyDoesNotExist => "ERR key does not exist";

        /// <summary>
        /// Unknown <c>VEMB</c> option.
        /// </summary>
        public static string InvalidOption => "ERR invalid option";

        /// <summary>
        /// <c>VRANDMEMBER</c> count not an integer.
        /// </summary>
        public static string CountNotInteger => "ERR COUNT value is not an integer";

        /// <summary>
        /// <c>VRANDMEMBER</c> count of <c>LLONG_MIN</c>.
        /// </summary>
        public static string CountOutOfRange => "ERR COUNT value is out of range";

        /// <summary>
        /// <c>VRANGE</c> count not an integer.
        /// </summary>
        public static string InvalidCountValue => "ERR invalid COUNT value";

        /// <summary>
        /// <c>VRANGE</c> bad start bound.
        /// </summary>
        public static string InvalidStartRange => "ERR invalid start range format";

        /// <summary>
        /// <c>VRANGE</c> bad end bound.
        /// </summary>
        public static string InvalidEndRange => "ERR invalid end range format";

        /// <summary>
        /// <c>VRANGE</c> with <c>+</c> first or <c>-</c> second.
        /// </summary>
        public static string RangeMinMaxPlacement => "ERR '-' can only be used as first argument, '+' only as second";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Wrong number of arguments. Module commands report their registered (upper-case) name, unlike core
        /// commands, which report the name in lower case.
        /// </summary>
        /// <param name="command">Command name.</param>
        /// <returns>Error text.</returns>
        public static string WrongArity(string command)
        {
            return "ERR wrong number of arguments for '" + command.ToUpperInvariant() + "' command";
        }

        /// <summary>
        /// Vector dimension differs from the set's.
        /// </summary>
        /// <param name="got">Dimension given.</param>
        /// <param name="expected">Set dimension.</param>
        /// <returns>Error text.</returns>
        public static string DimensionMismatch(long got, long expected)
        {
            return "ERR Vector dimension mismatch - got " + (int)got + " but set has " + (int)expected;
        }

        /// <summary>
        /// Input dimension differs from the projection's.
        /// </summary>
        /// <param name="got">Dimension given.</param>
        /// <param name="expected">Projection input dimension.</param>
        /// <returns>Error text.</returns>
        public static string ProjectionInputMismatch(long got, long expected)
        {
            return "ERR Input dimension mismatch for projection - got " + (int)got + " but projection expects " + (int)expected;
        }

        /// <summary>
        /// <c>FILTER</c> syntax error, quoting the expression from the error position.
        /// </summary>
        /// <param name="expression">Expression text (up to any NUL byte).</param>
        /// <returns>Error text.</returns>
        public static string FilterSyntax(string expression)
        {
            return "ERR syntax error in FILTER expression near: " + (expression ?? String.Empty);
        }

        #endregion
    }
}
