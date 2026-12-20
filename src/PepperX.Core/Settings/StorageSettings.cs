namespace PepperX.Core.Settings
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Extent storage configuration and object/metadata size limits.
    /// </summary>
    public class StorageSettings
    {
        #region Public-Members

        /// <summary>
        /// Storage driver to use. Default <see cref="StorageDriverTypeEnum.Distributed"/>.
        /// </summary>
        public StorageDriverTypeEnum Driver { get; set; } = StorageDriverTypeEnum.Distributed;

        /// <summary>
        /// Disk driver settings. Never null.
        /// </summary>
        public DiskStorageSettings Disk
        {
            get
            {
                return _Disk;
            }
            set
            {
                _Disk = value ?? new DiskStorageSettings();
            }
        }

        /// <summary>
        /// Storage nodes: where they are, and how the data on them is kept safe. Used when <see cref="Driver"/> is
        /// <see cref="StorageDriverTypeEnum.Distributed"/>. Never null.
        /// </summary>
        public DistributedStorageSettings Distributed
        {
            get
            {
                return _Distributed;
            }
            set
            {
                _Distributed = value ?? new DistributedStorageSettings();
            }
        }

        /// <summary>
        /// Memory-mode settings. Never null. Ignored in Durable mode.
        /// </summary>
        public MemoryStorageSettings Memory
        {
            get
            {
                return _Memory;
            }
            set
            {
                _Memory = value ?? new MemoryStorageSettings();
            }
        }

        /// <summary>
        /// Durable mode: seconds after a structured value changes before its extent snapshot is written.
        /// <c>0</c> writes the snapshot synchronously before the command returns. Clamped to the range 0 to
        /// 3,600. Default 5.
        /// </summary>
        public int StructuredSnapshotDelaySeconds
        {
            get
            {
                return _StructuredSnapshotDelaySeconds;
            }
            set
            {
                _StructuredSnapshotDelaySeconds = Math.Clamp(value, 0, 3600);
            }
        }

        /// <summary>
        /// Durable mode: seconds an extent intent row (written before its file, D37) may stay uncommitted before
        /// the janitor reclaims it and its file. Longer than any write can take. Clamped to the range 60 to
        /// 604,800. Default 3,600.
        /// </summary>
        public int PendingExtentTimeoutSeconds
        {
            get
            {
                return _PendingExtentTimeoutSeconds;
            }
            set
            {
                _PendingExtentTimeoutSeconds = Math.Clamp(value, 60, 604800);
            }
        }

        /// <summary>
        /// Seconds between passes of the version retention sweep (D4, S3_VERSIONING_PLAN.md V4), which permanently
        /// deletes noncurrent versions and lone delete markers that a container's retention settings expire. Clamped
        /// to the range 10 to 86,400. Default 300. Environment override
        /// <c>PEPPERX_VERSION_RETENTION_SWEEP_INTERVAL_SECONDS</c>.
        /// </summary>
        public int VersionRetentionSweepIntervalSeconds
        {
            get
            {
                return _VersionRetentionSweepIntervalSeconds;
            }
            set
            {
                _VersionRetentionSweepIntervalSeconds = Math.Clamp(value, 10, 86400);
            }
        }

        /// <summary>
        /// Largest JSON value envelope accepted on a write over REST, S3, WebSockets, or MCP, in bytes.
        /// Clamped to the range 1 KiB to 1 GiB. Default 64 MiB.
        /// </summary>
        public long MaxStructuredWriteBytes
        {
            get
            {
                return _MaxStructuredWriteBytes;
            }
            set
            {
                _MaxStructuredWriteBytes = Math.Clamp(value, 1024L, 1073741824L);
            }
        }

        /// <summary>
        /// Most members rendered in one JSON value envelope before it is truncated. Clamped to the range 1
        /// to 10,000,000. Default 100,000.
        /// </summary>
        public int MaxRenderMembers
        {
            get
            {
                return _MaxRenderMembers;
            }
            set
            {
                _MaxRenderMembers = Math.Clamp(value, 1, 10000000);
            }
        }

        /// <summary>
        /// Largest JSON document (the JSON data type) in bytes of canonical text. Clamped to the range 1 KiB
        /// to 1 GiB. Default 64 MiB.
        /// </summary>
        public long MaxJsonDocumentBytes
        {
            get
            {
                return _MaxJsonDocumentBytes;
            }
            set
            {
                _MaxJsonDocumentBytes = Math.Clamp(value, 1024L, 1073741824L);
            }
        }

        /// <summary>
        /// Durable mode: vector sets with fewer elements than this are searched exactly rather than through
        /// the per-node HNSW graph. Clamped to the range 0 to 1,000,000. Default 1,000.
        /// </summary>
        public int VectorExactScanThreshold
        {
            get
            {
                return _VectorExactScanThreshold;
            }
            set
            {
                _VectorExactScanThreshold = Math.Clamp(value, 0, 1000000);
            }
        }

        /// <summary>
        /// Whether to verify the payload checksum on every read. Default false (checksums are always verified
        /// during rehydration regardless of this setting).
        /// </summary>
        public bool VerifyChecksumOnRead { get; set; } = false;

        /// <summary>
        /// Maximum object payload size in bytes. Clamped to the range 1 to 1 TiB. Default 5 GiB.
        /// </summary>
        public long MaxObjectBytes
        {
            get
            {
                return _MaxObjectBytes;
            }
            set
            {
                _MaxObjectBytes = Math.Clamp(value, 1L, 1099511627776L);
            }
        }

        /// <summary>
        /// Maximum key length in bytes (the key's bytes, as RESP carries them). Clamped to the range 1 to 2048, which
        /// keeps a key inside PostgreSQL's B-tree tuple limit (about 2704 bytes with the container id). Default 1024.
        /// Enforced on every object write (REST, S3, WebSockets, MCP) in both modes, and on every Durable command that
        /// creates or renames a key; Memory-mode RESP and command-interface writes are bounded only by
        /// <c>Resp.MaxValueBytes</c>, as in Redis.
        /// </summary>
        public int MaxKeyBytes
        {
            get
            {
                return _MaxKeyBytes;
            }
            set
            {
                _MaxKeyBytes = Math.Clamp(value, 1, 2048);
            }
        }

        /// <summary>
        /// Maximum number of labels per object. Clamped to the range 0 to 1024. Default 64.
        /// </summary>
        public int MaxLabels
        {
            get
            {
                return _MaxLabels;
            }
            set
            {
                _MaxLabels = Math.Clamp(value, 0, 1024);
            }
        }

        /// <summary>
        /// Maximum length of a single label. Clamped to the range 1 to 4096. Default 512.
        /// </summary>
        public int MaxLabelLength
        {
            get
            {
                return _MaxLabelLength;
            }
            set
            {
                _MaxLabelLength = Math.Clamp(value, 1, 4096);
            }
        }

        /// <summary>
        /// Maximum number of tags per object. Clamped to the range 0 to 1024. Default 64.
        /// </summary>
        public int MaxTags
        {
            get
            {
                return _MaxTags;
            }
            set
            {
                _MaxTags = Math.Clamp(value, 0, 1024);
            }
        }

        /// <summary>
        /// Maximum serialized size of the freeform metadata object in bytes. Clamped to the range 0 to
        /// 64 MiB. Default 1 MiB.
        /// </summary>
        public int MaxMetadataObjectBytes
        {
            get
            {
                return _MaxMetadataObjectBytes;
            }
            set
            {
                _MaxMetadataObjectBytes = Math.Clamp(value, 0, 67108864);
            }
        }

        /// <summary>
        /// Maximum size of an object's user metadata (<c>x-amz-meta-*</c> over S3), counted as Amazon S3 counts it: the
        /// UTF-8 bytes of every name and value. A larger write is refused (S3 <c>400 MetadataTooLarge</c>). Clamped to
        /// the range 0 to 8192. Default 2048 (Amazon S3's limit). Environment override
        /// <c>PEPPERX_MAX_USER_METADATA_BYTES</c>.
        /// </summary>
        public int MaxUserMetadataBytes
        {
            get
            {
                return _MaxUserMetadataBytes;
            }
            set
            {
                _MaxUserMetadataBytes = Math.Clamp(value, 0, 8192);
            }
        }

        /// <summary>
        /// Number of times to retry a replace that loses a race before failing. Clamped to the range 0 to 20.
        /// Default 3.
        /// </summary>
        public int ReplaceRetryCount
        {
            get
            {
                return _ReplaceRetryCount;
            }
            set
            {
                _ReplaceRetryCount = Math.Clamp(value, 0, 20);
            }
        }

        #endregion

        #region Private-Members

        private DiskStorageSettings _Disk = new DiskStorageSettings();
        private DistributedStorageSettings _Distributed = new DistributedStorageSettings();
        private MemoryStorageSettings _Memory = new MemoryStorageSettings();
        private int _StructuredSnapshotDelaySeconds = 5;
        private int _PendingExtentTimeoutSeconds = 3600;
        private int _VersionRetentionSweepIntervalSeconds = 300;
        private long _MaxStructuredWriteBytes = 67108864L;
        private int _MaxRenderMembers = 100000;
        private long _MaxJsonDocumentBytes = 67108864L;
        private int _VectorExactScanThreshold = 1000;
        private long _MaxObjectBytes = 5368709120L;
        private int _MaxKeyBytes = 1024;
        private int _MaxLabels = 64;
        private int _MaxLabelLength = 512;
        private int _MaxTags = 64;
        private int _MaxMetadataObjectBytes = 1048576;
        private int _MaxUserMetadataBytes = 2048;
        private int _ReplaceRetryCount = 3;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate storage settings.
        /// </summary>
        public StorageSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether Durable-mode structured value snapshots are written synchronously, before the command
        /// returns (<see cref="StructuredSnapshotDelaySeconds"/> is 0).
        /// </summary>
        /// <returns>True for synchronous snapshots.</returns>
        public bool IsSynchronousSnapshot()
        {
            return _StructuredSnapshotDelaySeconds == 0;
        }

        #endregion
    }
}
