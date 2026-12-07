namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Add or update members of a geo index stored as a sorted set (<c>GEOADD</c>).
    /// </summary>
    public sealed class GeoAddRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Points.
        /// </summary>
        public List<GeoPoint> Points { get; set; } = new List<GeoPoint>();

        /// <summary>
        /// <c>NX</c>.
        /// </summary>
        public bool OnlyIfNew { get; set; }

        /// <summary>
        /// <c>XX</c>.
        /// </summary>
        public bool OnlyIfExists { get; set; }

        /// <summary>
        /// <c>CH</c>.
        /// </summary>
        public bool ReturnChanged { get; set; }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
