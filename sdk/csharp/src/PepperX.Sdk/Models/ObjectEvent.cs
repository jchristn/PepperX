namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A change to an object, delivered to WebSocket subscribers.
    /// </summary>
    public class ObjectEvent
    {
        #region Public-Members

        /// <summary>Event identifier.</summary>
        public string EventId { get; set; } = String.Empty;

        /// <summary>Kind of change.</summary>
        public ObjectEventTypeEnum EventType { get; set; } = ObjectEventTypeEnum.Written;

        /// <summary>Owning container identifier.</summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>Owning container name.</summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>The key when its bytes are valid UTF-8 text (<c>""</c> is the empty key); null for a binary key, which
        /// <see cref="KeyBase64"/> carries.</summary>
        public string? Key { get; set; } = String.Empty;

        /// <summary>Standard base64 of the key bytes when the key is not valid UTF-8; otherwise null.</summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary>The key bytes, from <see cref="KeyBase64"/> when present and otherwise from <see cref="Key"/>;
        /// null when neither is set.</summary>
        [JsonIgnore]
        public byte[]? KeyBytes
        {
            get
            {
                return PepperXKey.FromWire(Key, KeyBase64);
            }
        }

        /// <summary>For <see cref="ObjectEventTypeEnum.Renamed"/>, the key the name had before the rename (a folder's ends in
        /// '/'); otherwise null. Null too for a binary previous key, which <see cref="PreviousKeyBase64"/> carries.</summary>
        public string? PreviousKey { get; set; } = null;

        /// <summary>Standard base64 of the previous key bytes when that key is not valid UTF-8; otherwise null.</summary>
        public string? PreviousKeyBase64 { get; set; } = null;

        /// <summary>The previous key bytes of a <see cref="ObjectEventTypeEnum.Renamed"/> event, from
        /// <see cref="PreviousKeyBase64"/> when present and otherwise from <see cref="PreviousKey"/>; null when neither is
        /// set.</summary>
        [JsonIgnore]
        public byte[]? PreviousKeyBytes
        {
            get
            {
                return PepperXKey.FromWire(PreviousKey, PreviousKeyBase64);
            }
        }

        /// <summary>Identifier of the extent backing the key after the change. May be null.</summary>
        public string? ExtentId { get; set; } = null;

        /// <summary>The object's ID, which the filesystem API uses and which stays the same when the object is renamed. Null when it is
        /// not known, and from a server that does not send it.</summary>
        public long? ObjectId { get; set; } = null;

        /// <summary>Payload size in bytes after the change. May be null.</summary>
        public long? SizeBytes { get; set; } = null;

        /// <summary>Expiry after the change, or null when the object never expires.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>Type of the value after the change. Null when talking to a server older than v0.2.0.</summary>
        public ValueTypeEnum? ValueType { get; set; } = null;

        /// <summary>The command that changed a structured value in place (for example <c>hset</c>), on
        /// <see cref="ObjectEventTypeEnum.Modified"/> events. May be null.</summary>
        public string? Command { get; set; } = null;

        /// <summary>Extra detail about the change, or null: <c>Evicted</c> for a Memory-mode eviction
        /// (<see cref="ObjectEventTypeEnum.Deleted"/>), <c>FolderKept</c> when a folder that existed only through its files got a key of its
        /// own (<see cref="ObjectEventTypeEnum.Written"/>), or the snapshot's name on a snapshot or clone event.</summary>
        public string? Reason { get; set; } = null;

        /// <summary>The snapshot identifier (<c>snp_</c>...) on a snapshot or clone event
        /// (<see cref="ObjectEventTypeEnum.SnapshotCreated"/>, <see cref="ObjectEventTypeEnum.SnapshotDeleted"/>,
        /// <see cref="ObjectEventTypeEnum.SnapshotRolledBack"/>, <see cref="ObjectEventTypeEnum.CloneCreated"/>,
        /// <see cref="ObjectEventTypeEnum.CloneReady"/>, <see cref="ObjectEventTypeEnum.CloneFailed"/>); otherwise null.
        /// For a clone event it is the snapshot copied, and the container fields name the clone. <see cref="Key"/> also
        /// holds the identifier, for compatibility with older clients.</summary>
        public string? SnapshotId { get; set; } = null;

        /// <summary>The value's version after the change, when the server reports it. May be null.</summary>
        public long? Version { get; set; } = null;

        /// <summary>Identifier of the node that made the change.</summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>UTC time the change was made, by the originating node's clock.</summary>
        public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty event.
        /// </summary>
        public ObjectEvent()
        {
        }

        #endregion
    }
}
