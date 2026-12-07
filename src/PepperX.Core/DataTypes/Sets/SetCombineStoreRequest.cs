namespace PepperX.Core.DataTypes.Sets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set algebra stored into a destination, replacing any type; an empty result deletes it (<c>SUNIONSTORE</c>,
    /// <c>SINTERSTORE</c>, <c>SDIFFSTORE</c>).
    /// </summary>
    public sealed class SetCombineStoreRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Operation.
        /// </summary>
        public SetOperationEnum Operation { get; set; } = SetOperationEnum.Union;

        /// <summary>
        /// Destination key.
        /// </summary>
        public string Destination { get; set; } = String.Empty;

        /// <summary>
        /// Source keys.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            keys.Add(Destination);
            keys.AddRange(Keys);
            return keys;
        }

        #endregion
    }
}
