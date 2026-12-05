namespace PepperX.Core.Events
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A change to one object, delivered to event subscribers. Carries identifiers and metadata only, never
    /// the payload. Events from a single node arrive in the order that node produced them; there is no ordering
    /// guarantee across nodes.
    /// </summary>
    public class ObjectEvent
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
        /// Object key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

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
