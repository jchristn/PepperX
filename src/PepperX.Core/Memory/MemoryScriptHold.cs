namespace PepperX.Core.Memory
{
    using System;
    using System.Diagnostics;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Scripting;

    /// <summary>
    /// The script that holds the write side of a <see cref="MemoryContainerGate"/>, and for how long. Thread-safe.
    /// </summary>
    public sealed class MemoryScriptHold
    {
        #region Public-Members

        /// <summary>
        /// The running script, or the script that holds this gate while it waits for others. Null for a transaction with scripts.
        /// </summary>
        public IScriptSession? Session { get; }

        /// <summary>
        /// Whether the script is a function of a library.
        /// </summary>
        public bool IsFunction { get; }

        /// <summary>
        /// How long the script has held the gate.
        /// </summary>
        public TimeSpan Elapsed
        {
            get
            {
                return Stopwatch.GetElapsedTime(_Started);
            }
        }

        #endregion

        #region Private-Members

        private readonly long _Started = Stopwatch.GetTimestamp();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate, starting the time held.
        /// </summary>
        /// <param name="session">Script session, or null for a transaction with scripts.</param>
        public MemoryScriptHold(IScriptSession? session)
        {
            Session = session;
            IsFunction = session is MemoryScriptSession running && running.IsFunction;
        }

        #endregion
    }
}
