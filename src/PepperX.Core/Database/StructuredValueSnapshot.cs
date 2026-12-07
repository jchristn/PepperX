namespace PepperX.Core.Database
{
    using System;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Models;

    /// <summary>
    /// A structured value read at one instant: its extents row and every member.
    /// </summary>
    public sealed class StructuredValueSnapshot
    {
        #region Public-Members

        /// <summary>
        /// The extents row as of the read, including <see cref="Extent.Version"/>, labels, and tags.
        /// </summary>
        public Extent Extent { get; }

        /// <summary>
        /// Every member of the value, in canonical order.
        /// </summary>
        public ValueEnvelope Value { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a snapshot.
        /// </summary>
        /// <param name="extent">Extents row.</param>
        /// <param name="value">Members.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public StructuredValueSnapshot(Extent extent, ValueEnvelope value)
        {
            Extent = extent ?? throw new ArgumentNullException(nameof(extent));
            Value = value ?? throw new ArgumentNullException(nameof(value));
        }

        #endregion
    }
}
