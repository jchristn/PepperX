namespace PepperX.Core.DataTypes
{
    /// <summary>
    /// BITFIELD overflow behavior.
    /// </summary>
    public enum BitFieldOverflowEnum
    {
        /// <summary>
        /// Wrap around (the default).
        /// </summary>
        Wrap,

        /// <summary>
        /// Saturate at the type's minimum or maximum.
        /// </summary>
        Sat,

        /// <summary>
        /// Do nothing and return nil.
        /// </summary>
        Fail
    }
}
