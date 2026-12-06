namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A stream consumer group. On write, groups are restored with their last delivered id; pending entries are not
    /// restored.
    /// </summary>
    public class StreamGroup
    {
        #region Public-Members

        /// <summary>Group name.</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>The last entry id delivered to the group.</summary>
        public string LastDeliveredId { get; set; } = "0-0";

        /// <summary>Entries read by the group, when known.</summary>
        public long? EntriesRead { get; set; } = null;

        /// <summary>Consumer names. Informational on write.</summary>
        public List<string> Consumers
        {
            get
            {
                return _Consumers;
            }
            set
            {
                _Consumers = value ?? new List<string>();
            }
        }

        /// <summary>Entries delivered and not yet acknowledged. Informational on write.</summary>
        public long Pending { get; set; } = 0;

        #endregion

        #region Private-Members

        private List<string> _Consumers = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty group.
        /// </summary>
        public StreamGroup()
        {
        }

        /// <summary>
        /// Instantiate a group.
        /// </summary>
        /// <param name="name">Group name.</param>
        /// <param name="lastDeliveredId">The last entry id delivered to the group.</param>
        public StreamGroup(string name, string lastDeliveredId)
        {
            Name = name ?? String.Empty;
            LastDeliveredId = lastDeliveredId ?? "0-0";
        }

        #endregion
    }
}
