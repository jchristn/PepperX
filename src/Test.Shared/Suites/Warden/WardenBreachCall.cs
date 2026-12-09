namespace Test.Shared.Suites.Warden
{
    using System;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// One breach attempt that is replayed over more than one transport: who makes it, what it is, and its payload (an
    /// MCP tool and arguments, or a WebSocket envelope).
    /// </summary>
    public sealed class WardenBreachCall
    {
        /// <summary>
        /// The attacker. Never null.
        /// </summary>
        public CredentialSecret Attacker { get; }

        /// <summary>
        /// What is attempted. Never null.
        /// </summary>
        public string What { get; }

        /// <summary>
        /// MCP tool name, or null for a WebSocket envelope.
        /// </summary>
        public string? Tool { get; }

        /// <summary>
        /// MCP arguments (a JSON object) or the WebSocket envelope. Never null.
        /// </summary>
        public string Payload { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="attacker">The attacker.</param>
        /// <param name="what">What is attempted.</param>
        /// <param name="tool">MCP tool name, or null for a WebSocket envelope.</param>
        /// <param name="payload">Arguments or envelope.</param>
        /// <exception cref="ArgumentNullException"><paramref name="attacker"/>, <paramref name="what"/>, or
        /// <paramref name="payload"/> is null.</exception>
        public WardenBreachCall(CredentialSecret attacker, string what, string? tool, string payload)
        {
            Attacker = attacker ?? throw new ArgumentNullException(nameof(attacker));
            What = what ?? throw new ArgumentNullException(nameof(what));
            Tool = tool;
            Payload = payload ?? throw new ArgumentNullException(nameof(payload));
        }
    }
}
