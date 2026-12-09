namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// The hot shared state between Warden replicas (D11): a reserved PepperX container reached over RESP.
    /// </summary>
    public class SharedStateSettings
    {
        /// <summary>
        /// Whether the shared state store is used. When false, each replica keeps rate limits and affinity in memory.
        /// Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Reserved backend container name. Default <c>wx-system-state</c>. Never null or empty.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string Container
        {
            get
            {
                return _Container;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Container));
                _Container = value.Trim();
            }
        }

        /// <summary>
        /// Pub/sub channel for authorization change broadcasts. Default <c>wx.authz</c>. Never null or empty.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string AuthzChannel
        {
            get
            {
                return _AuthzChannel;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(AuthzChannel));
                _AuthzChannel = value.Trim();
            }
        }

        /// <summary>
        /// Pub/sub channel for container namespace cache invalidations (W7.1). Default <c>wx.containers</c>. Never null
        /// or empty.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string ContainerChannel
        {
            get
            {
                return _ContainerChannel;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(ContainerChannel));
                _ContainerChannel = value.Trim();
            }
        }

        private string _Container = "wx-system-state";
        private string _AuthzChannel = "wx.authz";
        private string _ContainerChannel = "wx.containers";
    }
}
