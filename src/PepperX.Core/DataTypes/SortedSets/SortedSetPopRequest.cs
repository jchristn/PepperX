namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Pop the lowest or highest members (<c>ZPOPMIN</c>, <c>ZPOPMAX</c>).
    /// </summary>
    public sealed class SortedSetPopRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Which end.
        /// </summary>
        public SortedSetEndEnum End { get; set; } = SortedSetEndEnum.Min;

        /// <summary>
        /// Count, or null for one (whose RESP3 reply is a flat pair).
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
