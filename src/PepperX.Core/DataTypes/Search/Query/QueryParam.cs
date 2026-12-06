namespace PepperX.Core.DataTypes.Search.Query
{
    using System;

    /// <summary>
    /// A <c>$param</c> reference in a parsed node (<c>Param</c>), resolved after parsing from <c>PARAMS</c>. The
    /// setters write the resolved value into the node, as RediSearch writes through its target pointers.
    /// </summary>
    internal sealed class QueryParam
    {
        #region Internal-Members

        /// <summary>
        /// Kind.
        /// </summary>
        internal QueryParamTypeEnum Type = QueryParamTypeEnum.None;

        /// <summary>
        /// Parameter name.
        /// </summary>
        internal string Name = String.Empty;

        /// <summary>
        /// Sign (-1 for <c>-$p</c>).
        /// </summary>
        internal int Sign = 1;

        /// <summary>
        /// Receives text values.
        /// </summary>
        internal Action<string>? SetText = null;

        /// <summary>
        /// Receives numbers.
        /// </summary>
        internal Action<double>? SetNumber = null;

        /// <summary>
        /// Receives integers.
        /// </summary>
        internal Action<long>? SetInteger = null;

        /// <summary>
        /// Receives raw bytes.
        /// </summary>
        internal Action<byte[]>? SetBytes = null;

        /// <summary>
        /// What the parameter fills (for example <c>vector</c>), used by the explainer.
        /// </summary>
        internal string Target = String.Empty;

        #endregion
    }
}
