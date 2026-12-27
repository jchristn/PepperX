namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The <c>Files</c> block of the settings response: how file content, folders, and locks are kept.
    /// </summary>
    public class FilesSettings
    {
        #region Public-Members

        /// <summary>
        /// Size of the pieces that content is cut into, for containers created without their own (<c>Files.PieceBytes</c>).
        /// </summary>
        public int PieceBytes { get; set; } = 4194304;

        /// <summary>
        /// Largest file content kept in the database row, in bytes (<c>Files.InlineMaxBytes</c>).
        /// </summary>
        public int InlineMaxBytes { get; set; } = 4096;

        /// <summary>
        /// Changes of an object between full manifest records (<c>Files.ManifestCheckpointEvery</c>).
        /// </summary>
        public int ManifestCheckpointEvery { get; set; } = 64;

        /// <summary>
        /// Permission bits of a file written without any, as a decimal number: 420 is octal 0644 (<c>Files.DefaultFileMode</c>).
        /// </summary>
        public int DefaultFileMode { get; set; } = 420;

        /// <summary>
        /// Permission bits of a folder created without any, as a decimal number: 493 is octal 0755 (<c>Files.DefaultDirectoryMode</c>).
        /// </summary>
        public int DefaultDirectoryMode { get; set; } = 493;

        /// <summary>
        /// Owner of an object written without one (<c>Files.DefaultUid</c>).
        /// </summary>
        public long DefaultUid { get; set; } = 0;

        /// <summary>
        /// Group of an object written without one (<c>Files.DefaultGid</c>).
        /// </summary>
        public long DefaultGid { get; set; } = 0;

        /// <summary>
        /// Seconds between checks whether every controller supports partial content (<c>Files.FeatureCheckIntervalSeconds</c>).
        /// </summary>
        public int FeatureCheckIntervalSeconds { get; set; } = 30;

        /// <summary>
        /// Resolved paths each controller keeps (<c>Files.EntryCacheEntries</c>).
        /// </summary>
        public int EntryCacheEntries { get; set; } = 100000;

        /// <summary>
        /// Bytes of not yet stable writes a controller keeps in memory (<c>Files.WriteBackMaxBytes</c>).
        /// </summary>
        public long WriteBackMaxBytes { get; set; } = 268435456;

        /// <summary>
        /// Milliseconds such a write waits at most before it is stored (<c>Files.WriteBackMaxAgeMs</c>).
        /// </summary>
        public int WriteBackMaxAgeMs { get; set; } = 5000;

        /// <summary>
        /// Bytes per second that compaction of small pieces may rewrite. 0 when it is off (<c>Files.CompactionMaxBytesPerSecond</c>).
        /// </summary>
        public long CompactionMaxBytesPerSecond { get; set; } = 67108864;

        /// <summary>
        /// Seconds a lock of a controller that stopped is kept (<c>Files.LockLeaseSeconds</c>).
        /// </summary>
        public int LockLeaseSeconds { get; set; } = 90;

        /// <summary>
        /// Keys that one step of a folder rename moves (<c>Files.RenameBatchKeys</c>).
        /// </summary>
        public int RenameBatchKeys { get; set; } = 1000;

        /// <summary>
        /// Folder renames a controller works on at once (<c>Files.RenameWorkers</c>).
        /// </summary>
        public int RenameWorkers { get; set; } = 2;

        /// <summary>
        /// Seconds between passes that remove the content of deleted files (<c>Files.DeferredDeleteIntervalSeconds</c>).
        /// </summary>
        public int DeferredDeleteIntervalSeconds { get; set; } = 10;

        /// <summary>
        /// Files that one such pass takes (<c>Files.DeferredDeleteBatchSize</c>).
        /// </summary>
        public int DeferredDeleteBatchSize { get; set; } = 100;

        /// <summary>
        /// Workers that remove such content (<c>Files.DeferredDeleteWorkers</c>).
        /// </summary>
        public int DeferredDeleteWorkers { get; set; } = 1;

        /// <summary>
        /// Links one path may pass through (<c>Files.MaxSymlinkDepth</c>).
        /// </summary>
        public int MaxSymlinkDepth { get; set; } = 40;

        /// <summary>
        /// Most names a file can have (<c>Files.MaxLinkCount</c>).
        /// </summary>
        public long MaxLinkCount { get; set; } = 65000;

        /// <summary>
        /// Whether POSIX mode bits are checked for file protocol requests (<c>Files.EnforceModeBits</c>).
        /// </summary>
        public bool EnforceModeBits { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FilesSettings()
        {
        }

        #endregion
    }
}
