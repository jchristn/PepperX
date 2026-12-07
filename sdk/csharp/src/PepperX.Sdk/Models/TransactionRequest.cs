namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// Commands to run atomically, the equivalent of MULTI/EXEC, with optional watched keys. Each command names its
    /// own key.
    /// </summary>
    public class TransactionRequest
    {
        #region Public-Members

        /// <summary>Keys that must be unchanged for the commands to run, or null.</summary>
        public List<TransactionWatch>? Watch { get; set; } = null;

        /// <summary>The commands, in order.</summary>
        public List<CommandRequest> Commands
        {
            get
            {
                return _Commands;
            }
            set
            {
                _Commands = value ?? new List<CommandRequest>();
            }
        }

        #endregion

        #region Private-Members

        private List<CommandRequest> _Commands = new List<CommandRequest>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty transaction.
        /// </summary>
        public TransactionRequest()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a command.
        /// </summary>
        /// <param name="key">The key (<c>""</c> is the empty key), or null for a keyless command.</param>
        /// <param name="command">The command name.</param>
        /// <param name="arguments">The remaining arguments.</param>
        /// <returns>This request, for chaining.</returns>
        public TransactionRequest Add(string? key, string command, params object?[] arguments)
        {
            _Commands.Add(new CommandRequest(key, command, arguments));
            return this;
        }

        /// <summary>
        /// Watch a key at a version.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="version">The version it must still have; zero for a key that must not exist.</param>
        /// <returns>This request, for chaining.</returns>
        public TransactionRequest WatchKey(string key, long version)
        {
            if (Watch == null) Watch = new List<TransactionWatch>();
            Watch.Add(new TransactionWatch(key, version));
            return this;
        }

        /// <summary>
        /// Add a command addressing a key given as bytes (an empty array is the empty key).
        /// </summary>
        /// <param name="key">The key bytes.</param>
        /// <param name="command">The command name.</param>
        /// <param name="arguments">The remaining arguments.</param>
        /// <returns>This request, for chaining.</returns>
        public TransactionRequest AddKeyBytes(byte[] key, string command, params object?[] arguments)
        {
            _Commands.Add(CommandRequest.ForKeyBytes(key, command, arguments));
            return this;
        }

        /// <summary>
        /// Watch a key given as bytes at a version.
        /// </summary>
        /// <param name="key">The key bytes; an empty array is the empty key.</param>
        /// <param name="version">The version it must still have; zero for a key that must not exist.</param>
        /// <returns>This request, for chaining.</returns>
        public TransactionRequest WatchKey(byte[] key, long version)
        {
            if (Watch == null) Watch = new List<TransactionWatch>();
            Watch.Add(new TransactionWatch(key, version));
            return this;
        }

        #endregion
    }
}
