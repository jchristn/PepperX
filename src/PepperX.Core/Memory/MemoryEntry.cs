namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// One live key of a <see cref="MemoryContainer"/>: its extent metadata (identifier, labels, tags, content
    /// type, hashes, metadata-object flag, created and updated times, expiry), its value, its version, the LRU
    /// clock and LFU counter as Redis keeps them, and its accounted bytes. Mutations go through
    /// <see cref="MemoryStore"/> under the key's stripe, which keeps the indexes and accounting exact; readers
    /// take a snapshot with <see cref="ToExtent"/>.
    /// </summary>
    public sealed class MemoryEntry : MemoryHolder
    {
        #region Public-Members

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string ContainerId
        {
            get
            {
                return _ContainerId;
            }
        }

        /// <summary>
        /// Key.
        /// </summary>
        public string Key
        {
            get
            {
                return _Key;
            }
        }

        /// <summary>
        /// Extent identifier.
        /// </summary>
        public string ExtentId
        {
            get
            {
                return _Metadata.Id;
            }
        }

        /// <summary>
        /// The entry's extent metadata. Read-only use: change it only through the store.
        /// </summary>
        public Extent Metadata
        {
            get
            {
                return _Metadata;
            }
        }

        /// <summary>
        /// The value.
        /// </summary>
        public MemoryValue Value
        {
            get
            {
                return _Value;
            }
        }

        /// <summary>
        /// The value type.
        /// </summary>
        public ValueTypeEnum ValueType
        {
            get
            {
                return _Value.ValueType;
            }
        }

        /// <summary>
        /// Absolute expiry, or null.
        /// </summary>
        public DateTime? ExpiresUtc
        {
            get
            {
                return _Metadata.ExpiresUtc;
            }
        }

        /// <summary>
        /// Expiry in Unix milliseconds, or 0 when the entry has none.
        /// </summary>
        public long ExpiresAtMs
        {
            get
            {
                return _ExpiresAtMs;
            }
        }

        /// <summary>
        /// Version: a node-wide monotonic counter value assigned at creation and at every mutation.
        /// </summary>
        public long Version
        {
            get
            {
                return _Version;
            }
        }

        /// <summary>
        /// LRU clock at last access (24 bits, seconds resolution; Redis <c>LRU_CLOCK</c>).
        /// </summary>
        public uint LruClock
        {
            get
            {
                return _LruClock;
            }
        }

        /// <summary>
        /// LFU state: last decrement time in minutes (16 bits) and the logarithmic counter (8 bits), packed as
        /// Redis packs them.
        /// </summary>
        public uint LfuState
        {
            get
            {
                return _LfuState;
            }
        }

        /// <summary>
        /// Accounted bytes of everything but the value: 96, twice the key length, labels, tags, and metadata.
        /// </summary>
        public long BaseBytes
        {
            get
            {
                return _BaseBytes;
            }
        }

        /// <summary>
        /// Accounted value bytes currently charged to the entry.
        /// </summary>
        public long ChargedValueBytes
        {
            get
            {
                return _ChargedValueBytes;
            }
        }

        /// <summary>
        /// Total accounted bytes (what <c>MEMORY USAGE</c> reports).
        /// </summary>
        public override long AccountedBytes
        {
            get
            {
                return _BaseBytes + _ChargedValueBytes + SharedBytes;
            }
        }

        /// <summary>
        /// Metadata object bytes included in <see cref="BaseBytes"/>.
        /// </summary>
        public long MetadataObjectBytes
        {
            get
            {
                return _MetadataObjectBytes;
            }
        }

        /// <summary>
        /// The freeform metadata object of a string, or null: the stored payload record's for a value S3 or REST wrote, or
        /// the one a command that changed such a value in place (<c>APPEND</c>) or renamed it carried over. Its bytes are
        /// the <see cref="MetadataObjectBytes"/> the entry was built with.
        /// </summary>
        internal object? MetadataObject
        {
            get
            {
                return _MetadataObject ?? (_Value as MemoryStringValue)?.Record?.Header?.Object ?? Helpers.MetadataObjectCodec.Decode(_Metadata.MetadataObjectJson);
            }
            set
            {
                _MetadataObject = value;
            }
        }

        /// <summary>
        /// True once the entry has left the store. A removed entry is never reinserted.
        /// </summary>
        public bool Removed
        {
            get
            {
                return _Removed;
            }
        }

        #endregion

        #region Private-Members

        private readonly string _ContainerId;
        private string _Key;
        private readonly Extent _Metadata;
        private MemoryValue _Value;
        private long _ExpiresAtMs = 0;
        private long _Version = 0;
        private uint _LruClock = 0;
        private uint _LfuState = 0;
        private long _BaseBytes = 0;
        private long _ChargedValueBytes = 0;
        private long _MetadataObjectBytes = 0;
        private object? _MetadataObject = null;
        private bool _Removed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an entry over a metadata copy the store owns.
        /// </summary>
        /// <param name="metadata">Extent metadata (owned by the entry afterwards).</param>
        /// <param name="value">Value.</param>
        /// <param name="metadataObjectBytes">Metadata object bytes.</param>
        public MemoryEntry(Extent metadata, MemoryValue value, long metadataObjectBytes)
        {
            _Metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
            _Value = value ?? throw new ArgumentNullException(nameof(value));
            _ContainerId = metadata.ContainerId;
            _Key = metadata.Key;
            _Metadata.ValueType = value.ValueType;
            _MetadataObjectBytes = metadataObjectBytes < 0 ? 0 : metadataObjectBytes;
            _BaseBytes = MemoryAccountant.EntryBaseBytes(_Key, _Metadata.LabelsIfAny, _Metadata.TagsIfAny, _MetadataObjectBytes, _Metadata.Attributes);
            _ExpiresAtMs = ToUnixMs(metadata.ExpiresUtc);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether the entry's expiry is at or before a time.
        /// </summary>
        /// <param name="nowMs">Now, Unix milliseconds.</param>
        /// <returns>True when expired.</returns>
        public bool IsExpiredAt(long nowMs)
        {
            return _ExpiresAtMs != 0 && _ExpiresAtMs <= nowMs;
        }

        /// <summary>
        /// Whether the entry's expiry is at or before a time.
        /// </summary>
        /// <param name="nowUtc">Now.</param>
        /// <returns>True when expired.</returns>
        public bool IsExpiredAt(DateTime nowUtc)
        {
            DateTime? expires = _Metadata.ExpiresUtc;
            return expires.HasValue && expires.Value <= nowUtc;
        }

        /// <summary>
        /// A detached snapshot of the entry as an extent, with labels and tags copied. When a command changes the value at the
        /// same time, the snapshot may have the new value with the old version, but never the old value with the new version:
        /// a conditional write that was evaluated against the old value then conflicts instead of replacing the new one.
        /// </summary>
        /// <returns>Extent.</returns>
        public Extent ToExtent()
        {
            // Before the value, because SetVersion comes after SetValue.
            long version = Volatile.Read(ref _Version);
            Extent source = _Metadata;
            MemoryValue value = Volatile.Read(ref _Value);
            Extent copy = new Extent
            {
                Id = source.Id,
                ContainerId = source.ContainerId,
                Key = source.Key,
                State = source.State == ExtentStateEnum.Noncurrent ? ExtentStateEnum.Noncurrent : ExtentStateEnum.Active,
                SizeBytes = source.SizeBytes,
                Sha256 = source.Sha256,
                Md5 = source.Md5,
                Etag = source.Etag,
                ContentType = source.ContentType,
                StorageDriver = source.StorageDriver,
                StorageLocation = source.StorageLocation,
                HasMetadataObject = source.HasMetadataObject,
                Labels = source.LabelsIfAny != null ? new List<string>(source.LabelsIfAny) : null,
                Tags = source.TagsIfAny != null ? new Dictionary<string, string>(source.TagsIfAny) : null,
                ExpiresUtc = source.ExpiresUtc,
                ValueType = value.ValueType,
                Version = version,
                MemberCount = value.MemberCount,
                MemberBytes = source.MemberBytes,
                EncodingHint = source.EncodingHint,
                VersionId = source.VersionId,
                VersionSequence = source.VersionSequence,
                NoncurrentSinceUtc = source.NoncurrentSinceUtc,
                Attributes = ObjectAttributes.CloneOrNull(source.Attributes),
                ObjectId = source.ObjectId,
                ContentForm = source.ContentForm,
                InlineContent = source.InlineContent,
                MetadataObjectJson = source.MetadataObjectJson,
                Posix = PosixAttributes.CloneOrNull(source.Posix),
                Manifested = source.Manifested,
                StoredPieces = source.StoredPieces,
                CreatedUtc = source.CreatedUtc,
                LastUpdateUtc = source.LastUpdateUtc
            };

            // A string written by the data-type engine carries no stored checksums; its value computes them once,
            // on the first read that reports them (P9). Its stored ETag is kept: only a COPY of a multipart object sets
            // one, and an in-place change clears it (S06). A value over stored content (FP4.1) keeps the stored checksums.
            MemoryStringValue? text = value as MemoryStringValue;
            if (text != null && text.Record == null && !text.ContentBacked && text.Payload != null)
            {
                copy.SizeBytes = text.Length;
                copy.Sha256 = text.Sha256;
                copy.Md5 = text.Md5;
            }

            return copy;
        }

        /// <summary>
        /// Convert a UTC time to Unix milliseconds (0 for null).
        /// </summary>
        /// <param name="utc">Time.</param>
        /// <returns>Milliseconds, at least 1 for a non-null time.</returns>
        public static long ToUnixMs(DateTime? utc)
        {
            if (!utc.HasValue) return 0;
            DateTime value = utc.Value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc) : utc.Value.ToUniversalTime();
            long ms = (value.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond;
            return ms < 1 ? 1 : ms;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Give the entry a new key (archive/FILE_PROTOCOLS_PLAN.md FP3.12, a Memory rename in place). The caller holds the container's gate
        /// on the write side, has taken the entry out of the container's key indexes, and puts it back under the new key.
        /// </summary>
        /// <param name="key">New key.</param>
        /// <returns>The change in base bytes, which the caller charges.</returns>
        internal long Rekey(string key)
        {
            long before = _BaseBytes;
            _Key = key;
            _Metadata.Key = key;
            _BaseBytes = MemoryAccountant.EntryBaseBytes(_Key, _Metadata.LabelsIfAny, _Metadata.TagsIfAny, _MetadataObjectBytes, _Metadata.Attributes);
            return _BaseBytes - before;
        }

        internal void SetValue(MemoryValue value)
        {
            _Value = value ?? throw new ArgumentNullException(nameof(value));
            _Metadata.ValueType = value.ValueType;
        }

        internal void SetExpiry(DateTime? expiresUtc)
        {
            _Metadata.ExpiresUtc = expiresUtc;
            _ExpiresAtMs = ToUnixMs(expiresUtc);
        }

        internal void SetVersion(long version)
        {
            Volatile.Write(ref _Version, version);
            _Metadata.Version = version;
        }

        internal void SetLruClock(uint clock)
        {
            // Readers of a hot key touch it from every core; storing an unchanged clock would still take the entry's
            // cache line away from the other cores.
            if (_LruClock != clock) _LruClock = clock;
        }

        internal void SetLfuState(uint state)
        {
            if (_LfuState != state) _LfuState = state;
        }

        internal void SetChargedValueBytes(long bytes)
        {
            _ChargedValueBytes = bytes;
        }

        internal void MarkRemoved()
        {
            _Removed = true;
        }

        internal void ClearRemoved()
        {
            _Removed = false;
        }

        internal bool OwnsRecord { get; set; } = false;

        /// <summary>
        /// Another write is replacing this entry: it left the key's locks and counters, and its key stays in the index until the new
        /// entry takes it, so a reader of names never misses the name (archive/FILE_PROTOCOLS_PLAN.md FP19.2).
        /// </summary>
        internal bool Superseded { get; set; } = false;

        /// <inheritdoc />
        internal override ValueTypeEnum HolderType => _Value.ValueType;

        /// <inheritdoc />
        internal override string HolderContainerId => _ContainerId;

        /// <summary>
        /// The entry was created by a write whose first event has not been published yet (it carries
        /// <c>Created</c>, Redis's <c>new</c>).
        /// </summary>
        internal bool PendingNew { get; set; } = false;

        /// <summary>
        /// The pre-image a command prepared before changing this entry's structured value in a versioned container
        /// (D10, V24): a detached entry holding a clone of the value and a copy of the metadata, already charged
        /// against the memory limit. <see cref="MemoryStore"/> registers it as a noncurrent version when the change
        /// settles, or releases it. Null when nothing is prepared. Mutate only under the key's stripe.
        /// </summary>
        internal MemoryEntry? PreImage { get; set; } = null;

        /// <summary>
        /// The entry's <see cref="Version"/> when <see cref="PreImage"/> was taken: the pre-image still matches the
        /// value only while the version is unchanged.
        /// </summary>
        internal long PreImageVersion { get; set; } = 0;

        internal int KeySlot { get; set; } = -1;

        internal int ExpirySlot { get; set; } = -1;

        internal int FieldExpirySlot { get; set; } = -1;

        #endregion
    }
}
