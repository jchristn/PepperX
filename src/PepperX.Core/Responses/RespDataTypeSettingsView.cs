namespace PepperX.Core.Responses
{
    using System;
    using PepperX.Core.Settings;

    /// <summary>
    /// The RESP data-type block of <c>GET /v1.0/admin/settings</c> (section 4): keyspace notifications,
    /// transactions, pub/sub, and streams.
    /// </summary>
    public class RespDataTypeSettingsView
    {
        #region Public-Members

        /// <summary>
        /// <c>Resp.NotifyKeyspaceEvents</c> in Redis flag syntax; empty is off. Live.
        /// </summary>
        public string NotifyKeyspaceEvents { get; set; } = String.Empty;

        /// <summary>
        /// <c>Resp.MaxTransactionCommands</c>. Live.
        /// </summary>
        public int MaxTransactionCommands { get; set; } = 0;

        /// <summary>
        /// <c>Resp.MaxSubscriptionsPerConnection</c>. Needs a restart.
        /// </summary>
        public int MaxSubscriptionsPerConnection { get; set; } = 0;

        /// <summary>
        /// <c>Resp.PubSubOutputBufferBytes</c>. Needs a restart.
        /// </summary>
        public long PubSubOutputBufferBytes { get; set; } = 0;

        /// <summary>
        /// <c>Resp.StreamNodeMaxEntries</c> (<c>stream-node-max-entries</c>). Live.
        /// </summary>
        public int StreamNodeMaxEntries { get; set; } = 0;

        /// <summary>
        /// <c>Resp.StreamNodeMaxBytes</c> (<c>stream-node-max-bytes</c>). Live.
        /// </summary>
        public long StreamNodeMaxBytes { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RespDataTypeSettingsView()
        {
        }

        /// <summary>
        /// Build from RESP settings.
        /// </summary>
        /// <param name="resp">RESP settings.</param>
        /// <returns>View.</returns>
        public static RespDataTypeSettingsView FromSettings(RespSettings resp)
        {
            if (resp == null) return new RespDataTypeSettingsView();
            return new RespDataTypeSettingsView
            {
                NotifyKeyspaceEvents = resp.NotifyKeyspaceEvents,
                MaxTransactionCommands = resp.MaxTransactionCommands,
                MaxSubscriptionsPerConnection = resp.MaxSubscriptionsPerConnection,
                PubSubOutputBufferBytes = resp.PubSubOutputBufferBytes,
                StreamNodeMaxEntries = resp.StreamNodeMaxEntries,
                StreamNodeMaxBytes = resp.StreamNodeMaxBytes
            };
        }

        #endregion
    }
}
