namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;

    /// <summary>
    /// How often scripts have called one command in one container, and with what result. It holds nothing of a call's arguments but
    /// the keys that the server wants as samples.
    /// </summary>
    public sealed class ScriptCommandTally
    {
        #region Public-Members

        /// <summary>
        /// The command, or the subcommand when it has one.
        /// </summary>
        public RespCommandSpec Spec { get; }

        /// <summary>
        /// Protocol of the script's caller.
        /// </summary>
        public CommandSourceEnum Source { get; }

        /// <summary>
        /// The container that the script had selected.
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// Calls that ran.
        /// </summary>
        public long Calls { get; private set; } = 0;

        /// <summary>
        /// Calls among <see cref="Calls"/> that answered with an error.
        /// </summary>
        public long Failed { get; private set; } = 0;

        /// <summary>
        /// Calls that were refused before they ran.
        /// </summary>
        public long Rejected { get; private set; } = 0;

        /// <summary>
        /// How long the calls took together, in microseconds.
        /// </summary>
        public long Microseconds { get; private set; } = 0;

        /// <summary>
        /// Errors by their code, the first word of the text.
        /// </summary>
        public IReadOnlyDictionary<string, long> Errors => _Errors;

        /// <summary>
        /// Keys for the statistics of busy keys, see <see cref="IScriptServerCommands.SampleKey"/>.
        /// </summary>
        public IReadOnlyList<byte[]> Keys => _Keys;

        #endregion

        #region Private-Members

        private readonly Dictionary<string, long> _Errors = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly List<byte[]> _Keys = new List<byte[]>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate, with no calls.
        /// </summary>
        /// <param name="spec">Command.</param>
        /// <param name="source">Protocol of the script's caller.</param>
        /// <param name="containerId">Container.</param>
        public ScriptCommandTally(RespCommandSpec spec, CommandSourceEnum source, string containerId)
        {
            Spec = spec ?? throw new ArgumentNullException(nameof(spec));
            Source = source;
            ContainerId = containerId ?? throw new ArgumentNullException(nameof(containerId));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count one call.
        /// </summary>
        /// <param name="elapsed">How long it took, or null when it was refused before it ran.</param>
        /// <param name="reply">Its reply.</param>
        public void Add(TimeSpan? elapsed, CommandReply reply)
        {
            ArgumentNullException.ThrowIfNull(reply);
            if (elapsed == null)
            {
                Rejected++;
            }
            else
            {
                Calls++;
                Microseconds += (long)elapsed.Value.TotalMicroseconds;
                if (reply.IsError) Failed++;
            }
            if (!reply.IsError) return;
            // PepperX's own errors have few codes, and a script cannot make up others for the commands that it calls.
            string code = RespErrorCode.Of(reply.AsString());
            _Errors[code] = _Errors.GetValueOrDefault(code) + 1;
        }

        /// <summary>
        /// Keep a key.
        /// </summary>
        /// <param name="key">Key.</param>
        public void AddKey(byte[] key)
        {
            ArgumentNullException.ThrowIfNull(key);
            _Keys.Add(key);
        }

        #endregion
    }
}
