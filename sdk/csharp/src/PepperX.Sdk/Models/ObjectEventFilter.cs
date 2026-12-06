namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// Selects which object events a subscription receives. Every field is optional; a null field matches
    /// everything, and the fields that are set must all match.
    /// </summary>
    public class ObjectEventFilter
    {
        #region Public-Members

        /// <summary>Container names to watch, or null for every container.</summary>
        public List<string>? Containers { get; set; } = null;

        /// <summary>Key prefix to match, or null for every key.</summary>
        public string? KeyPrefix { get; set; } = null;

        /// <summary>Event types to receive, or null for every type.</summary>
        public List<ObjectEventTypeEnum>? EventTypes { get; set; } = null;

        /// <summary>Value types to receive events for, or null for every type. Requires a server with the
        /// <c>ValueTypes</c> subscription filter (V020_PLAN.md M14-02); older servers ignore it.</summary>
        public List<ValueTypeEnum>? ValueTypes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a filter that matches every event.
        /// </summary>
        public ObjectEventFilter()
        {
        }

        #endregion
    }
}
