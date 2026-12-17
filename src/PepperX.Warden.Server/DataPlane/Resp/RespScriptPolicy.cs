namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What one principal's scripts may do, in the form the node takes it (<c>PEPPERX.SCRIPTCONTEXT</c>): the containers
    /// they reach and the commands they may run in each. Built by <see cref="RespScriptPolicyBuilder"/>. Immutable and
    /// thread-safe, so connections share instances.
    /// </summary>
    public sealed class RespScriptPolicy
    {
        /// <summary>
        /// The argument of <c>PEPPERX.SCRIPTCONTEXT</c>. It holds backend container names, so it is never shown to a
        /// client. Never null.
        /// </summary>
        public string Json { get; }

        /// <summary>
        /// Whether some command a script can call is not permitted, so the node may have refusals to report
        /// (<c>PEPPERX.SCRIPTDENIALS</c>).
        /// </summary>
        public bool Refuses { get; }

        private readonly HashSet<string> _Containers;
        private readonly bool _AnyContainer;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="json">Context document.</param>
        /// <param name="refuses">Whether some command is not permitted.</param>
        /// <param name="containers">Backend containers considered, permitted or not, or null when the policy covers every
        /// container.</param>
        /// <exception cref="ArgumentException"><paramref name="json"/> is null or empty.</exception>
        public RespScriptPolicy(string json, bool refuses, IEnumerable<string>? containers)
        {
            ArgumentException.ThrowIfNullOrEmpty(json);
            Json = json;
            Refuses = refuses;
            _AnyContainer = containers == null;
            _Containers = containers == null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(containers, StringComparer.Ordinal);
        }

        /// <summary>
        /// Whether the policy was built with a container in mind. False means the container was selected after the
        /// policy was built, or by name, and a policy that includes it is needed.
        /// </summary>
        /// <param name="target">The connection's container, or null when none is selected.</param>
        /// <returns>True when it was.</returns>
        public bool Considers(RespContainerTarget? target)
        {
            return _AnyContainer || target == null || _Containers.Contains(target.BackendName);
        }
    }
}
