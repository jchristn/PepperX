namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Lua scripts and functions over the command interface, for both <see cref="PepperXRestClient"/> and
    /// <see cref="PepperXWebsocketClient"/>. The node refuses them with <see cref="CommandNotAllowedException"/> unless its setting
    /// <c>Resp.Scripting.AllowOnCommandInterface</c> is on. A script reaches only the container of its request. Keys and arguments
    /// are text or numbers; for binary data, send a <see cref="CommandRequest"/> with <see cref="CommandRequest.ArgumentEncoding"/>.
    /// </summary>
    public static class PepperXScriptExtensions
    {
        #region Public-Methods

        /// <summary>
        /// Run a script. The client sends the SHA-1 of the source (<c>EVALSHA</c>) and sends the source itself (<c>EVAL</c>) only when
        /// the node answers <c>NOSCRIPT</c>, so a script that runs often is sent once per node.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="script">Lua source.</param>
        /// <param name="keys">The script's <c>KEYS</c>; null for none.</param>
        /// <param name="arguments">The script's <c>ARGV</c>: strings or numbers; null for none.</param>
        /// <param name="readOnly">Run as <c>EVALSHA_RO</c> and <c>EVAL_RO</c>, which refuse writes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The script's reply.</returns>
        /// <exception cref="CommandErrorException">The script failed, or exceeded a limit.</exception>
        /// <exception cref="CommandNotAllowedException">The node does not run scripts on the command interface.</exception>
        public static async Task<CommandReply> EvalAsync(this IPepperXCommandClient client, string container, string script, IEnumerable<string>? keys = null, IEnumerable<object?>? arguments = null, bool readOnly = false, CancellationToken token = default)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            CommandRequest bySha = Request(readOnly ? "EVALSHA_RO" : "EVALSHA", ScriptSha1(script), keys, arguments);
            try
            {
                return await client.ExecuteCommandAsync(container, bySha, token).ConfigureAwait(false);
            }
            catch (CommandErrorException ex) when (ex.IsNoScript)
            {
                List<object?> sent = new List<object?>(bySha.Arguments);
                sent[0] = script;
                CommandRequest bySource = new CommandRequest(null, readOnly ? "EVAL_RO" : "EVAL") { Arguments = sent };
                return await client.ExecuteCommandAsync(container, bySource, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Run a script that the node already knows, by its SHA-1 (<c>EVALSHA</c>).
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="sha1">The SHA-1 of the source in hexadecimal; see <see cref="ScriptSha1"/>.</param>
        /// <param name="keys">The script's <c>KEYS</c>; null for none.</param>
        /// <param name="arguments">The script's <c>ARGV</c>: strings or numbers; null for none.</param>
        /// <param name="readOnly">Run as <c>EVALSHA_RO</c>, which refuses writes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The script's reply.</returns>
        /// <exception cref="CommandErrorException">The node does not know the script (<see cref="CommandErrorException.IsNoScript"/>), or
        /// the script failed.</exception>
        /// <exception cref="CommandNotAllowedException">The node does not run scripts on the command interface.</exception>
        public static Task<CommandReply> EvalShaAsync(this IPepperXCommandClient client, string container, string sha1, IEnumerable<string>? keys = null, IEnumerable<object?>? arguments = null, bool readOnly = false, CancellationToken token = default)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            return client.ExecuteCommandAsync(container, Request(readOnly ? "EVALSHA_RO" : "EVALSHA", sha1, keys, arguments), token);
        }

        /// <summary>
        /// Call a function of a library (<c>FCALL</c>). Libraries are loaded over RESP with <c>FUNCTION LOAD</c>.
        /// </summary>
        /// <param name="client">Client.</param>
        /// <param name="container">Container name.</param>
        /// <param name="function">Function name.</param>
        /// <param name="keys">The function's keys; null for none.</param>
        /// <param name="arguments">The function's arguments: strings or numbers; null for none.</param>
        /// <param name="readOnly">Call as <c>FCALL_RO</c>, which takes only functions with the flag <c>no-writes</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The function's reply.</returns>
        /// <exception cref="CommandErrorException">The function does not exist, or failed.</exception>
        /// <exception cref="CommandNotAllowedException">The node does not run scripts on the command interface.</exception>
        public static Task<CommandReply> FCallAsync(this IPepperXCommandClient client, string container, string function, IEnumerable<string>? keys = null, IEnumerable<object?>? arguments = null, bool readOnly = false, CancellationToken token = default)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            return client.ExecuteCommandAsync(container, Request(readOnly ? "FCALL_RO" : "FCALL", function, keys, arguments), token);
        }

        /// <summary>
        /// The name <c>EVALSHA</c> knows a script by: the SHA-1 of its UTF-8 source in lowercase hexadecimal.
        /// </summary>
        /// <param name="script">Lua source.</param>
        /// <returns>40 hexadecimal digits.</returns>
        public static string ScriptSha1(string script)
        {
            if (script == null) throw new ArgumentNullException(nameof(script));
            return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(script))).ToLowerInvariant();
        }

        #endregion

        #region Private-Methods

        private static CommandRequest Request(string command, string script, IEnumerable<string>? keys, IEnumerable<object?>? arguments)
        {
            if (String.IsNullOrEmpty(script)) throw new ArgumentNullException(nameof(script));
            List<object?> all = new List<object?> { script, 0 };
            if (keys != null) all.AddRange(keys);
            all[1] = all.Count - 2;
            if (arguments != null) all.AddRange(arguments);
            return new CommandRequest(null, command) { Arguments = all };
        }

        #endregion
    }
}
