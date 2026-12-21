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
        SnapshotManifest
    }
}
