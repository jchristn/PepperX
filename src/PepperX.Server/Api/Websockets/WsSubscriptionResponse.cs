namespace PepperX.Server.Api.Websockets
{
    using System;
    using PepperX.Core.Events;

    /// <summary>
    /// The result of a <c>Subscribe</c> operation.
    /// </summary>
    public class WsSubscriptionResponse
    {
        #region Public-Members

        /// <summary>
        /// Subscription identifier (prefix <c>sub_</c>). Every notification for this subscription carries it,
        /// and <c>Unsubscribe</c> takes it.
        /// </summary>
        public string SubscriptionId { get; set; } = String.Empty;

        /// <summary>
        /// The filter in effect.
        /// </summary>
        public ObjectEventFilter Filter { get; set; } = new ObjectEventFilter();

        /// <summary>
        /// Whether events from every node are delivered (true) or only events from the node this connection is
        /// attached to (false).
        /// </summary>
        public bool ClusterWide { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty response.
        /// </summary>
        public WsSubscriptionResponse()
        {
        }

        #endregion
    }
}
