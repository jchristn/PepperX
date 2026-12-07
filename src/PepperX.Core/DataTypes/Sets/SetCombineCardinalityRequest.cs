namespace PepperX.Core.DataTypes.Sets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Cardinality of set algebra (<c>SINTERCARD</c>, <c>SUNIONCARD</c>, <c>SDIFFCARD</c>).
    /// </summary>
    public sealed class SetCombineCardinalityRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Operation.
        /// </summary>
        public SetOperationEnum Operation { get; set; } = SetOperationEnum.Intersect;

        /// <summary>
        /// Keys.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        /// <summary>
        /// Stop counting at this value (<c>LIMIT</c>; 0 means no limit).
        /// </summary>
        public long Limit { get; set; }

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
