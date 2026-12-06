namespace PepperX.Core.DataTypes.Rdb
{
    using System;

    /// <summary>
    /// A malformed RDB value: a truncated or corrupt payload, an invalid listpack, intset, ziplist, or LZF block, or
    /// an RDB type PepperX cannot load. <c>RESTORE</c> reports it as Redis does, with <c>ERR Bad data format</c>; the
    /// message says what was wrong, for logs and tests.
    /// </summary>
    public sealed class RdbFormatException : Exception
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="message">What was wrong.</param>
        public RdbFormatException(string message) : base(message)
        {
        }

        #endregion
    }
}
