namespace PepperX.Core.DataTypes.Geo
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A geo search: a centre (a member or a position), a shape, an order, and a count (<c>GEOSEARCH</c>,
    /// <c>GEORADIUS*</c>).
    /// </summary>
    public sealed class GeoSearchQuery
    {
        #region Public-Members

        /// <summary>
        /// Centre member (<c>FROMMEMBER</c>, <c>GEORADIUSBYMEMBER</c>), or null to use the coordinates.
        /// </summary>
        public byte[]? FromMember { get; set; }

        /// <summary>
        /// Centre longitude (<c>FROMLONLAT</c>).
        /// </summary>
        public double FromLongitude { get; set; }

        /// <summary>
        /// Centre latitude.
        /// </summary>
        public double FromLatitude { get; set; }

        /// <summary>
        /// Shape.
        /// </summary>
        public GeoShapeEnum Shape { get; set; } = GeoShapeEnum.Radius;

        /// <summary>
        /// Radius in <see cref="Unit"/>.
        /// </summary>
        public double Radius { get; set; }

        /// <summary>
        /// Box width in <see cref="Unit"/>.
        /// </summary>
        public double Width { get; set; }

        /// <summary>
        /// Box height in <see cref="Unit"/>.
        /// </summary>
        public double Height { get; set; }

        /// <summary>
        /// Unit for the shape and returned distances.
        /// </summary>
        public GeoUnitEnum Unit { get; set; } = GeoUnitEnum.Meters;

        /// <summary>
        /// Order by distance (<c>ASC</c>/<c>DESC</c>); <see cref="SortOrderEnum.None"/> leaves Redis's unsorted
        /// order.
        /// </summary>
        public SortOrderEnum Order { get; set; } = SortOrderEnum.None;

        /// <summary>
        /// Results at most (<c>COUNT</c>), or 0 for no limit.
        /// </summary>
        public long Count { get; set; }

        /// <summary>
        /// Stop once <see cref="Count"/> matches are found (<c>ANY</c>).
        /// </summary>
        public bool Any { get; set; }

        #endregion
    }
}
