namespace PepperX.Server.Api.Websockets
{
    using System;
    using PepperX.Core.Events;

    /// <summary>
    /// A server-initiated message pushed to a WebSocket client that has subscribed to object events. Unlike a
    /// <see cref="WsResponseEnvelope"/>, it answers no request: it has no <c>RequestId</c>, and its
    /// <see cref="Type"/> is <c>Notification</c> or <c>Overflow</c> rather than <c>Response</c>.
    /// </summary>
    public class WsNotificationEnvelope
    {
        #region Public-Members

        /// <summary>
        /// Message type: <c>Notification</c> carries one <see cref="Event"/>; <c>Overflow</c> reports that
        /// <see cref="DroppedEvents"/> events were dropped because the subscriber fell behind, and the client
        /// should resynchronize (for example by listing the objects it cares about).
        /// </summary>
        public string Type { get; set; } = "Notification";

        /// <summary>
        /// The subscription this message belongs to.
        /// </summary>
        public string SubscriptionId { get; set; } = String.Empty;

        /// <summary>
        /// The event, for <c>Notification</c> messages. Null for <c>Overflow</c>.
        /// </summary>
        public ObjectEvent? Event { get; set; } = null;

        /// <summary>
        /// Number of events dropped since the last message, for <c>Overflow</c> messages. Null otherwise.
        /// </summary>
        public long? DroppedEvents { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty notification envelope.
        /// </summary>
        public WsNotificationEnvelope()
        {
        }

        #endregion
    }
}
