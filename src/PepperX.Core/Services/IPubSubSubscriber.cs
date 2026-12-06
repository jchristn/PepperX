namespace PepperX.Core.Services
{
    /// <summary>
    /// A pub/sub receiver registered with an <see cref="IPubSubBroker"/> (a RESP connection). The subscriber
    /// keeps its own list of subscriptions for replies and counts; the broker only indexes them for delivery.
    /// </summary>
    public interface IPubSubSubscriber
    {
        /// <summary>
        /// A node-unique identifier (the RESP client id).
        /// </summary>
        long SubscriberId { get; }

        /// <summary>
        /// Deliver a message. Called on the publisher's thread: must not block. A subscriber whose bounded output
        /// is full returns false and arranges its own disconnection.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <returns>True when the message was accepted for delivery.</returns>
        bool Deliver(PubSubMessage message);
    }
}
