namespace PepperX.Warden.Server.Settings
{
    using System;

    /// <summary>
    /// MCP over HTTP data plane limits (W10): how much of a JSON-RPC body the decision hook buffers to classify and
    /// rewrite it, how much of a reply (or of one server-sent event) is held to rewrite container names, how long a
    /// session binding lives, and how long a learned session affinity lasts. Not thread-safe; set at startup.
    /// </summary>
    public class McpProtocolSettings
    {
        /// <summary>
        /// Largest JSON-RPC request body, in bytes, buffered for the decision hook on <c>POST /mcp</c> and
        /// <c>POST /rpc</c>. Every MCP message is inspected, so a larger body is refused with 413 and a JSON-RPC error.
        /// PepperX's <c>pepperx_object_write</c> carries the payload as base64, so this bounds MCP writes through Warden
        /// at about three quarters of it. Default 16 MiB, minimum 1 KiB, maximum 128 MiB (PepperX's largest message;
        /// Switchboard 7.2 inspects up to 256 MiB). Each body is held in memory while it is inspected, within
        /// <c>DataPlane.HookBufferBudgetBytes</c>.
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
        /// Largest JSON-RPC reply body, in bytes, held in memory to rewrite container names, and the largest single
        /// server-sent event on an event stream. A larger reply is answered with 502 rather than relayed unrewritten. A
        /// reply the node streams as server-sent events (a tool call that outlasts the node's keep-alive interval, or
        /// one that sends progress) is rewritten event by event, each event within this limit. A
        /// <c>pepperx_object_read</c> result carries the payload twice (text and structured content), so
        /// this should be at least three times PepperX's <c>Mcp.MaxInlineBytes</c>. Default 32 MiB, minimum 64 KiB,
        /// maximum 128 MiB.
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
        /// How long, in seconds, a session binding (<c>mcpsessions</c>) lives without use. Each use that finds less than
        /// half of it left extends it. A session ID whose binding lapsed is refused with 404, and the client starts a
        /// new session. Default 3600, minimum 60, maximum 604800 (7 days).
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 60 to 604800.</exception>
        public int SessionTtlSeconds
        {
            get
            {
                return _SessionTtlSeconds;
            }
            set
            {
                if (value < 60 || value > 604800) throw new ArgumentOutOfRangeException(nameof(SessionTtlSeconds), "SessionTtlSeconds must be between 60 and 604800.");
                _SessionTtlSeconds = value;
            }
        }

        /// <summary>
        /// How long, in seconds, the embedded Switchboard keeps a learned session affinity (<c>MCP-Session-Id</c> to the
        /// node that issued it) after its last use. With <c>SharedState.Enabled</c> the route is kept in the shared store,
        /// so every replica routes the session to the same node (W10.5), and each replica restarts its lifetime at most
        /// once every quarter of it. Default 300, matching PepperX's MCP session idle timeout; minimum 1, maximum 604800.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 604800.</exception>
        public int AffinityTtlSeconds
        {
            get
            {
                return _AffinityTtlSeconds;
            }
            set
            {
                if (value < 1 || value > 604800) throw new ArgumentOutOfRangeException(nameof(AffinityTtlSeconds), "AffinityTtlSeconds must be between 1 and 604800.");
                _AffinityTtlSeconds = value;
            }
        }

        private long _DecisionBodyLimitBytes = 16L * 1024 * 1024;
        private long _ResponseBufferLimitBytes = 32L * 1024 * 1024;
        private int _SessionTtlSeconds = 3600;
        private int _AffinityTtlSeconds = 300;
    }
}
