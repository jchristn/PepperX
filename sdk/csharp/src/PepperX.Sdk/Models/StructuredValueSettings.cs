namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The <c>StructuredValues</c> block of the settings response: limits and timing for structured values.
    /// </summary>
    public class StructuredValueSettings
    {
        #region Public-Members

        /// <summary>Seconds a changed structured value waits before its Durable snapshot is written.</summary>
        public int StructuredSnapshotDelaySeconds { get; set; } = 0;

        /// <summary>Largest envelope write in bytes.</summary>
        public long MaxStructuredWriteBytes { get; set; } = 0;

        /// <summary>Most members rendered in one envelope read before it is truncated.</summary>
        public int MaxRenderMembers { get; set; } = 0;

        /// <summary>Largest JSON document in bytes.</summary>
        public long MaxJsonDocumentBytes { get; set; } = 0;

        /// <summary>Vector sets at or below this size are searched exactly.</summary>
        public int VectorExactScanThreshold { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public StructuredValueSettings()
        {
        }

        #endregion
    }
}
