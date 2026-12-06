namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Pop from one list and push onto another, atomically (<c>LMOVE</c>, <c>RPOPLPUSH</c>; the try step of
    /// <c>BLMOVE</c> and <c>BRPOPLPUSH</c>). Source and destination may be the same list (rotation).
    /// </summary>
    public sealed class ListMoveRequest : DataTypeRequest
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
