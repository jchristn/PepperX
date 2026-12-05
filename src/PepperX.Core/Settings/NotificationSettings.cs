namespace PepperX.Core.Settings
{
    using System;

    /// <summary>
    /// Configuration for object change notifications, delivered to WebSocket subscribers. Delivery is
    /// at-most-once with no replay: a subscriber that is disconnected or too slow misses events.
    /// </summary>
    public class NotificationSettings
    {
        #region Public-Members

        /// <summary>
        /// Whether object events are published at all. Default true. When false, subscribe requests are
        /// refused and no events are produced.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Whether events fan out across nodes through PostgreSQL <c>LISTEN</c>/<c>NOTIFY</c>. Default true.
        /// When true, a subscriber on any node sees changes made through every node. When false, a subscriber
        /// sees only changes made through the node it is connected to.
        /// </summary>
        public bool ClusterFanout { get; set; } = true;

        /// <summary>
        /// PostgreSQL channel used for cluster fan-out. Default <c>pepperx_object_events</c>. Every node in a
        /// cluster must use the same value. Letters, digits, and underscores only.
        /// </summary>
        public string Channel
        {
            get
            {
                return _Channel;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Channel));
                foreach (char c in value)
                {
                    if (!(Char.IsLetterOrDigit(c) || c == '_')) throw new ArgumentException("Channel may contain only letters, digits, and underscores.", nameof(Channel));
                }
                _Channel = value;
            }
        }

        /// <summary>
        /// Events buffered per subscription before it overflows. Clamped to the range 10 to 100000. Default
        /// 1000. When a subscription's buffer is full, further events are dropped and the subscriber receives
        /// one <c>Overflow</c> notification once it catches up.
        /// </summary>
        public int SubscriberQueueSize
        {
            get
            {
                return _SubscriberQueueSize;
            }
            set
            {
                _SubscriberQueueSize = Math.Clamp(value, 10, 100000);
            }
        }

        /// <summary>
        /// Maximum concurrent subscriptions on one WebSocket connection. Clamped to the range 1 to 1000.
        /// Default 32.
        /// </summary>
        public int MaxSubscriptionsPerConnection
        {
            get
            {
                return _MaxSubscriptionsPerConnection;
            }
            set
            {
                _MaxSubscriptionsPerConnection = Math.Clamp(value, 1, 1000);
            }
        }

        /// <summary>
        /// Events buffered for publication to the database before new events are dropped. Clamped to the
        /// range 100 to 1000000. Default 10000. Publication never blocks or fails a write.
        /// </summary>
        public int PublishQueueSize
        {
            get
            {
                return _PublishQueueSize;
            }
            set
            {
                _PublishQueueSize = Math.Clamp(value, 100, 1000000);
            }
        }

        #endregion

        #region Private-Members

        private string _Channel = "pepperx_object_events";
        private int _SubscriberQueueSize = 1000;
        private int _MaxSubscriptionsPerConnection = 32;
        private int _PublishQueueSize = 10000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate notification settings with defaults.
        /// </summary>
        public NotificationSettings()
        {
        }

        #endregion
    }
}
