namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Delete every key in the container (<c>FLUSHDB</c>) or in every RESP-mapped container (<c>FLUSHALL</c>).
    /// </summary>
    public sealed class KeyFlushRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Mode as given.
        /// </summary>
        public FlushModeEnum Mode { get; set; } = FlushModeEnum.Default;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return Array.Empty<string>();
        }

        #endregion
    }
}
