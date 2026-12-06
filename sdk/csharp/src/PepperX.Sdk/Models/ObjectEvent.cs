namespace PepperX.Sdk.Models
{
    using System;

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

        /// <summary>Object key.</summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>Identifier of the extent backing the key after the change. May be null.</summary>
        public string? ExtentId { get; set; } = null;

        /// <summary>Payload size in bytes after the change. May be null.</summary>
        public long? SizeBytes { get; set; } = null;

        /// <summary>Expiry after the change, or null when the object never expires.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>Type of the value after the change. Null when talking to a server older than v0.2.0.</summary>
        public ValueTypeEnum? ValueType { get; set; } = null;

        /// <summary>The command that changed a structured value in place (for example <c>hset</c>), on
        /// <see cref="ObjectEventTypeEnum.Modified"/> events. May be null.</summary>
        public string? Command { get; set; } = null;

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
