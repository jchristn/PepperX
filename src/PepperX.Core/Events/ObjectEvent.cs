namespace PepperX.Core.Events
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;

    /// <summary>
    /// A change to one object, delivered to event subscribers. Carries identifiers and metadata only, never
    /// the payload. Events from a single node arrive in the order that node produced them; there is no ordering
    /// guarantee across nodes.
    /// </summary>
    public class ObjectEvent : IJsonOnDeserialized
    {
        #region Public-Members

        /// <summary>
        /// Event identifier (prefix <c>evt_</c>), unique per event and K-sortable by creation time.
        /// </summary>
        public string EventId { get; set; } = String.Empty;

        /// <summary>
        /// Kind of change.
        /// </summary>
        public ObjectEventTypeEnum EventType { get; set; } = ObjectEventTypeEnum.Written;

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Container name.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Object key. In JSON (the cluster fan-out payload and the WebSocket subscription stream) it is null for a
        /// key that is not valid UTF-8, whose bytes are in <see cref="KeyBase64"/>; the empty key is <c>""</c>
        /// (M24.5, M24.6).
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string Key
        {
            get
            {
                return _Key;
            }
            set
            {
                _Key = value ?? String.Empty;
            }
        }

        /// <summary>
        /// The key's bytes in standard base64 when the key is not valid UTF-8; absent (null) for a text key. A reader
        /// prefers it to <see cref="Key"/>.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64
        {
            get
            {
                return _KeyBase64 ?? RedisKeyJsonConverter.GetKeyBase64(_Key);
            }
            set
            {
                _KeyBase64 = value;
            }
        }

        /// <summary>
        /// For <see cref="ObjectEventTypeEnum.Renamed"/>, the key the name had before the rename (a folder's ends in '/'); otherwise
        /// null. In JSON it is null for a key that is not valid UTF-8, whose bytes are in <see cref="PreviousKeyBase64"/>.
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PreviousKey { get; set; } = null;

        /// <summary>
        /// The previous key's bytes in standard base64 when it is not valid UTF-8; absent (null) otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PreviousKeyBase64
        {
            get
            {
                return _PreviousKeyBase64 ?? (PreviousKey == null ? null : RedisKeyJsonConverter.GetKeyBase64(PreviousKey));
            }
            set
            {
                _PreviousKeyBase64 = value;
            }
        }

        /// <summary>
        /// The changed object's ID (the filesystem API addresses objects by it, and it stays when the object is renamed). Null when it
        /// is not known, and for events about no object.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? ObjectId { get; set; } = null;

        /// <summary>
        /// Backing extent identifier: the new extent for <c>Written</c> and <c>MetadataUpdated</c>, the removed
        /// extent for <c>Deleted</c> and <c>Expired</c>. May be null.
        /// </summary>
        public string? ExtentId { get; set; } = null;

        /// <summary>
        /// Payload size in bytes, when known. Null otherwise.
        /// </summary>
        public long? SizeBytes { get; set; } = null;

        /// <summary>
        /// The value's data type after the change (before it, for <c>Deleted</c> and <c>Expired</c>).
        /// </summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>
        /// The command that made a <c>Modified</c> change, lowercase as Redis names it in keyspace
        /// notifications (for example <c>hset</c>), or null for other event types.
        /// </summary>
        public string? Command { get; set; } = null;

        /// <summary>
        /// Why a key went away when the reason is not the caller's own delete: <c>Evicted</c> for a Memory-mode
        /// eviction (with <see cref="ObjectEventTypeEnum.Deleted"/>). <c>FolderKept</c> with <see cref="ObjectEventTypeEnum.Written"/>
        /// for a folder that existed as the parent of its files and got a key of its own (<c>name/</c>), because a file protocol
        /// removed its last file or changed its attributes. Otherwise null.
        /// </summary>
        public string? Reason { get; set; } = null;

        /// <summary>
        /// The <see cref="Reason"/> of a folder that got a key of its own.
        /// </summary>
        internal const string FolderKept = "FolderKept";

        /// <summary>
        /// For a backup event (<see cref="ObjectEventTypeEnum.BackupCreated"/>, <see cref="ObjectEventTypeEnum.BackupDeleted"/>,
        /// <see cref="ObjectEventTypeEnum.BackupRestored"/>), the backup identifier; otherwise null. A backup event's
        /// <see cref="Key"/> is the backup identifier too, its <see cref="ContainerName"/> the backed-up (or restored-into)
        /// container or empty for a whole node, and its <see cref="SizeBytes"/> the bytes captured or restored.
        /// </summary>
        public string? BackupId { get; set; } = null;

        /// <summary>
        /// For a snapshot or clone event (<see cref="ObjectEventTypeEnum.SnapshotCreated"/>, <see cref="ObjectEventTypeEnum.SnapshotDeleted"/>,
        /// <see cref="ObjectEventTypeEnum.SnapshotRolledBack"/>, <see cref="ObjectEventTypeEnum.CloneCreated"/>,
        /// <see cref="ObjectEventTypeEnum.CloneReady"/>, <see cref="ObjectEventTypeEnum.CloneFailed"/>), the snapshot identifier;
        /// otherwise null. A snapshot or clone event's <see cref="Key"/> is the snapshot identifier too and its <see cref="Reason"/>
        /// the snapshot's name. For a clone event the container is the clone (the new container), and the snapshot is the one it
        /// copies. <see cref="SizeBytes"/> is the snapshot's bytes on SnapshotCreated and the bytes copied on CloneReady and
        /// CloneFailed.
        /// </summary>
        public string? SnapshotId { get; set; } = null;

        /// <summary>
        /// The key's version after the change, when known. Null otherwise.
        /// </summary>
        public long? Version { get; set; } = null;

        /// <summary>
        /// Whether the change created the key (the first event of a new key; Redis notifies <c>new</c>).
        /// </summary>
        public bool Created { get; set; } = false;

        /// <summary>
        /// The object's expiry after the change, or null when it never expires (or for <c>Deleted</c>).
        /// </summary>
        public DateTime? ExpiresUtc
        {
            get
            {
                return _ExpiresUtc;
            }
            set
            {
                // Events cross nodes as JSON; deserialization yields local-kind times, which would then be
                // re-serialized with the wrong offset. Keep every time in UTC.
                _ExpiresUtc = value.HasValue ? PepperX.Core.Models.ObjectExpiry.ToUtc(value.Value) : (DateTime?)null;
            }
        }

        /// <summary>
        /// Identifier of the node that made the change.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// UTC time the change was made (node clock).
        /// </summary>
        public DateTime TimestampUtc
        {
            get
            {
                return _TimestampUtc;
            }
            set
            {
                _TimestampUtc = PepperX.Core.Models.ObjectExpiry.ToUtc(value);
            }
        }

        #endregion

        #region Private-Members

        private DateTime? _ExpiresUtc = null;
        private DateTime _TimestampUtc = DateTime.UtcNow;
        private string _Key = String.Empty;
        private string? _KeyBase64 = null;
        private string? _PreviousKeyBase64 = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty event.
        /// </summary>
        public ObjectEvent()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The event of a change to a name that no write of content made (archive/FILE_PROTOCOLS_PLAN.md FP4.4): a hard link gives an object
        /// one more key (<c>Written</c>, created), and removing one of an object's names takes a key away (<c>Deleted</c>) while
        /// the object lives on under its other names.
        /// </summary>
        /// <param name="eventType">Written or Deleted.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">The full key of the name.</param>
        /// <param name="row">The object's current row, or null when unknown.</param>
        /// <returns>Event.</returns>
        internal static ObjectEvent ForName(ObjectEventTypeEnum eventType, Container container, string key, Extent? row)
        {
            ArgumentNullException.ThrowIfNull(container);
            return new ObjectEvent
            {
                EventType = eventType,
                ContainerId = container.Id,
                ContainerName = container.Name,
                Key = key,
                ExtentId = row?.Id,
                ObjectId = row != null && row.ObjectId > 0 ? row.ObjectId : null,
                SizeBytes = row?.SizeBytes,
                ExpiresUtc = row?.ExpiresUtc,
                ValueType = row?.ValueType ?? ValueTypeEnum.String,
                Version = row?.Version,
                Created = eventType == ObjectEventTypeEnum.Written,
                TimestampUtc = DateTime.UtcNow
            };
        }

        /// <summary>
        /// Apply <see cref="KeyBase64"/> in preference to <see cref="Key"/> once an event is read (an event from
        /// another node).
        /// </summary>
        void IJsonOnDeserialized.OnDeserialized()
        {
            _Key = RedisKeyJsonConverter.ResolveKey(_Key, _KeyBase64) ?? String.Empty;
            _KeyBase64 = null;
            if (PreviousKey != null || _PreviousKeyBase64 != null) PreviousKey = RedisKeyJsonConverter.ResolveKey(PreviousKey, _PreviousKeyBase64);
            _PreviousKeyBase64 = null;
        }

        #endregion
    }
}
