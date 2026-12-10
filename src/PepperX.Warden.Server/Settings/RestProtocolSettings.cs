namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// REST data plane limits (W8): how much of a request body the decision hook buffers to classify and rewrite it,
    /// and how much of a response body is held in memory to rewrite backend container names. Not thread-safe; set at
    /// startup.
    /// </summary>
    public class RestProtocolSettings
    {
        /// <summary>
        /// Largest request body, in bytes, buffered for the decision hook on the routes whose body Warden must read
        /// (<c>/command</c>, <c>/transaction</c>, the enumerate routes, container create, backups). A larger body on one
        /// of those routes is refused with 413. Object uploads are never buffered. Default 1 MiB, minimum 1 KiB,
        /// maximum 128 MiB (PepperX's largest message; Switchboard 7.2 inspects up to 256 MiB).
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 KiB to 128 MiB.</exception>
        public long DecisionBodyLimitBytes
        {
            get
            {
                return _DecisionBodyLimitBytes;
            }
            set
            {
                if (value < 1024 || value > DataPlaneSettings.MaxInspectedBytes) throw new ArgumentOutOfRangeException(nameof(DecisionBodyLimitBytes), "DecisionBodyLimitBytes must be between 1 KiB and 128 MiB.");
                _DecisionBodyLimitBytes = value;
            }
        }

        /// <summary>
        /// Largest response body, in bytes, held in memory to rewrite backend container names on list, search,
        /// analytics, backup, and container routes. A larger list response is answered with 502 rather than relayed
        /// unrewritten. Default 8 MiB, minimum 64 KiB, maximum 128 MiB.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 64 KiB to 128 MiB.</exception>
        public long ResponseBufferLimitBytes
        {
            get
            {
                return _ResponseBufferLimitBytes;
            }
            set
            {
                if (value < 64 * 1024 || value > DataPlaneSettings.MaxInspectedBytes) throw new ArgumentOutOfRangeException(nameof(ResponseBufferLimitBytes), "ResponseBufferLimitBytes must be between 64 KiB and 128 MiB.");
                _ResponseBufferLimitBytes = value;
            }
        }

        /// <summary>
        /// Largest response body, in bytes, buffered on routes whose successful replies carry tenant data that is never
        /// rewritten (<c>/command</c>, <c>/transaction</c>), so their error bodies can be rewritten. A larger response
        /// passes through untouched. Default 64 KiB, minimum 1 KiB, maximum 1 MiB.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 KiB to 1 MiB.</exception>
        public long ErrorBufferLimitBytes
        {
            get
            {
                return _ErrorBufferLimitBytes;
            }
            set
            {
                if (value < 1024 || value > 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(ErrorBufferLimitBytes), "ErrorBufferLimitBytes must be between 1 KiB and 1 MiB.");
                _ErrorBufferLimitBytes = value;
            }
        }

        /// <summary>
        /// Largest page size Warden lets through on rewritten list routes (object listings, searches, backups,
        /// containers), so a full page fits in <see cref="ResponseBufferLimitBytes"/>. Larger requested page sizes are
        /// lowered to this value. Default 1000, minimum 1, maximum 1000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 1000.</exception>
        public int MaxListResults
        {
            get
            {
                return _MaxListResults;
            }
            set
            {
                if (value < 1 || value > 1000) throw new ArgumentOutOfRangeException(nameof(MaxListResults), "MaxListResults must be between 1 and 1000.");
                _MaxListResults = value;
            }
        }

        private long _DecisionBodyLimitBytes = 1024 * 1024;
        private long _ResponseBufferLimitBytes = 8L * 1024 * 1024;
        private long _ErrorBufferLimitBytes = 64 * 1024;
        private int _MaxListResults = 1000;
    }
}
