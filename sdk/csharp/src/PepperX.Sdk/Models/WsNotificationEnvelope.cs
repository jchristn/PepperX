namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A server-pushed message from the PepperX WebSocket surface. Push messages carry no request
    /// identifier; <see cref="Type"/> is <c>Notification</c> or <c>Overflow</c>.
    /// </summary>
    public class WsNotificationEnvelope
    {
        #region Public-Members

        /// <summary>Message type: <c>Notification</c> or <c>Overflow</c>. May be null.</summary>
        public string? Type { get; set; } = null;

        /// <summary>Identifier of the subscription the message belongs to. May be null.</summary>
        public string? SubscriptionId { get; set; } = null;

        /// <summary>The event, for notifications. May be null.</summary>
        public ObjectEvent? Event { get; set; } = null;

        /// <summary>Number of events dropped, for overflow messages. May be null.</summary>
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
