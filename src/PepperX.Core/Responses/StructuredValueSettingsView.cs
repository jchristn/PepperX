namespace PepperX.Core.Responses
{
    using PepperX.Core.Settings;

    /// <summary>
    /// The structured-value block of <c>GET /v1.0/admin/settings</c> (section 4): the <c>Storage</c> settings that
    /// govern data types.
    /// </summary>
    public class StructuredValueSettingsView
    {
        #region Public-Members

        /// <summary>
        /// <c>Storage.StructuredSnapshotDelaySeconds</c> (Durable; 0 is synchronous). Live.
        /// </summary>
        public int StructuredSnapshotDelaySeconds { get; set; } = 5;

        /// <summary>
        /// <c>Storage.MaxStructuredWriteBytes</c>: largest envelope written over REST, S3, WebSockets, or MCP. Live.
        /// </summary>
        public long MaxStructuredWriteBytes { get; set; } = 0;

        /// <summary>
        /// <c>Storage.MaxRenderMembers</c>: most members an envelope read renders. Live.
        /// </summary>
        public int MaxRenderMembers { get; set; } = 0;

        /// <summary>
        /// <c>Storage.MaxJsonDocumentBytes</c>: largest JSON document. Live.
        /// </summary>
        public long MaxJsonDocumentBytes { get; set; } = 0;

        /// <summary>
        /// <c>Storage.VectorExactScanThreshold</c> (Durable): vector sets below this size use an exact scan. Live.
        /// </summary>
        public int VectorExactScanThreshold { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StructuredValueSettingsView()
        {
        }

        /// <summary>
        /// Build from storage settings.
        /// </summary>
        /// <param name="storage">Storage settings.</param>
        /// <returns>View.</returns>
        public static StructuredValueSettingsView FromSettings(StorageSettings storage)
        {
            if (storage == null) return new StructuredValueSettingsView();
            return new StructuredValueSettingsView
            {
                StructuredSnapshotDelaySeconds = storage.StructuredSnapshotDelaySeconds,
                MaxStructuredWriteBytes = storage.MaxStructuredWriteBytes,
                MaxRenderMembers = storage.MaxRenderMembers,
                MaxJsonDocumentBytes = storage.MaxJsonDocumentBytes,
                VectorExactScanThreshold = storage.VectorExactScanThreshold
            };
        }

        #endregion
    }
}
