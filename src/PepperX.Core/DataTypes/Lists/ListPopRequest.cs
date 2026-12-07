namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Pop from one end (<c>LPOP</c>, <c>RPOP</c>). The list is deleted when emptied.
    /// </summary>
    public sealed class ListPopRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// End to pop from.
        /// </summary>
        public ListEndEnum End { get; set; } = ListEndEnum.Left;

        /// <summary>
        /// Count (0 or more), or null for one element replied as a bulk string.
        /// </summary>
        public long? Count { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
