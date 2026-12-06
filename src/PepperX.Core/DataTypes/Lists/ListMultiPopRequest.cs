namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Pop from the first non-empty list of several (<c>LMPOP</c>; the try step of <c>BLPOP</c>, <c>BRPOP</c>,
    /// and <c>BLMPOP</c>).
    /// </summary>
    public sealed class ListMultiPopRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Keys in order.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        /// <summary>
        /// End to pop from.
        /// </summary>
        public ListEndEnum End { get; set; } = ListEndEnum.Left;

        /// <summary>
        /// Elements to pop, at least 1.
        /// </summary>
        public long Count { get; set; } = 1;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.AddRange(Keys);
            return keys;
        }

        #endregion
    }
}
