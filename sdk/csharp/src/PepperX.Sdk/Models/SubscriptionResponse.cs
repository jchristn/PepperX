namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The result of creating an object event subscription.
    /// </summary>
    public class SubscriptionResponse
    {
        #region Public-Members

        /// <summary>Subscription identifier.</summary>
        public string SubscriptionId { get; set; } = String.Empty;

        /// <summary>The filter the server applied. Never null.</summary>
        public ObjectEventFilter Filter
        {
            get
            {
                return _Filter;
            }
            set
            {
                _Filter = value ?? new ObjectEventFilter();
            }
        }

        /// <summary>Whether the subscription receives events from every node in the cluster.</summary>
        public bool ClusterWide { get; set; } = false;

        #endregion

        #region Private-Members

        private ObjectEventFilter _Filter = new ObjectEventFilter();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty subscription response.
        /// </summary>
        public SubscriptionResponse()
        {
        }

        #endregion
    }
}
