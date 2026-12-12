namespace PepperX.Core.Enums
{
    /// <summary>
    /// What a versioning telemetry count records (S3_VERSIONING_PLAN.md V12), passed to
    /// <c>PepperXTelemetry.RecordVersioning</c>. Each kind is its own counter on the <c>PepperX</c> meter.
    /// </summary>
    public enum VersioningTelemetryKindEnum
    {
        /// <summary>
        /// A version became noncurrent because a write or delete superseded it and it was kept
        /// (<c>pepperx.versioning.versions_created</c>).
        /// </summary>
        VersionCreated,

        /// <summary>
        /// A delete without a version ID left a delete marker (<c>pepperx.versioning.delete_markers_created</c>).
        /// </summary>
        DeleteMarkerCreated,

        /// <summary>
        /// A version or delete marker was removed by a delete that named its version ID
        /// (<c>pepperx.versioning.versions_deleted_permanently</c>).
        /// </summary>
        VersionDeletedPermanently,

        /// <summary>
        /// A noncurrent version or an expired delete marker was removed by the retention sweep
        /// (<c>pepperx.versioning.versions_removed_by_retention</c>).
        /// </summary>
        VersionRemovedByRetention
    }
}
