namespace PepperX.Core.DataTypes.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A glob pattern over the container's keys (<c>KEYS</c>).
    /// </summary>
    public sealed class KeyPatternRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Glob pattern (<see cref="GlobPattern"/> syntax).
        /// </summary>
        public byte[] Pattern { get; set; } = Array.Empty<byte>();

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
