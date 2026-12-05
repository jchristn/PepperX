namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Arguments for a server-pushed object event notification.
    /// </summary>
    public class ObjectEventNotification : EventArgs
    {
        #region Public-Members

        /// <summary>Identifier of the subscription that matched the event.</summary>
        public string SubscriptionId { get; set; } = String.Empty;

        /// <summary>The event. Never null.</summary>
        public ObjectEvent Event
        {
            get
            {
                return _Event;
            }
            set
            {
                _Event = value ?? new ObjectEvent();
            }
        }

        #endregion

        #region Private-Members

        private ObjectEvent _Event = new ObjectEvent();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty notification arguments.
        /// </summary>
        public ObjectEventNotification()
        {
        }

        #endregion
    }
}
