namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Sockets;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.SharedState;

    /// <summary>
    /// Removes a tenant's scripts and libraries over RESP: one short connection to each node enters the tenant's script
    /// scope (<c>PEPPERX.SCRIPTCONTEXT</c>) and sends <c>FUNCTION FLUSH</c> and <c>SCRIPT FLUSH</c>. Every node is asked,
    /// because nodes in Memory mode keep their own scripts; nodes that share a database answer for the same ones, which is
    /// harmless. A library that appears after that is removed again. Thread-safe.
    /// </summary>
    public sealed class ScriptScopeCleaner : IScriptScopeCleaner
    {
        /// <inheritdoc />
        public bool IsRequired
        {
            get
            {
                return _Required();
            }
        }

        private const string _LibrariesRemain = "libraries are loaded again after every removal";
        private const int _Passes = 5;
        private const int _PauseMs = 500;
        private readonly NodeEndpointList _Nodes;
        private readonly Func<bool> _Required;
        private readonly TimeSpan _Timeout;
        private readonly TimeSpan _Settle;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="nodes">RESP endpoints of every node.</param>
        /// <param name="required">Reads whether a failure must keep the tenant (scripting is enabled).</param>
        /// <param name="timeout">Longest time for one node. Must be positive.</param>
        /// <param name="settle">How long after a tenant is disabled another replica may still serve it.</param>
        /// <exception cref="ArgumentNullException"><paramref name="nodes"/> or <paramref name="required"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is not positive.</exception>
        public ScriptScopeCleaner(NodeEndpointList nodes, Func<bool> required, TimeSpan timeout, TimeSpan settle)
        {
            _Nodes = nodes ?? throw new ArgumentNullException(nameof(nodes));
            _Required = required ?? throw new ArgumentNullException(nameof(required));
            if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout), "timeout must be positive.");
            _Timeout = timeout;
            _Settle = settle;
        }

        /// <summary>
        /// The script scope of a tenant on the node, which separates its scripts and libraries from every other tenant's.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <returns>The scope.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        public static string ScopeOf(string tenantId)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return "t:" + tenantId;
        }

        /// <inheritdoc />
        public async Task<List<string>> RemoveAsync(string tenantId, TimeSpan disabledFor, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            if (IsRequired && disabledFor < _Settle) await Task.Delay(_Settle - disabledFor, token).ConfigureAwait(false);
            string context = "{\"Scope\":" + JsonSerializer.Serialize(ScopeOf(tenantId)) + ",\"Containers\":[],\"CommandSets\":[],\"AllowCrossDatabase\":false}";
            List<string[]> commands = new List<string[]>
            {
                new string[] { "PEPPERX.SCRIPTCONTEXT", context },
                new string[] { "FUNCTION", "FLUSH" },
                new string[] { "SCRIPT", "FLUSH" },
                new string[] { "FUNCTION", "LIST" }
            };

            List<string> failures = new List<string>();
            foreach (NodeEndpoint node in _Nodes.Endpoints)
            {
                string? failure = _LibrariesRemain;
                for (int pass = 0; pass < _Passes && failure == _LibrariesRemain; pass++)
                {
                    // A command that was on its way can still arrive.
                    if (pass > 0) await Task.Delay(_PauseMs, token).ConfigureAwait(false);
                    failure = await RemoveAsync(node, commands, token).ConfigureAwait(false);
                }

                if (failure != null) failures.Add("node " + node.Host + ":" + node.Port + ": " + failure);
            }

            return failures;
        }

        private async Task<string?> RemoveAsync(NodeEndpoint node, List<string[]> commands, CancellationToken token)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(_Timeout);
                try
                {
                    using (RespConnection connection = await RespConnection.ConnectAsync(node.Host, node.Port, null, limit.Token).ConfigureAwait(false))
                    {
                        foreach (string[] command in commands)
                        {
                            // One at a time: without the context, a flush would remove the scripts of the whole node.
                            CommandReply reply = (await connection.SendAsync(new List<string[]> { command }, limit.Token).ConfigureAwait(false))[0];
                            if (reply.IsError) return command[0] + " answered " + RespConnection.Text(reply);
                            if (command[1] == "LIST" && reply.Items != null && reply.Items.Count > 0) return _LibrariesRemain;
                        }

                        return null;
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return "no answer within " + (long)_Timeout.TotalMilliseconds + " ms";
                }
                catch (Exception e) when (e is SocketException || e is IOException || e is SharedStoreException)
                {
                    return e.Message;
                }
            }
        }
    }
}
