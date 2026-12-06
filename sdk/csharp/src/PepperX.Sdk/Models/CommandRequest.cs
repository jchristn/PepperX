namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One data-type command for the command interface (<c>POST /v1.0/containers/{c}/command</c>). The key is
    /// separate from the arguments; commands with more keys (SMOVE, LMOVE, RENAME, ZUNIONSTORE) take the extra keys
    /// as arguments, in the same container. Keyless commands (FT.SEARCH, TS.MRANGE, XREADGROUP, KEYS) leave
    /// <see cref="Key"/> null and carry their keys in <see cref="Arguments"/>.
    /// </summary>
    public class CommandRequest
    {
        #region Public-Members

        /// <summary>The key the command addresses, or null for a keyless command.</summary>
        public string? Key { get; set; } = null;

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
        /// <param name="key">The key, or null for a keyless command.</param>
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

        #endregion
    }
}
