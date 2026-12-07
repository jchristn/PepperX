namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One data-type command for the command interface (<c>POST /v1.0/containers/{c}/command</c>). The key is
    /// separate from the arguments; commands with more keys (SMOVE, LMOVE, RENAME, ZUNIONSTORE) take the extra keys
    /// as arguments, in the same container. Keyless commands (FT.SEARCH, TS.MRANGE, XREADGROUP, KEYS) leave
    /// <see cref="Key"/> null and carry their keys in <see cref="Arguments"/>. <c>""</c> is the empty key, not a
    /// keyless command. A key whose bytes are not valid UTF-8 travels as <see cref="KeyBase64"/> with
    /// <see cref="Key"/> null; set <see cref="KeyBytes"/> to fill the right field.
    /// </summary>
    public class CommandRequest
    {
        #region Public-Members

        /// <summary>The key the command addresses as text (<c>""</c> is the empty key), or null for a keyless command or
        /// a binary key carried in <see cref="KeyBase64"/>.</summary>
        public string? Key { get; set; } = null;

        /// <summary>Standard base64 of the key bytes, for a key that is not valid UTF-8; otherwise null. When set
        /// together with <see cref="Key"/>, both must name the same bytes or the server refuses the request (400).</summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary>
        /// The key as bytes. Reading returns <see cref="KeyBase64"/> decoded when set, otherwise the UTF-8 bytes of
        /// <see cref="Key"/>, otherwise null. Setting fills <see cref="Key"/> for valid UTF-8 and
        /// <see cref="KeyBase64"/> otherwise; null makes the command keyless.
        /// </summary>
        [JsonIgnore]
        public byte[]? KeyBytes
        {
            get
            {
                return PepperXKey.FromWire(Key, KeyBase64);
            }
            set
            {
                PepperXKey.ToWire(value, out string? key, out string? keyBase64);
                Key = key;
                KeyBase64 = keyBase64;
            }
        }

        /// <summary>The command name, for example <c>HINCRBY</c>.</summary>
        public string Command { get; set; } = String.Empty;

        /// <summary>The command's remaining arguments: strings or numbers.</summary>
        public List<object?> Arguments
        {
            get
            {
                return _Arguments;
            }
            set
            {
                _Arguments = value ?? new List<object?>();
            }
        }

        /// <summary>Set to <c>Base64</c> when every string argument is base64 of binary data; otherwise null.</summary>
        public string? ArgumentEncoding { get; set; } = null;

        #endregion

        #region Private-Members

        private List<object?> _Arguments = new List<object?>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty command.
        /// </summary>
        public CommandRequest()
        {
        }

        /// <summary>
        /// Instantiate a command.
        /// </summary>
        /// <param name="key">The key, <c>""</c> for the empty key, or null for a keyless command.</param>
        /// <param name="command">The command name.</param>
        /// <param name="arguments">The remaining arguments: strings or numbers.</param>
        /// <exception cref="ArgumentNullException"><paramref name="command"/> is null or empty.</exception>
        public CommandRequest(string? key, string command, params object?[] arguments)
        {
            if (String.IsNullOrEmpty(command)) throw new ArgumentNullException(nameof(command));
            Key = key;
            Command = command;
            if (arguments != null) _Arguments.AddRange(arguments);
        }

        /// <summary>
        /// Instantiate a command addressing a key given as bytes. Bytes that are valid UTF-8 travel as
        /// <see cref="Key"/>, others as <see cref="KeyBase64"/>; an empty array is the empty key.
        /// </summary>
        /// <param name="key">The key bytes.</param>
        /// <param name="command">The command name.</param>
        /// <param name="arguments">The remaining arguments: strings or numbers.</param>
        /// <returns>The command.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="key"/> is null, or <paramref name="command"/> is null
        /// or empty.</exception>
        public static CommandRequest ForKeyBytes(byte[] key, string command, params object?[] arguments)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            CommandRequest request = new CommandRequest(null, command, arguments);
            request.KeyBytes = key;
            return request;
        }

        #endregion
    }
}
