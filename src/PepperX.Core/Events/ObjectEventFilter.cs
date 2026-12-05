namespace PepperX.Core.Events
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// Selects which object events a subscription receives. Every criterion is optional; an empty filter
    /// matches every event on every container. Criteria combine with AND.
    /// </summary>
    public class ObjectEventFilter
    {
        #region Public-Members

        /// <summary>
        /// Container names to watch, or null/empty for all containers. Matched exactly (case-sensitive).
        /// </summary>
        public List<string>? Containers { get; set; } = null;

        /// <summary>
        /// Object key prefix to watch, or null/empty for every key. Matched case-sensitively.
        /// </summary>
        public string? KeyPrefix { get; set; } = null;

        /// <summary>
        /// Event types to receive, or null/empty for all types.
        /// </summary>
        public List<ObjectEventTypeEnum>? EventTypes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty filter that matches everything.
        /// </summary>
        public ObjectEventFilter()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Determine whether an event matches this filter.
        /// </summary>
        /// <param name="evt">Event.</param>
        /// <returns>True when the event satisfies every criterion that is set.</returns>
        public bool Matches(ObjectEvent evt)
        {
            if (evt == null) return false;
            if (Containers != null && Containers.Count > 0 && !Containers.Contains(evt.ContainerName)) return false;
            if (!String.IsNullOrEmpty(KeyPrefix) && !evt.Key.StartsWith(KeyPrefix, StringComparison.Ordinal)) return false;
            if (EventTypes != null && EventTypes.Count > 0 && !EventTypes.Contains(evt.EventType)) return false;
            return true;
        }

        /// <summary>
        /// Return a defensive copy of this filter.
        /// </summary>
        /// <returns>A copy.</returns>
        public ObjectEventFilter Clone()
        {
            return new ObjectEventFilter
            {
                Containers = Containers == null ? null : new List<string>(Containers),
                KeyPrefix = KeyPrefix,
                EventTypes = EventTypes == null ? null : new List<ObjectEventTypeEnum>(EventTypes)
            };
        }

        #endregion
    }
}
