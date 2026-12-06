namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The <c>RespDataTypes</c> block of the settings response: RESP settings that concern data types.
    /// </summary>
    public class RespDataTypeSettings
    {
        #region Public-Members

        /// <summary>Keyspace notification flags, as in Redis <c>notify-keyspace-events</c>; empty means off.</summary>
        public string NotifyKeyspaceEvents { get; set; } = String.Empty;

        /// <summary>Most commands queued in one MULTI transaction.</summary>
        public int MaxTransactionCommands { get; set; } = 0;

        /// <summary>Most pub/sub subscriptions on one connection.</summary>
        public int MaxSubscriptionsPerConnection { get; set; } = 0;

        /// <summary>Pub/sub output buffer limit per connection in bytes.</summary>
        public long PubSubOutputBufferBytes { get; set; } = 0;

        /// <summary>Entries per stream node, as in Redis <c>stream-node-max-entries</c>; 0 means no limit.</summary>
        public int StreamNodeMaxEntries { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public RespDataTypeSettings()
        {
        }

        #endregion
    }
}
