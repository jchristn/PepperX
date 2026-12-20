namespace PepperX.Core.Storage.Conversion
{
    using System.Collections.Generic;

    /// <summary>
    /// What a run of the conversion did.
    /// </summary>
    public sealed class ConversionReport
    {
        /// <summary>
        /// Rows that were converted, or checked.
        /// </summary>
        public long Extents { get; set; } = 0;

        /// <summary>
        /// Bytes that were copied, or read.
        /// </summary>
        public long Bytes { get; set; } = 0;

        /// <summary>
        /// Extents whose old file cannot be converted.
        /// </summary>
        public List<DamagedExtent> Damaged { get; } = new List<DamagedExtent>();

        /// <summary>
        /// Manifests, exports, and staged parts that cannot be converted.
        /// </summary>
        public List<string> Problems { get; } = new List<string>();

        /// <summary>
        /// Old extent files that no row names. They are not converted.
        /// </summary>
        public List<string> Unreferenced { get; } = new List<string>();
    }
}
