namespace PepperX.Core.DataTypes.Sets
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set algebra over several keys (<c>SUNION</c>, <c>SINTER</c>, <c>SDIFF</c>). Missing keys are empty sets.
    /// </summary>
    public sealed class SetCombineRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Operation.
        /// </summary>
        public SetOperationEnum Operation { get; set; } = SetOperationEnum.Union;

        /// <summary>
        /// Keys in order (the first is the minuend for a difference).
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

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
