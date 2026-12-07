namespace PepperX.Server.Api.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using System.Threading;
    using System.Threading.Tasks;
    using Voltaic.Core;
    using Voltaic.Mcp;

    /// <summary>
    /// Limits what a Voltaic MCP server advertises to what PepperX serves: tools only. Voltaic 2.4.1 always
    /// declares the prompts, resources, and completions capabilities (and logging by default) in the
    /// <c>initialize</c> and <c>server/discover</c> results and has no setting to turn them off, so this wraps
    /// those two methods to remove the capabilities and unregisters the methods behind them, which then answer
    /// <c>-32601</c> as any unknown method does.
    /// </summary>
    internal static class McpCapabilityFilter
    {
        #region Private-Members

        private static readonly string[] _UnservedMethods = new string[]
        {
            "resources/list", "resources/templates/list", "resources/read", "resources/subscribe", "resources/unsubscribe",
            "prompts/list", "prompts/get", "completion/complete", "logging/setLevel"
        };

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Apply the filter to an MCP server (HTTP or TCP).
        /// </summary>
        /// <param name="server">Voltaic MCP server.</param>
        /// <returns>True when applied; false when the server's method table could not be found.</returns>
        internal static bool Apply(object server)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));

            Dictionary<string, Func<RpcParameters?, CancellationToken, Task<object>>>? methods = FindMethods(server);
            if (methods == null) return false;

            Wrap(methods, "initialize");
            Wrap(methods, "server/discover");
            foreach (string method in _UnservedMethods) methods.Remove(method);
            return true;
        }

        #endregion

        #region Private-Methods

        private static Dictionary<string, Func<RpcParameters?, CancellationToken, Task<object>>>? FindMethods(object server)
        {
            for (Type? type = server.GetType(); type != null; type = type.BaseType)
            {
                FieldInfo? field = type.GetField("_Methods", BindingFlags.Instance | BindingFlags.NonPublic);
                if (field != null && field.GetValue(server) is Dictionary<string, Func<RpcParameters?, CancellationToken, Task<object>>> methods) return methods;
            }

            return null;
        }

        private static void Wrap(Dictionary<string, Func<RpcParameters?, CancellationToken, Task<object>>> methods, string name)
        {
            if (!methods.TryGetValue(name, out Func<RpcParameters?, CancellationToken, Task<object>>? inner)) return;
            methods[name] = async (args, token) =>
            {
                object result = await inner(args, token).ConfigureAwait(false);
                Strip(result);
                return result;
            };
        }

        private static void Strip(object result)
        {
            McpServerCapabilities? capabilities = null;
            if (result is McpDiscoverResult discover) capabilities = discover.Capabilities;
            else if (result is IDictionary<string, object?> map && map.TryGetValue("capabilities", out object? value)) capabilities = value as McpServerCapabilities;
            if (capabilities == null) return;

            capabilities.Prompts = null;
            capabilities.Resources = null;
            capabilities.Completions = null;
            capabilities.Logging = null;
        }

        #endregion
    }
}
