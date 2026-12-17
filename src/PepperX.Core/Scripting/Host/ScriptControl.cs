namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;

    /// <summary>
    /// Stops a running script from outside, and says what is running. Thread-safe.
    /// </summary>
    internal sealed class ScriptControl
    {
        #region Internal-Members

        /// <summary>Script scope of the caller.</summary>
        internal string Scope { get; }

        /// <summary>The container that the script started in.</summary>
        internal string ContainerId { get; }

        /// <summary>Whether the script may touch every container of its scope.</summary>
        internal bool ReachesOtherDatabases { get; set; } = false;

        /// <summary>The function's name, or null for a script.</summary>
        internal string? FunctionName { get; }

        /// <summary>The caller's command, for <c>FUNCTION STATS</c>.</summary>
        internal IReadOnlyList<byte[]> Command { get; }

        /// <summary>Ends the wait of a script that has not started when the caller leaves, or null. It must not block.</summary>
        internal Action? Abandon { get; set; } = null;

        /// <summary>Whether <see cref="Kill"/> has stopped the script.</summary>
        internal bool IsKilled
        {
            get
            {
                lock (_Sync) return _Killed;
            }
        }

        /// <summary>Whether <see cref="Disconnect"/> has stopped the script.</summary>
        internal bool IsDisconnected
        {
            get
            {
                lock (_Sync) return _Disconnected;
            }
        }

        /// <summary>How long the script waited before it started, or null when it has not.</summary>
        internal TimeSpan? Waited
        {
            get
            {
                lock (_Sync) return _Started == 0 ? null : Stopwatch.GetElapsedTime(_Created, _Started);
            }
        }

        /// <summary>How long the script has run. Zero while it waits for its container.</summary>
        internal TimeSpan Elapsed
        {
            get
            {
                lock (_Sync) return _Started == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(_Started);
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private readonly bool _CanUndo;
        private readonly long _Created;
        private Action? _Stop = null;
        private long _Started = 0;
        private bool _Wrote = false;
        private bool _Killed = false;
        private bool _Disconnected = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="scope">Script scope.</param>
        /// <param name="containerId">Container.</param>
        /// <param name="functionName">Function name, or null for a script.</param>
        /// <param name="command">The caller's command.</param>
        /// <param name="canUndo">Whether the engine can undo what the script has written.</param>
        /// <param name="created">When the call began (<see cref="Stopwatch.GetTimestamp"/>).</param>
        internal ScriptControl(string scope, string containerId, string? functionName, IReadOnlyList<byte[]> command, bool canUndo, long created)
        {
            Scope = scope ?? throw new ArgumentNullException(nameof(scope));
            ContainerId = containerId ?? throw new ArgumentNullException(nameof(containerId));
            Command = command ?? throw new ArgumentNullException(nameof(command));
            FunctionName = functionName;
            _CanUndo = canUndo;
            _Created = created;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The script starts. In Durable mode it may start again after a conflict.
        /// </summary>
        /// <param name="stop">Stops this run. It may be called from any thread.</param>
        internal void Start(Action stop)
        {
            ArgumentNullException.ThrowIfNull(stop);
            bool killed;
            lock (_Sync)
            {
                if (_Started == 0) _Started = Stopwatch.GetTimestamp();
                _Stop = stop;
                _Wrote = false;
                killed = _Killed;
            }
            if (killed) stop();
        }

        /// <summary>
        /// The script has ended. <see cref="Kill"/> does nothing from now on.
        /// </summary>
        internal void End()
        {
            lock (_Sync) _Stop = null;
        }

        /// <summary>
        /// The script was stopped before its first write, and is to wait and run again. Until it starts, it is as if it never had.
        /// </summary>
        /// <returns>False when it was killed or its caller has left, so it has ended.</returns>
        internal bool Restart()
        {
            lock (_Sync)
            {
                _Stop = null;
                if (_Killed) return false;
                _Started = 0;
                return true;
            }
        }

        /// <summary>
        /// The script is about to write. After this answers true, a script whose writes cannot be undone cannot be killed.
        /// </summary>
        /// <returns>False when the script was killed first, so it must not write.</returns>
        internal bool TryWrite()
        {
            lock (_Sync)
            {
                if (_Killed) return false;
                _Wrote = true;
                return true;
            }
        }

        /// <summary>
        /// Stop the script, if it runs and its writes can be undone.
        /// </summary>
        /// <returns>What happened.</returns>
        internal ScriptKillResultEnum Kill()
        {
            lock (_Sync)
            {
                if (_Killed) return ScriptKillResultEnum.Killed;
                if (_Stop == null) return ScriptKillResultEnum.None;
                if (_Wrote && !_CanUndo) return ScriptKillResultEnum.Unkillable;
                _Killed = true;
                _Stop();
                return ScriptKillResultEnum.Killed;
            }
        }

        /// <summary>
        /// The caller is gone. Stops the script as <see cref="Kill"/> does, also one that has not started yet.
        /// </summary>
        internal void Disconnect()
        {
            lock (_Sync)
            {
                if (_Killed || (_Wrote && !_CanUndo) || (_Started != 0 && _Stop == null)) return;
                _Killed = true;
                _Disconnected = true;
                if (_Started == 0) Abandon?.Invoke();
                _Stop?.Invoke();
            }
        }

        #endregion
    }
}
