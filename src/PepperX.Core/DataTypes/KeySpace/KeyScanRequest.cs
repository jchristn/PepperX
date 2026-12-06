namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One page of a key scan of the container (<c>SCAN</c>).
    /// </summary>
    public sealed class KeyScanRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Cursor from the previous page, or 0 to start. Every key present for the whole scan is returned at
        /// least once.
        /// </summary>
        public ulong Cursor { get; set; }

        /// <summary>
        /// Glob pattern, or null for all keys.
        /// </summary>
        public byte[]? Pattern { get; set; }

        /// <summary>
        /// Work hint, at least 1.
        /// </summary>
        public long Count { get; set; } = 10;

        /// <summary>
        /// Only keys whose Redis type name equals this (<c>TYPE</c>, case-insensitive), or null for all. An
        /// unknown name matches nothing.
        /// </summary>
        public string? TypeName { get; set; }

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
