namespace PepperX.Core.Enums
{
    /// <summary>
    /// The shape of a geospatial search area.
    /// </summary>
    public enum GeoShapeEnum
    {
        /// <summary>
        /// <c>BYRADIUS</c> (and <c>GEORADIUS*</c>).
        /// </summary>
        Radius,

        /// <summary>
        /// <c>BYBOX</c>.
        /// </summary>
        Box
    }
}
