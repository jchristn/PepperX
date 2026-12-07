namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Standard 11-character geohash strings, null for a missing member.
    /// </summary>
    public sealed class GeoHashResult
    {
        #region Public-Members

        /// <summary>
        /// Hashes in member order.
        /// </summary>
        public List<string?> Hashes { get; set; } = new List<string?>();

        #endregion
    }
}
