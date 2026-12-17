namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Resp;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// What others see of scripts besides their writes: statistics and messages in the log. An attempt that is undone and run again must
    /// leave none of it, so it waits here until the last attempt has ended. Calls are counted and not kept, so that a script cannot make
    /// this large, and <see cref="HeldBytes"/> goes to the memory limit of the script. Not thread-safe: a script runs one command at a time.
    /// </summary>
    internal sealed class ScriptEffects
    {
        #region Internal-Members

        /// <summary>Most keys kept as samples.</summary>
        internal const int MaxKeys = 1000;

        /// <summary>Most messages kept. The log takes no more in a second.</summary>
        internal const int MaxMessages = ScriptLogLimit.PerSecond;

        /// <summary>About how much memory this uses, with what the scripts have the engine hold until the commit.</summary>
        internal long HeldBytes { get; private set; } = 0;

        #endregion

        #region Private-Members

        private const int _EntryBytes = 64;
        private const int _TallyBytes = 512;

        private readonly Dictionary<string, Dictionary<RespCommandSpec, ScriptCommandTally>> _Tallies = new Dictionary<string, Dictionary<RespCommandSpec, ScriptCommandTally>>(StringComparer.Ordinal);
        private readonly List<ScriptMessage> _Messages = new List<ScriptMessage>();
        private readonly List<ScriptDenial> _Denials = new List<ScriptDenial>();
        private readonly List<ScriptRunRecord> _Runs = new List<ScriptRunRecord>();
        private int _Keys = 0;
        private IScriptServerCommands? _Server = null;
        private ScriptDenials? _DenialTarget = null;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Count a command that a script has called.
        /// </summary>
        /// <param name="server">Server that gets the count.</param>
        /// <param name="spec">Command.</param>
        /// <param name="args">Arguments, index 0 being the command name. They are not kept.</param>
        /// <param name="source">Protocol of the script's caller.</param>
        /// <param name="containerId">Container.</param>
        /// <param name="elapsed">How long it took, or null when it was refused before it ran.</param>
        /// <param name="reply">Its reply.</param>
        internal void AddCommand(IScriptServerCommands server, RespCommandSpec spec, IReadOnlyList<byte[]> args, CommandSourceEnum source, string containerId, TimeSpan? elapsed, CommandReply reply)
        {
            _Server = server ?? throw new ArgumentNullException(nameof(server));
            if (!_Tallies.TryGetValue(containerId, out Dictionary<RespCommandSpec, ScriptCommandTally>? container))
            {
                container = new Dictionary<RespCommandSpec, ScriptCommandTally>(ReferenceEqualityComparer.Instance);
                _Tallies.Add(containerId, container);
                HeldBytes += _TallyBytes;
            }
            if (!container.TryGetValue(spec, out ScriptCommandTally? tally))
            {
                tally = new ScriptCommandTally(spec, source, containerId);
                container.Add(spec, tally);
                HeldBytes += _TallyBytes;
            }
            tally.Add(elapsed, reply);

            if (_Keys >= MaxKeys) return;
            byte[]? key = server.SampleKey(spec, args);
            if (key == null) return;
            _Keys++;
            HeldBytes += _EntryBytes + key.Length;
            tally.AddKey(key);
        }

        /// <summary>
        /// Add a message for the log.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="level">Redis level.</param>
        /// <param name="label">SHA-1 of the script, or the name of the function.</param>
        /// <param name="text">Text.</param>
        internal void AddMessage(IScriptServerCommands server, int level, string label, string text)
        {
            _Server = server ?? throw new ArgumentNullException(nameof(server));
            if (_Messages.Count >= MaxMessages) return;
            _Messages.Add(new ScriptMessage(level, label, text));
            HeldBytes += _EntryBytes + (text.Length * 2L);
        }

        /// <summary>
        /// Add a command that the caller's rules refused.
        /// </summary>
        /// <param name="target">Where the caller collects them.</param>
        /// <param name="command">Command name.</param>
        /// <param name="label">SHA-1 of the script, or the name of the function.</param>
        internal void AddDenial(ScriptDenials target, string command, string label)
        {
            _DenialTarget = target ?? throw new ArgumentNullException(nameof(target));
            foreach (ScriptDenial denial in _Denials)
            {
                if (denial.Command != command || denial.Script != label) continue;
                denial.Count++;
                return;
            }
            // The caller keeps no more either.
            if (_Denials.Count < ScriptDenials.Max) _Denials.Add(new ScriptDenial(command, label));
        }

        /// <summary>
        /// Add the run of one script of a transaction.
        /// </summary>
        /// <param name="outcome">Outcome, as in <see cref="ScriptTelemetry"/>.</param>
        /// <param name="elapsed">How long it took.</param>
        /// <param name="commands">Commands that it called.</param>
        internal void AddRun(string outcome, TimeSpan elapsed, int commands)
        {
            _Runs.Add(new ScriptRunRecord(outcome, elapsed, commands));
        }

        /// <summary>
        /// A script has the engine keep something until the commit.
        /// </summary>
        /// <param name="bytes">Size.</param>
        internal void AddHeld(long bytes)
        {
            HeldBytes += bytes;
        }

        /// <summary>
        /// The scripts run again from the start: forget what the attempt before did.
        /// </summary>
        internal void Clear()
        {
            _Tallies.Clear();
            _Messages.Clear();
            _Denials.Clear();
            _Runs.Clear();
            _Keys = 0;
            HeldBytes = 0;
        }

        /// <summary>
        /// No attempt follows: make everything visible.
        /// </summary>
        internal void Show()
        {
            foreach (Dictionary<RespCommandSpec, ScriptCommandTally> container in _Tallies.Values)
            {
                foreach (ScriptCommandTally tally in container.Values) _Server!.Record(tally);
            }
            foreach (ScriptMessage message in _Messages) _Server!.Log(message.Level, message.Label, message.Text);
            foreach (ScriptDenial denial in _Denials) _DenialTarget!.Add(denial.Command, denial.Script, denial.Count);
            foreach (ScriptRunRecord run in _Runs) ScriptTelemetry.RecordRun(run.Outcome, run.Elapsed, TimeSpan.Zero, run.Commands, 1);
            Clear();
        }

        #endregion
    }
}
