namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Distance between two members (<c>GEODIST</c>).
    /// </summary>
    public sealed class GeoDistanceRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// First member.
        /// </summary>
        public byte[] FirstMember { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Second member.
        /// </summary>
        public byte[] SecondMember { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Unit.
        /// </summary>
        public GeoUnitEnum Unit { get; set; } = GeoUnitEnum.Meters;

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
