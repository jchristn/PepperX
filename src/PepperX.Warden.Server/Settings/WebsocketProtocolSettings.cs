namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// WebSocket data plane limits and policy (W11): the largest message Warden inspects, when a connection is closed
    /// for repeated denials, whether browsers may send their token in the <c>access_token</c> query parameter, and how
    /// often open connections recheck their credentials. Not thread-safe; set at startup.
    /// </summary>
    public class WebsocketProtocolSettings
    {
        /// <summary>
        /// Largest WebSocket message, in bytes, in either direction (Switchboard's <c>Hooks.WebSocketMaxMessageBytes</c>).
        /// A larger message closes the connection with 1009. Default and maximum 64 MiB (Switchboard's ceiling; PepperX
        /// itself accepts up to 128 MiB), minimum 1 KiB.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 KiB to 64 MiB.</exception>
        public int MaxMessageBytes
        {
            get
            {
                return _MaxMessageBytes;
            }
            set
            {
                if (value < 1024 || value > 64 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(MaxMessageBytes), "MaxMessageBytes must be between 1 KiB and 64 MiB.");
                _MaxMessageBytes = value;
            }
        }

        /// <summary>
        /// Close a connection with 4403 after this many authorization denials on it. Zero (the default) never closes a
        /// connection for denials; each one is answered with an error envelope. Maximum 1000000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative or over 1000000.</exception>
        public int CloseAfterDenials
        {
            get
            {
                return _CloseAfterDenials;
            }
            set
            {
                if (value < 0 || value > 1000000) throw new ArgumentOutOfRangeException(nameof(CloseAfterDenials), "CloseAfterDenials must be between 0 and 1000000.");
                _CloseAfterDenials = value;
            }
        }

        /// <summary>
        /// Accept a session or bearer token in the upgrade's <c>access_token</c> query parameter, for browsers, whose
        /// WebSocket cannot set headers. The parameter is removed before the upgrade reaches a node and is redacted in
        /// audit and request history. Default true.
        /// </summary>
        public bool AllowQueryToken { get; set; } = true;

        /// <summary>
        /// How often, in seconds, every open connection rechecks its session or credential, so a token that expires
        /// closes its connection (4401) even when no authorization version moves. Default 30, minimum 5, maximum 3600.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 5 to 3600.</exception>
        public int RecheckIntervalSeconds
        {
            get
            {
                return _RecheckIntervalSeconds;
            }
            set
            {
                if (value < 5 || value > 3600) throw new ArgumentOutOfRangeException(nameof(RecheckIntervalSeconds), "RecheckIntervalSeconds must be between 5 and 3600.");
                _RecheckIntervalSeconds = value;
            }
        }

        /// <summary>
        /// Most requests one connection may have in flight (sent to the node, response not yet seen). A request over the
        /// limit is answered with 429 and not forwarded. Default 10000, minimum 1, maximum 1000000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 1000000.</exception>
        public int MaxPendingRequests
        {
            get
            {
                return _MaxPendingRequests;
            }
            set
            {
                if (value < 1 || value > 1000000) throw new ArgumentOutOfRangeException(nameof(MaxPendingRequests), "MaxPendingRequests must be between 1 and 1000000.");
                _MaxPendingRequests = value;
            }
        }

        private int _MaxMessageBytes = 64 * 1024 * 1024;
        private int _CloseAfterDenials = 0;
        private int _RecheckIntervalSeconds = 30;
        private int _MaxPendingRequests = 10000;
    }
}
