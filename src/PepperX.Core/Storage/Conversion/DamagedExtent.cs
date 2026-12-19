namespace PepperX.Core.Storage.Conversion
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// An extent whose old file cannot be converted.
    /// </summary>
    public sealed class DamagedExtent
    {
        /// <summary>
        /// The row.
        /// </summary>
        public Extent Extent { get; }

        /// <summary>
        /// What is wrong with the file.
        /// </summary>
        public string Reason { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="extent">The row.</param>
        /// <param name="reason">What is wrong with the file.</param>
        public DamagedExtent(Extent extent, string reason)
        {
            Extent = extent ?? throw new ArgumentNullException(nameof(extent));
            Reason = reason ?? throw new ArgumentNullException(nameof(reason));
        }
    }
}
