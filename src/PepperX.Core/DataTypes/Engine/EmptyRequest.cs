namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A request with no arguments (<c>DBSIZE</c>, <c>RANDOMKEY</c>, <c>HELP</c> subcommands).
    /// </summary>
    public sealed class EmptyRequest : DataTypeRequest
    {
        #region Public-Members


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
