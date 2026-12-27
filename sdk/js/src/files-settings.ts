/**
 * The `Files` block of the settings response and the flat `Files*` fields of a settings update.
 */

/** The `Files` block of the settings response: how file content, folders, and locks are kept. */
export interface FilesSettings {
  /** Size of the pieces that content is cut into, for containers created without their own (`Files.PieceBytes`). */
  pieceBytes: number;
  /** Largest file content kept in the database row, in bytes (`Files.InlineMaxBytes`). */
  inlineMaxBytes: number;
  /** Changes of an object between full manifest records (`Files.ManifestCheckpointEvery`). */
  manifestCheckpointEvery: number;
  /** Permission bits of a file written without any, as a decimal number: 420 is octal 0644 (`Files.DefaultFileMode`). */
  defaultFileMode: number;
  /** Permission bits of a folder created without any, as a decimal number: 493 is octal 0755 (`Files.DefaultDirectoryMode`). */
  defaultDirectoryMode: number;
  /** Owner of an object written without one (`Files.DefaultUid`). */
  defaultUid: number;
  /** Group of an object written without one (`Files.DefaultGid`). */
  defaultGid: number;
  /** Seconds between checks whether every controller supports partial content (`Files.FeatureCheckIntervalSeconds`). */
  featureCheckIntervalSeconds: number;
  /** Resolved paths each controller keeps (`Files.EntryCacheEntries`). */
  entryCacheEntries: number;
  /** Bytes of not yet stable writes a controller keeps in memory (`Files.WriteBackMaxBytes`). */
  writeBackMaxBytes: number;
  /** Milliseconds such a write waits at most before it is stored (`Files.WriteBackMaxAgeMs`). */
  writeBackMaxAgeMs: number;
  /** Bytes per second that compaction of small pieces may rewrite. 0 when it is off (`Files.CompactionMaxBytesPerSecond`). */
  compactionMaxBytesPerSecond: number;
  /** Seconds a lock of a controller that stopped is kept (`Files.LockLeaseSeconds`). */
  lockLeaseSeconds: number;
  /** Keys that one step of a folder rename moves (`Files.RenameBatchKeys`). */
  renameBatchKeys: number;
  /** Folder renames a controller works on at once (`Files.RenameWorkers`). */
  renameWorkers: number;
  /** Seconds between passes that remove the content of deleted files (`Files.DeferredDeleteIntervalSeconds`). */
  deferredDeleteIntervalSeconds: number;
  /** Files that one such pass takes (`Files.DeferredDeleteBatchSize`). */
  deferredDeleteBatchSize: number;
  /** Workers that remove such content (`Files.DeferredDeleteWorkers`). */
  deferredDeleteWorkers: number;
  /** Links one path may pass through (`Files.MaxSymlinkDepth`). */
  maxSymlinkDepth: number;
  /** Most names a file can have (`Files.MaxLinkCount`). */
  maxLinkCount: number;
  /** Whether POSIX mode bits are checked for file protocol requests (`Files.EnforceModeBits`). */
  enforceModeBits: boolean;
}

/** Map the `Files` block of the settings response. */
export function toFilesSettings(data: Record<string, any> | null | undefined): FilesSettings {
  const d = data ?? {};
  return {
    pieceBytes: d.PieceBytes ?? 4194304,
    inlineMaxBytes: d.InlineMaxBytes ?? 4096,
    manifestCheckpointEvery: d.ManifestCheckpointEvery ?? 64,
    defaultFileMode: d.DefaultFileMode ?? 420,
    defaultDirectoryMode: d.DefaultDirectoryMode ?? 493,
    defaultUid: d.DefaultUid ?? 0,
    defaultGid: d.DefaultGid ?? 0,
    featureCheckIntervalSeconds: d.FeatureCheckIntervalSeconds ?? 30,
    entryCacheEntries: d.EntryCacheEntries ?? 100000,
    writeBackMaxBytes: d.WriteBackMaxBytes ?? 268435456,
    writeBackMaxAgeMs: d.WriteBackMaxAgeMs ?? 5000,
    compactionMaxBytesPerSecond: d.CompactionMaxBytesPerSecond ?? 67108864,
    lockLeaseSeconds: d.LockLeaseSeconds ?? 90,
    renameBatchKeys: d.RenameBatchKeys ?? 1000,
    renameWorkers: d.RenameWorkers ?? 2,
    deferredDeleteIntervalSeconds: d.DeferredDeleteIntervalSeconds ?? 10,
    deferredDeleteBatchSize: d.DeferredDeleteBatchSize ?? 100,
    deferredDeleteWorkers: d.DeferredDeleteWorkers ?? 1,
    maxSymlinkDepth: d.MaxSymlinkDepth ?? 40,
    maxLinkCount: d.MaxLinkCount ?? 65000,
    enforceModeBits: d.EnforceModeBits ?? true,
  };
}

/** Flat settings-update names for the Files block, camelCase to wire. */
export const filesSettingsUpdateNames = {
  filesPieceBytes: 'FilesPieceBytes',
  filesInlineMaxBytes: 'FilesInlineMaxBytes',
  filesManifestCheckpointEvery: 'FilesManifestCheckpointEvery',
  filesDefaultFileMode: 'FilesDefaultFileMode',
  filesDefaultDirectoryMode: 'FilesDefaultDirectoryMode',
  filesDefaultUid: 'FilesDefaultUid',
  filesDefaultGid: 'FilesDefaultGid',
  filesFeatureCheckIntervalSeconds: 'FilesFeatureCheckIntervalSeconds',
  filesEntryCacheEntries: 'FilesEntryCacheEntries',
  filesWriteBackMaxBytes: 'FilesWriteBackMaxBytes',
  filesWriteBackMaxAgeMs: 'FilesWriteBackMaxAgeMs',
  filesCompactionMaxBytesPerSecond: 'FilesCompactionMaxBytesPerSecond',
  filesLockLeaseSeconds: 'FilesLockLeaseSeconds',
  filesRenameBatchKeys: 'FilesRenameBatchKeys',
  filesRenameWorkers: 'FilesRenameWorkers',
  filesDeferredDeleteIntervalSeconds: 'FilesDeferredDeleteIntervalSeconds',
  filesDeferredDeleteBatchSize: 'FilesDeferredDeleteBatchSize',
  filesDeferredDeleteWorkers: 'FilesDeferredDeleteWorkers',
  filesMaxSymlinkDepth: 'FilesMaxSymlinkDepth',
  filesMaxLinkCount: 'FilesMaxLinkCount',
  filesEnforceModeBits: 'FilesEnforceModeBits',
} as const;

/** The flat Files fields of a settings update; only the fields that are set are sent. */
export interface FilesSettingsUpdate {
  /** `Files.PieceBytes`, 1048576 to 67108864. Live, for new containers. */
  filesPieceBytes?: number;
  /** `Files.InlineMaxBytes`, 0 (never) to 65536. Live, for content written afterwards. */
  filesInlineMaxBytes?: number;
  /** `Files.ManifestCheckpointEvery`, 1 to 4096. Live. */
  filesManifestCheckpointEvery?: number;
  /** `Files.DefaultFileMode`, a decimal number, 0 to 4095 (octal 07777); octal 0644 is 420. Live, for files written afterwards. */
  filesDefaultFileMode?: number;
  /** `Files.DefaultDirectoryMode`, a decimal number, 0 to 4095 (octal 07777); octal 0755 is 493. Live, for folders created afterwards. */
  filesDefaultDirectoryMode?: number;
  /** `Files.DefaultUid`, 0 to 4294967294. Live, for objects written afterwards. */
  filesDefaultUid?: number;
  /** `Files.DefaultGid`, 0 to 4294967294. Live, for objects written afterwards. */
  filesDefaultGid?: number;
  /** `Files.FeatureCheckIntervalSeconds`, 1 to 3600. Live. */
  filesFeatureCheckIntervalSeconds?: number;
  /** `Files.EntryCacheEntries`, 0 (off) to 10000000. Live. */
  filesEntryCacheEntries?: number;
  /** `Files.WriteBackMaxBytes`, 16777216 to 17179869184. Live. */
  filesWriteBackMaxBytes?: number;
  /** `Files.WriteBackMaxAgeMs`, 100 to 60000. Live. */
  filesWriteBackMaxAgeMs?: number;
  /** `Files.CompactionMaxBytesPerSecond`, 0 (off) to 4294967296. Live. */
  filesCompactionMaxBytesPerSecond?: number;
  /** `Files.LockLeaseSeconds`, 15 to 600. Live. */
  filesLockLeaseSeconds?: number;
  /** `Files.RenameBatchKeys`, 10 to 100000. Live. */
  filesRenameBatchKeys?: number;
  /** `Files.RenameWorkers`, 0 to 16. At the next start. */
  filesRenameWorkers?: number;
  /** `Files.DeferredDeleteIntervalSeconds`, 1 to 3600. Live. */
  filesDeferredDeleteIntervalSeconds?: number;
  /** `Files.DeferredDeleteBatchSize`, 1 to 10000. Live. */
  filesDeferredDeleteBatchSize?: number;
  /** `Files.DeferredDeleteWorkers`, 0 to 16. At the next start. */
  filesDeferredDeleteWorkers?: number;
  /** `Files.MaxSymlinkDepth`: links one path may pass through, 1 to 255. Live. */
  filesMaxSymlinkDepth?: number;
  /** `Files.MaxLinkCount`: most names a file can have, 2 to 4294967294. Live. */
  filesMaxLinkCount?: number;
  /** `Files.EnforceModeBits`: check POSIX mode bits for file protocol requests. Live. */
  filesEnforceModeBits?: boolean;
}
