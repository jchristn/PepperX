namespace PepperX.Core.DataTypes.SortedSets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Store a range into a destination, replacing any type (<c>ZRANGESTORE</c>).
    /// </summary>
    public sealed class SortedSetRangeStoreRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Destination key.
        /// </summary>
        public string Destination { get; set; } = String.Empty;

        /// <summary>
        /// Source key.
        /// </summary>
        public string Source { get; set; } = String.Empty;

        /// <summary>
        /// The range.
        /// </summary>
        public SortedSetRangeQuery Query { get; set; } = new SortedSetRangeQuery();

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.Add(Destination);
            keys.Add(Source);
            return keys;
        }

        #endregion
    }
}
