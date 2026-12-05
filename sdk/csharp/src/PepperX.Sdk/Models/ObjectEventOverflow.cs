namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Arguments for a server-pushed overflow message: the subscriber fell behind and the server dropped
    /// events. Delivery has no replay, so resynchronize, for example by listing the affected objects again.
    /// </summary>
    public class ObjectEventOverflow : EventArgs
    {
        #region Public-Members

        /// <summary>Identifier of the subscription that dropped events.</summary>
        public string SubscriptionId { get; set; } = String.Empty;

        /// <summary>Number of events dropped.</summary>
        public long DroppedEvents { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty overflow arguments.
        /// </summary>
        public ObjectEventOverflow()
        {
        }

        #endregion
    }
}
