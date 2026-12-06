namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Copy a value, with its expiry, to another key, optionally in the container mapped to another RESP database
    /// (<c>COPY</c>). The copy is independent of the source.
    /// </summary>
    public sealed class KeyCopyRequest : DataTypeRequest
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
        /// RESP database index of the destination (<c>DB</c>), resolved through
        /// <see cref="DataTypeContext.ContainerResolver"/>; null for the same container. The engine locks the
        /// destination in that container itself.
        /// </summary>
        public int? DestinationDatabase { get; set; }

        /// <summary>
        /// Replace an existing destination (<c>REPLACE</c>).
        /// </summary>
        public bool Replace { get; set; }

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
