namespace PepperX.Core.DataTypes.Engine
{
    using System.Collections.Generic;

    /// <summary>
    /// Base of every engine request. A request is plain data: the RESP layer and the command endpoints build it
    /// through the family parsers (<see cref="PepperX.Core.DataTypes.Parsing.DataTypeCommandParser"/>), and the
    /// engines may assume it is valid (the parsers apply Redis's argument checks and error texts).
    /// </summary>
    public abstract class DataTypeRequest
    {
        #region Public-Methods

        /// <summary>
        /// The keys the request touches in its context's container, in argument order with duplicates kept. The
        /// transaction hook and the RESP <c>WATCH</c>/key-extraction code use this; engines lock the distinct keys
        /// in ascending lock order (D8, D9).
        /// </summary>
        /// <returns>Keys.</returns>
        public abstract IReadOnlyList<string> GetKeys();

        #endregion
    }
}
