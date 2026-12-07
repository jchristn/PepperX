namespace PepperX.Core.Requests
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Serialization;

    /// <summary>
    /// One data-type command for the command interface (D13): REST <c>POST /v1.0/containers/{c}/command</c>, the
    /// WebSocket <c>Command</c> operation, the MCP <c>pepperx_command</c> tool, and each entry of a transaction.
    /// <para>
    /// The key is separate from the arguments: <see cref="Arguments"/> are the command's remaining arguments, in
    /// Redis order, after the key. The key goes where Redis expects the command's first key (after the subcommand
    /// of <c>XGROUP</c>, <c>XINFO</c>, <c>OBJECT</c>, and <c>MEMORY</c>; after the operation of <c>BITOP</c>; after
    /// <c>numkeys</c> for <c>LMPOP</c>, <c>ZMPOP</c>, <c>SINTERCARD</c>, <c>ZINTERCARD</c>, <c>ZUNION</c>,
    /// <c>ZINTER</c>, <c>ZDIFF</c>, and <c>MSETEX</c>; after <c>STREAMS</c> for <c>XREAD</c> and
    /// <c>XREADGROUP</c>). Extra keys of multi-key commands are ordinary arguments. Keyless commands (D33:
    /// <c>FT.*</c>, <c>TS.MGET</c>, <c>TS.MRANGE</c>, <c>TS.MREVRANGE</c>, <c>TS.QUERYINDEX</c>, and the
    /// container-wide <c>KEYS</c>, <c>SCAN</c>, <c>DBSIZE</c>, <c>RANDOMKEY</c>, <c>FLUSHDB</c>) omit the key, and
    /// a command sent without a key takes <see cref="Arguments"/> as its whole argument list.
    /// </para>
    /// </summary>
    public class CommandRequest
    {
        #region Public-Members

        /// <summary>
        /// The key, or null for a keyless command; <c>""</c> is the empty key (D40). REST may carry it in the
        /// <c>key</c> or <c>keyBase64</c> query parameter instead; a transaction entry carries it here. Written as
        /// null for a key that is not valid UTF-8 (its bytes travel in <see cref="KeyBase64"/>, M24.6).
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string? Key { get; set; } = null;

        /// <summary>
        /// The key's bytes in standard or URL-safe base64, for a key that is not valid UTF-8 (M24.6); <c>""</c> is the
        /// empty key. When <see cref="Key"/> is also given, both must name the same bytes. Absent when null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64
        {
            get
            {
                return _KeyBase64 ?? RedisKeyJsonConverter.GetKeyBase64(Key);
            }
            set
            {
                _KeyBase64 = value;
            }
        }

        /// <summary>
        /// Command name, case-insensitive (<c>HSET</c>, <c>xgroup</c>).
        /// </summary>
        public string? Command { get; set; } = null;

        /// <summary>
        /// The remaining arguments: JSON strings or numbers. Numbers are passed as their JSON text (so
        /// <c>1.5</c> reaches the command as <c>"1.5"</c>).
        /// </summary>
        public List<object?>? Arguments { get; set; } = null;

        /// <summary>
        /// <c>Utf8</c> (default) or <c>Base64</c>: with <c>Base64</c>, every string argument is base64 of the bytes to
        /// send, for binary members and values. Numbers are unaffected.
        /// </summary>
        public string? ArgumentEncoding { get; set; } = null;

        #endregion

        #region Private-Members

        private string? _KeyBase64 = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty request.
        /// </summary>
        public CommandRequest()
        {
        }

        /// <summary>
        /// Instantiate a request.
        /// </summary>
        /// <param name="key">Key, or null.</param>
        /// <param name="command">Command name.</param>
        /// <param name="arguments">Remaining arguments.</param>
        public CommandRequest(string? key, string command, params object?[] arguments)
        {
            if (String.IsNullOrEmpty(command)) throw new ArgumentNullException(nameof(command));
            Key = key;
            Command = command;
            Arguments = new List<object?>(arguments ?? Array.Empty<object?>());
        }

        #endregion
    }
}
