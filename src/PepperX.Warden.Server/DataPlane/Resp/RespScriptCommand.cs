namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Resp;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// A command a Lua script can call on the node, with the scope a client needs to send the same command directly.
    /// Immutable and thread-safe.
    /// </summary>
    public sealed class RespScriptCommand
    {
        /// <summary>
        /// Every such command: the catalog without the commands flagged <c>noscript</c> and without <c>PEPPERX.*</c>,
        /// which the node refuses in every script. Never null.
        /// </summary>
        public static IReadOnlyList<RespScriptCommand> All => _All.Value;

        /// <summary>
        /// Lower-case name as the node's command table has it, such as <c>get</c> or <c>xgroup|create</c>.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// The command's scope; <see cref="OperationScopeMap.Unmapped"/> when Warden denies it to everyone.
        /// </summary>
        public OperationScope Scope { get; }

        /// <summary>
        /// Whether a connection with a tenant may never use it in a script, whatever the principal's permissions.
        /// <c>MOVE</c> is refused to tenant connections. Warden rewrites the replies of <c>PUBSUB</c>, which it cannot do
        /// inside a script.
        /// </summary>
        public bool NeverForTenants { get; }

        private static readonly Lazy<List<RespScriptCommand>> _All = new Lazy<List<RespScriptCommand>>(Build);

        private RespScriptCommand(string name, OperationScope scope, bool neverForTenants)
        {
            Name = name;
            Scope = scope;
            NeverForTenants = neverForTenants;
        }

        private static List<RespScriptCommand> Build()
        {
            List<RespScriptCommand> all = new List<RespScriptCommand>();
            foreach (RespCommandSpec spec in DataTypeCommandCatalog.AllWithSubcommands)
            {
                string name = spec.Name;
                if (spec.HasFlag("noscript") || name.StartsWith("pepperx.", StringComparison.Ordinal)) continue;
                int bar = name.IndexOf('|', StringComparison.Ordinal);
                OperationScope scope = bar < 0
                    ? OperationScopeMap.ClassifyResp(name, null)
                    : OperationScopeMap.ClassifyResp(name.Substring(0, bar), name.Substring(bar + 1));
                bool never = name == "move" || name == "pubsub" || name.StartsWith("pubsub|", StringComparison.Ordinal);
                all.Add(new RespScriptCommand(name, scope, never));
            }

            return all;
        }
    }
}
