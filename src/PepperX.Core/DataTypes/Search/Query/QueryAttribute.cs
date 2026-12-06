namespace PepperX.Core.DataTypes.Search.Query
{
    using System;

    /// <summary>
    /// One <c>$name: value</c> query attribute (<c>QueryAttribute</c>).
    /// </summary>
    internal sealed class QueryAttribute
    {
        #region Internal-Members

        /// <summary>
        /// Name.
        /// </summary>
        internal string Name = String.Empty;

        /// <summary>
        /// Value (as a C string).
        /// </summary>
        internal string Value = String.Empty;

        /// <summary>
        /// Value length in bytes as RediSearch counts it (may exceed the C string).
        /// </summary>
        internal int ValueLen = 0;

        #endregion
    }
}
