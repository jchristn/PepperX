namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Scripting.Functions;

    /// <summary>
    /// The scripts that the commands of one transaction load. The transaction runs its scripts before <c>SCRIPT LOAD</c> stores
    /// anything, so later commands find them here.
    /// </summary>
    internal sealed class ScriptBatch : IDisposable
    {
        #region Internal-Members

        /// <summary>Whether an earlier command flushes the scripts, so only those of this batch exist.</summary>
        internal bool IsFlushed { get; private set; } = false;

        /// <summary>Function libraries with the changes of earlier commands, or null before the first use.</summary>
        internal FunctionCatalog? Functions { get; set; } = null;

        /// <summary>Whether <c>SCRIPT KILL</c> has stopped one of the scripts, so that no other starts.</summary>
        internal bool IsKilled { get; set; } = false;

        /// <summary>The transaction where it can be undone (Durable mode) while it runs, or null.</summary>
        internal ScriptBatchRun? Run { get; set; } = null;

        /// <summary>The script of the transaction whose code runs now, or null. Read from any thread.</summary>
        internal ScriptControl? Running
        {
            get
            {
                return Volatile.Read(ref _Running);
            }
            set
            {
                Volatile.Write(ref _Running, value);
            }
        }

        #endregion

        #region Private-Members

        private readonly ScriptAdmission _Admission;
        private readonly Dictionary<string, ScriptDefinition> _Scripts = new Dictionary<string, ScriptDefinition>(StringComparer.Ordinal);
        private readonly HashSet<CompiledScript> _Counted = new HashSet<CompiledScript>();
        private long _Bytes = 0;
        private long _Started = 0;
        private ScriptControl? _Running = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="admission">Has the memory for the compiled scripts.</param>
        internal ScriptBatch(ScriptAdmission admission)
        {
            _Admission = admission ?? throw new ArgumentNullException(nameof(admission));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The transaction is over. Gives the memory back.
        /// </summary>
        public void Dispose()
        {
            if (_Bytes > 0) _Admission.Release(_Bytes);
            _Bytes = 0;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Count a compiled script, which the transaction keeps until its end.
        /// </summary>
        /// <param name="code">Script.</param>
        /// <exception cref="ScriptBusyException">Scripts use all the memory they may have.</exception>
        internal void Count(CompiledScript code)
        {
            ArgumentNullException.ThrowIfNull(code);
            if (!_Counted.Add(code)) return;
            if (!_Admission.Memory.TryReserve(code.Size)) throw new ScriptBusyException();
            _Bytes += code.Size;
        }

        /// <summary>
        /// What is left of the time that the scripts of the transaction may take together. It starts with the first call and does not
        /// stop between scripts, because the transaction keeps its locks. In Durable mode the first call comes before the locks, and
        /// the time goes on when the transaction runs again.
        /// </summary>
        /// <param name="limit">Limit, or <see cref="TimeSpan.MaxValue"/> for none.</param>
        /// <returns>Time left, at least zero.</returns>
        internal TimeSpan Remaining(TimeSpan limit)
        {
            if (_Started == 0) _Started = Stopwatch.GetTimestamp();
            if (limit == TimeSpan.MaxValue) return limit;
            TimeSpan left = limit - Stopwatch.GetElapsedTime(_Started);
            return left < TimeSpan.Zero ? TimeSpan.Zero : left;
        }

        /// <summary>
        /// Add a script.
        /// </summary>
        /// <param name="script">Script.</param>
        internal void Add(ScriptDefinition script)
        {
            ArgumentNullException.ThrowIfNull(script);
            _Scripts[script.Sha] = script;
        }

        /// <summary>
        /// Find a script.
        /// </summary>
        /// <param name="sha">SHA-1, in lowercase hexadecimal.</param>
        /// <returns>The script, or null.</returns>
        internal ScriptDefinition? Find(string sha)
        {
            return _Scripts.GetValueOrDefault(sha);
        }

        /// <summary>
        /// Forget every script, for a <c>SCRIPT FLUSH</c> in the batch.
        /// </summary>
        internal void Flush()
        {
            _Scripts.Clear();
            IsFlushed = true;
        }

        #endregion
    }
}
