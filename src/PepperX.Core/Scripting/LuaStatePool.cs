namespace PepperX.Core.Scripting
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Scripting.Libraries;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.CodeAnalysis.Compilation;
    using PepperX.Core.Scripting.Lua.Platforms;
    using PepperX.Core.Scripting.Lua.Runtime;
    using PepperX.Core.Scripting.Lua.Standard;

    /// <summary>
    /// Reusable Lua states. Creating a state opens every library, which costs much more than a short script.
    /// A script can change only its own values, because the globals are read-only, so a state is safe to reuse after
    /// <see cref="Return"/> has cleared its stack, <c>KEYS</c>, <c>ARGV</c>, and random numbers.
    /// </summary>
    internal sealed class LuaStatePool
    {
        #region Internal-Members

        /// <summary>States waiting for a script.</summary>
        internal int Idle => Volatile.Read(ref _Idle);

        #endregion

        #region Private-Members

        private static readonly LuaPlatform _Platform = LuaPlatform.DefaultByteStrings with { NumberFormat = LuaNumberFormat.Lua };

        private readonly ConcurrentBag<LuaState> _States = new ConcurrentBag<LuaState>();
        private readonly Action<LuaState>? _OpenHostLibraries;
        private readonly int _MaxIdle;
        private int _Idle = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="maxIdle">Most states to keep while no script needs them.</param>
        /// <param name="openHostLibraries">Adds further globals to a new state, before its globals become read-only.</param>
        internal LuaStatePool(int maxIdle, Action<LuaState>? openHostLibraries = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maxIdle);
            _MaxIdle = maxIdle;
            _OpenHostLibraries = openHostLibraries;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Compile a script. The limits cover the compilation.
        /// </summary>
        /// <param name="source">Source bytes.</param>
        /// <param name="name">Name in error messages.</param>
        /// <param name="memoryLimit">Memory limit in bytes.</param>
        /// <param name="timeLimit">Time limit.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="pool">Memory of all scripts, see <see cref="LuaBudget.Start"/>, or null.</param>
        /// <param name="exclusiveReason">Why the script has to run alone in its database, or null to find out from the source.</param>
        /// <param name="commands">Gets the names of the script's commands, see <see cref="ScriptReachAnalyzer.Analyze"/>, or null.</param>
        /// <returns>Compiled script.</returns>
        /// <exception cref="LuaCompileException">The source is not valid Lua.</exception>
        /// <exception cref="LuaAbortException">The compilation reached a limit.</exception>
        internal CompiledScript Compile(ReadOnlySpan<byte> source, string name, long memoryLimit, TimeSpan timeLimit, CancellationToken token = default, LuaMemoryPool? pool = null, string? exclusiveReason = null, ICollection<string>? commands = null)
        {
            LuaState state = Rent();
            bool reusable = false;
            try
            {
                state.Budget.Start(memoryLimit, timeLimit, token, pool);
                string text = Encoding.Latin1.GetString(source);
                Prototype prototype = state.LoadCore(text.AsSpan(), "@" + name).Proto;
                List<Token> tokens = ScriptReachAnalyzer.Scan(state, text);
                ScriptSharing sharing = exclusiveReason != null ? new ScriptSharing { ExclusiveReason = exclusiveReason } : ScriptSharingAnalyzer.Analyze(state, tokens);
                CompiledScript script = new CompiledScript(name, prototype, ScriptReachAnalyzer.Analyze(state, tokens, commands), sharing.ExclusiveReason)
                {
                    ReadsWholeValues = sharing.ReadsWholeValues,
                    LoopsOverArguments = sharing.LoopsOverArguments,
                    ReadsElements = sharing.ReadsElements,
                    Writes = sharing.Writes,
                    BuildsTexts = sharing.BuildsTexts
                };
                reusable = true;
                return script;
            }
            catch (LuaCompileException)
            {
                reusable = true;
                throw;
            }
            finally
            {
                state.Budget.End();
                if (reusable) Return(state);
            }
        }

        /// <summary>
        /// Take a state. Give it back with <see cref="Return"/>, or drop it if a limit, a kill, or an unexpected error stopped the script.
        /// </summary>
        /// <returns>Lua state with read-only globals.</returns>
        internal LuaState Rent()
        {
            if (_States.TryTake(out LuaState? pooled))
            {
                Interlocked.Decrement(ref _Idle);
                return pooled;
            }

            LuaState state = LuaState.Create(_Platform);
            state.OpenStandardLibraries();
            _OpenHostLibraries?.Invoke(state);
            ScriptSandbox.Seal(state);
            state.GlobalState.Random.Seed(RandomNumberGenerator.GetInt32(Int32.MaxValue));
            return state;
        }

        /// <summary>
        /// Give a state back after a script has ended normally or with an ordinary error.
        /// </summary>
        /// <param name="state">State from <see cref="Rent"/>.</param>
        internal void Return(LuaState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            if (state.Budget.Reason != LuaAbortReason.None || !state.TryReset()) return;
            ScriptSandbox.ClearArguments(state);
            RedisLibraries.Reset(state);
            state.GlobalState.Random.Seed(RandomNumberGenerator.GetInt32(Int32.MaxValue));
            if (Interlocked.Increment(ref _Idle) > _MaxIdle)
            {
                Interlocked.Decrement(ref _Idle);
                return;
            }
            _States.Add(state);
        }

        #endregion
    }
}
