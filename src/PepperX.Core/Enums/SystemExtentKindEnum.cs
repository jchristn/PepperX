namespace PepperX.Core.Enums
{
    /// <summary>
    /// What an extent that no client wrote holds.
    /// </summary>
    public enum SystemExtentKindEnum
    {
        /// <summary>
        /// One part of a multipart upload.
        /// </summary>
        Part,

        /// <summary>
        /// The export of a backup.
        /// </summary>
        BackupExport,

        /// <summary>
        /// The settings of a container.
        /// </summary>
        ContainerManifest,

        /// <summary>
        /// The function libraries of one scope.
        /// </summary>
        FunctionManifest,

        /// <summary>
        /// A changed expiration time of an object.
        /// </summary>
        ExpiryRecord,

        /// <summary>
        /// The manifest of a container snapshot: its record and every entry, so a rebuild from storage alone restores it.
        /// </summary>
        SnapshotManifest,

        /// <summary>
        /// A segment of object manifest records (archive/FILE_PROTOCOLS_PLAN.md FP1.5): scope is the container, name the segment
        /// number. Holds what extent headers cannot say: piece lists, inline content, and attribute, rename, and delete
        /// changes, so a rebuild restores them.
        /// </summary>
        ObjectManifest
    }
}
