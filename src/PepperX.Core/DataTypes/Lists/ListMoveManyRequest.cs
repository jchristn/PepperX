namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Move several elements between lists (<c>LMOVEM</c>, Redis 8.10; the try step of <c>BLMOVEM</c>).
    /// </summary>
    public sealed class ListMoveManyRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Source key.
        /// </summary>
        public string Source { get; set; } = String.Empty;

        /// <summary>
        /// Destination key.
        /// </summary>
        public string Destination { get; set; } = String.Empty;

        /// <summary>
        /// End to pop from.
        /// </summary>
        public ListEndEnum From { get; set; } = ListEndEnum.Left;

        /// <summary>
        /// End to push onto.
        /// </summary>
        public ListEndEnum To { get; set; } = ListEndEnum.Left;

        /// <summary>
        /// How many to move.
        /// </summary>
        public ListMoveCountModeEnum CountMode { get; set; } = ListMoveCountModeEnum.One;

        /// <summary>
        /// Count for <c>COUNT</c> or <c>EXACTLY</c> (at least 1).
        /// </summary>
        public long Count { get; set; } = 1;

        /// <summary>
        /// Placement order (<c>OBO</c> or <c>BULK</c>).
        /// </summary>
        public ListMoveOrderEnum Order { get; set; } = ListMoveOrderEnum.OneByOne;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.Add(Source);
            keys.Add(Destination);
            return keys;
        }

        #endregion
    }
}
