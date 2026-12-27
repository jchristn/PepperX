namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.CodeAnalysis;
    using System.Threading;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;

    /// <summary>
    /// An extent is a single immutable stored object: a binary payload plus its metadata. The database row
    /// locates the payload and indexes its labels and tags; the freeform JSON metadata object is stored only
    /// in the extent file, not in the database.
    /// </summary>
    public class Extent
    {
        #region Public-Members

        /// <summary>
        /// Extent identifier (prefix <c>ext_</c>). Never null or empty.
        /// </summary>
        public string Id
        {
            get
            {
                return _Id;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Id));
                _Id = value;
            }
        }

        /// <summary>
        /// Owning container identifier. Never null or empty.
        /// </summary>
        public string ContainerId
        {
            get
            {
                return _ContainerId;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(ContainerId));
                _ContainerId = value;
            }
        }

        /// <summary>
        /// Caller-chosen object key, unique per container among active extents. Never null; may be empty (the
        /// empty key, D40, reachable over RESP and the command interface).
        /// </summary>
        public string Key
        {
            get
            {
                return _Key;
            }
            set
            {
                if (value == null) throw new ArgumentNullException(nameof(Key));
                _Key = value;
            }
        }

        /// <summary>
        /// Lifecycle state. Default <see cref="ExtentStateEnum.Active"/>.
        /// </summary>
        public ExtentStateEnum State { get; set; } = ExtentStateEnum.Active;

        /// <summary>
        /// Payload size in bytes. Zero or greater.
        /// </summary>
        public long SizeBytes
        {
            get
            {
                return _SizeBytes;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(SizeBytes));
                _SizeBytes = value;
            }
        }

        /// <summary>
        /// Lowercase hex SHA-256 of the payload.
        /// </summary>
        public string Sha256
        {
            get
            {
                return _Sha256;
            }
            set
            {
                _Sha256 = value ?? String.Empty;
            }
        }

        /// <summary>
        /// Lowercase hex MD5 of the payload (the content hash used to derive the S3 ETag). Null for
        /// extents written before MD5 was recorded.
        /// </summary>
        public string? Md5 { get; set; } = null;

        /// <summary>
        /// Persisted S3 ETag for a multipart-assembled object, of the form <c>hex(md5-of-part-md5s)-N</c>.
        /// Null for single-part objects (whose S3 ETag is derived from <see cref="Md5"/>).
        /// </summary>
        public string? Etag { get; set; } = null;

        /// <summary>
        /// Content type of the payload. May be null.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// Storage driver that holds the payload. Default <see cref="StorageDriverTypeEnum.Distributed"/>.
        /// </summary>
        public StorageDriverTypeEnum StorageDriver { get; set; } = StorageDriverTypeEnum.Distributed;

        /// <summary>
        /// Driver-relative location of the payload. Never null or empty for a persisted extent.
        /// </summary>
        public string StorageLocation
        {
            get
            {
                return _StorageLocation;
            }
            set
            {
                _StorageLocation = value ?? String.Empty;
            }
        }

        /// <summary>
        /// Whether the extent carries a freeform JSON metadata object (stored in the extent file).
        /// </summary>
        public bool HasMetadataObject { get; set; } = false;

        /// <summary>
        /// Labels attached to the extent. Never null. Not persisted on this object by the database layer
        /// unless explicitly hydrated.
        /// </summary>
        [AllowNull]
        public List<string> Labels
        {
            get
            {
                List<string>? labels = _Labels;
                if (labels != null) return labels;
                labels = new List<string>();
                return Interlocked.CompareExchange(ref _Labels, labels, null) ?? labels;
            }
            set
            {
                _Labels = value;
            }
        }

        /// <summary>
        /// Tags attached to the extent. Never null.
        /// </summary>
        [AllowNull]
        public Dictionary<string, string> Tags
        {
            get
            {
                Dictionary<string, string>? tags = _Tags;
                if (tags != null) return tags;
                tags = new Dictionary<string, string>();
                return Interlocked.CompareExchange(ref _Tags, tags, null) ?? tags;
            }
            set
            {
                _Tags = value;
            }
        }

        /// <summary>
        /// The labels, or null while none were ever set or read: lets a store holding millions of extents skip an
        /// empty list per extent (read <see cref="Labels"/> to get one).
        /// </summary>
        internal List<string>? LabelsIfAny
        {
            get
            {
                return _Labels;
            }
        }

        /// <summary>
        /// The tags, or null while none were ever set or read (see <see cref="LabelsIfAny"/>).
        /// </summary>
        internal Dictionary<string, string>? TagsIfAny
        {
            get
            {
                return _Tags;
            }
        }

        /// <summary>
        /// The object's user metadata, content headers, checksum, and part layout (S06), or null when it has none
        /// (every structured value, D9, and every object written before they existed). One reference per extent so a
        /// Memory-mode store of millions of keys pays for them only where they are set. Replaced, never changed in
        /// place, once the extent is stored.
        /// </summary>
        public ObjectAttributes? Attributes { get; set; } = null;

        /// <summary>
        /// Absolute UTC expiry, or null when the object never expires. An extent whose expiry has passed is
        /// invisible to every read, head, list, and search, even before the expiry sweeper reclaims it.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// The value's data type. Strings (including HyperLogLog and bitmap strings) are
        /// <see cref="ValueTypeEnum.String"/>; geo keys are <see cref="ValueTypeEnum.SortedSet"/>, as Redis reports.
        /// </summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>
        /// Change counter for optimistic concurrency (<c>WATCH</c>, the transaction endpoint's <c>Watch</c>,
        /// and <c>x-pepperx-version</c>): raised by every write, in-place modification, expiry change, and
        /// metadata update of this key. Zero for a value written before v0.2.0.
        /// </summary>
        public long Version
        {
            get
            {
                return _Version;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(Version));
                _Version = value;
            }
        }

        /// <summary>
        /// Number of members (fields, items, members, entries, or elements) of a structured value; zero for a
        /// string.
        /// </summary>
        public long MemberCount
        {
            get
            {
                return _MemberCount;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MemberCount));
                _MemberCount = value;
            }
        }

        /// <summary>
        /// Accounted bytes of a structured value's members (what memory limits and quotas count); zero for a
        /// string, whose size is <see cref="SizeBytes"/>.
        /// </summary>
        public long MemberBytes
        {
            get
            {
                return _MemberBytes;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MemberBytes));
                _MemberBytes = value;
            }
        }

        /// <summary>
        /// Informational encoding hint (<c>hyperloglog</c> or <c>geo</c>, see <see cref="Helpers.ValueEncodingHints"/>),
        /// or null.
        /// </summary>
        public string? EncodingHint { get; set; } = null;

        /// <summary>
        /// Durable mode: UTC time of the structured value's last extent snapshot, or null when it has none. A
        /// snapshot older than <see cref="LastUpdateUtc"/> is stale. Always null for a string, whose extent
        /// file is the value.
        /// </summary>
        public DateTime? SnapshotUtc { get; set; } = null;

        /// <summary>
        /// Durable mode: for a snapshot extent (one row per snapshot of a structured value, D37), the extent id of
        /// the live value it was taken from; null for every other extent.
        /// </summary>
        public string? SourceExtentId { get; set; } = null;

        /// <summary>
        /// Durable mode: for an object restored from a backup, the extent whose file this row shares (no payload is
        /// copied on restore, D37). The file belongs to that extent, which is kept while any row shares it. Null
        /// when the row owns its file.
        /// </summary>
        public string? FileExtentId { get; set; } = null;

        /// <summary>
        /// The version ID of this version of the key (D6): a 32-character generated ID
        /// (<see cref="Helpers.VersionIdGenerator"/>) for a version written while its container was
        /// <see cref="ContainerVersioningStateEnum.Enabled"/>, or the literal <see cref="Constants.NullVersionId"/>
        /// (<c>"null"</c>, the default) for a version written while it was unversioned or suspended. Distinct from
        /// <see cref="Version"/>, the key's change counter. Never null or empty; a null or empty assignment is coerced
        /// to <c>"null"</c>.
        /// </summary>
        public string VersionId
        {
            get
            {
                return _VersionId;
            }
            set
            {
                _VersionId = String.IsNullOrEmpty(value) ? Constants.NullVersionId : value;
            }
        }

        /// <summary>
        /// True when this row is a delete marker (<see cref="ExtentStateEnum.DeleteMarker"/>): no file, zero size.
        /// Default false.
        /// </summary>
        public bool IsDeleteMarker { get; set; } = false;

        /// <summary>
        /// Listing only: true when this row is the newest version of its key (by <see cref="VersionSequence"/>), as
        /// <c>ListObjectVersions</c> reports it. Not persisted; set by version enumeration and version reads. Default
        /// false.
        /// </summary>
        public bool IsLatest { get; set; } = false;

        /// <summary>
        /// Write only: true when a replace rewrites the current version in place (a metadata update), so the new row
        /// keeps <see cref="VersionId"/> and the replaced row does not become a noncurrent version. Honored only when
        /// the current version still has that version ID. Not persisted. Default false.
        /// </summary>
        public bool RewritesCurrentVersion { get; set; } = false;

        /// <summary>
        /// Read only: what opens of the object over NFS or SMB deny to others, as bits of <see cref="PepperX.Core.Enums.FileShareAccessEnum"/>
        /// (archive/FILE_PROTOCOLS_PLAN.md FP6.8). Set by the reads that a request over an object protocol acts on. A bit says that somebody
        /// may have to be asked for, not that the access is refused: the open may be the caller's own, or left by a dead client.
        /// </summary>
        internal int ShareDenied { get; set; } = 0;

        /// <summary>
        /// Total order of the versions of a key: a cluster-wide increasing sequence assigned when the row is committed
        /// (Durable mode: <c>extents.version_seq</c>). Newer versions have larger values. Zero before the row is
        /// committed. Zero or greater.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
        public long VersionSequence
        {
            get
            {
                return _VersionSequence;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(VersionSequence));
                _VersionSequence = value;
            }
        }

        /// <summary>
        /// UTC time the version became noncurrent (<see cref="ExtentStateEnum.Noncurrent"/>), from which noncurrent
        /// version retention measures its age. Null for a current version, a delete marker, and every row of an
        /// unversioned container.
        /// </summary>
        public DateTime? NoncurrentSinceUtc { get; set; } = null;

        /// <summary>
        /// Stable identity of the object this row is a version of (archive/FILE_PROTOCOLS_PLAN.md, "Identity"): allocated from the
        /// cluster-wide sequence when the object is created, kept by every later version, and never reused. It is the NFS
        /// fileid and the SMB file ID. Zero until the database assigns it.
        /// </summary>
        public long ObjectId
        {
            get
            {
                return _ObjectId;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(ObjectId));
                _ObjectId = value;
            }
        }

        /// <summary>
        /// How the content is stored: one extent (the default and the fast path), inline bytes, or a piece list.
        /// </summary>
        public ContentFormEnum ContentForm { get; set; } = ContentFormEnum.Extent;

        /// <summary>
        /// The content, when <see cref="ContentForm"/> is <see cref="ContentFormEnum.Inline"/>; null otherwise.
        /// </summary>
        public byte[]? InlineContent { get; set; } = null;

        /// <summary>
        /// The freeform metadata object as UTF-8 JSON, for a version whose content is inline or a piece list: it has no file whose
        /// header could hold it (archive/FILE_PROTOCOLS_PLAN.md FP4.9). Null for any other version and when there is none.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        internal byte[]? MetadataObjectJson { get; set; } = null;

        /// <summary>
        /// POSIX attributes, or null for <see cref="PosixAttributes.Defaults"/>. Replaced, never changed in place, once the
        /// extent is stored.
        /// </summary>
        public PosixAttributes? Posix { get; set; } = null;

        /// <summary>
        /// Whether manifest records describe this object (it was committed as inline or pieces, or its attributes were set),
        /// so that a rebuild restores it from them; when the row stops being current a release record is written.
        /// </summary>
        public bool Manifested { get; set; } = false;

        /// <summary>
        /// Memory mode: the piece list a <see cref="ContentFormEnum.Pieces"/> row holds (immutable once stored, shared by
        /// copies of the row). Null in Durable mode, where pieces are rows of <c>content_pieces</c>.
        /// </summary>
        internal System.Collections.Generic.IReadOnlyList<ContentPiece>? StoredPieces { get; set; } = null;

        /// <summary>
        /// The piece list of a <see cref="ContentFormEnum.Pieces"/> row being committed, inserted with the row. Null on rows
        /// read from the database (read them with <c>IExtentMethods.ReadPiecesAsync</c>).
        /// </summary>
        internal System.Collections.Generic.List<ContentPiece>? CommitPieces { get; set; } = null;

        /// <summary>
        /// Data extents (state Pending) written for this commit, made <see cref="ExtentStateEnum.Piece"/> in the transaction
        /// that commits the row.
        /// </summary>
        internal System.Collections.Generic.List<Extent>? CommitDataExtents { get; set; } = null;

        /// <summary>
        /// The version rows that the commit of this row replaces. They are kept until the manifest record of this row is in storage.
        /// </summary>
        internal System.Collections.Generic.List<string>? CommitReplaced { get; set; } = null;

        /// <summary>
        /// A data extent being committed: the CRC32C of its bytes.
        /// </summary>
        internal uint? CommitCrc32c { get; set; } = null;

        /// <summary>
        /// A data extent being committed: where its bytes go in the object.
        /// </summary>
        internal long CommitObjectOffset { get; set; } = 0;

        /// <summary>
        /// Whether <see cref="Posix"/> was set by the caller. Otherwise a new version of an existing object takes the
        /// previous version's attributes, and a new object keeps the defaults it was given.
        /// </summary>
        internal bool PosixExplicit { get; set; } = false;

        /// <summary>
        /// File attributes the writer named for this version (the <c>x-pepperx-file-*</c> headers of a whole-object write),
        /// applied in the commit's transaction over the attributes the version would otherwise have: the previous version's
        /// for an existing object, the container's defaults for a new one. Null when the writer named none.
        /// </summary>
        internal FileAttributes? PosixUpdate { get; set; } = null;

        /// <summary>
        /// The row's <see cref="Etag"/> is set by the writer and kept, even for a piece list (whose entity tag is otherwise its
        /// object ID and change counter): a compaction keeps the tag, and S3 multipart completion and CopyObject give the
        /// tag S3 clients expect.
        /// </summary>
        internal bool ExplicitEtag { get; set; } = false;

        /// <summary>
        /// Set on an intent row when the key already had an object, whose ID and attributes the intent took.
        /// </summary>
        internal bool PriorFound { get; set; } = false;

        /// <summary>
        /// UTC creation timestamp.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC last-update timestamp.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Private-Members

        private long _ObjectId = 0;

        private string _Id = IdGenerator.GenerateExtentId();
        private string _ContainerId = String.Empty;
        private string _Key = String.Empty;
        private long _SizeBytes = 0;
        private long _Version = 0;
        private long _MemberCount = 0;
        private long _MemberBytes = 0;
        private string _Sha256 = String.Empty;
        private string _StorageLocation = String.Empty;
        private string _VersionId = Constants.NullVersionId;
        private long _VersionSequence = 0;
        // Created on first use: most keys of a Memory-mode store never have labels or tags.
        private List<string>? _Labels = null;
        private Dictionary<string, string>? _Tags = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an extent. The identifier defaults to a generated value.
        /// </summary>
        public Extent()
        {
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A new version of an existing object keeps the object's identity and, unless its writer set them, the object's
        /// POSIX attributes and birth time (archive/FILE_PROTOCOLS_PLAN.md, "Identity", "Attributes"). Its access, modification, and
        /// change times are its own creation.
        /// </summary>
        /// <param name="prior">The object's previous current version, or null for a new object.</param>
        internal void InheritFrom(Extent? prior)
        {
            if (prior == null) return;
            if (prior.ObjectId > 0) ObjectId = prior.ObjectId;
            DateTime birth = prior.Posix?.BirthUtc ?? prior.CreatedUtc;
            PosixAttributes posix;
            if (PosixExplicit && Posix != null)
            {
                posix = Posix.Clone();
                if (!posix.BirthUtc.HasValue) posix.BirthUtc = birth;
            }
            else
            {
                posix = (prior.Posix ?? PosixAttributes.Defaults).Clone();
                posix.ModifiedUtc = null;
                posix.ChangedUtc = null;
                posix.AccessedUtc = null;
                posix.BirthUtc = birth;
            }
            if (PosixUpdate != null) posix = PosixUpdate.ApplyTo(posix);
            Posix = PosixAttributes.NullIfDefault(posix);
        }

        #endregion
    }
}
