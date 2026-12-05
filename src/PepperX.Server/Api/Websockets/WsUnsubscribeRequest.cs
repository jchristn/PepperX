namespace PepperX.Server.Api.Websockets
{
    /// <summary>
    /// Body of an <c>Unsubscribe</c> operation.
    /// </summary>
    public class WsUnsubscribeRequest
    {
        #region Public-Members

        /// <summary>
        /// The subscription to end, or null to end every subscription on this connection.
        /// </summary>
        public string? SubscriptionId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty request.
        /// </summary>
        public WsUnsubscribeRequest()
        {
        }

        #endregion
    }
}
