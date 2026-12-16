namespace PepperX.Core.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// Prepares the globals of a Lua state for scripts: every library is read-only, and reading or writing an undefined global is an error.
    /// </summary>
    internal static class ScriptSandbox
    {
        #region Internal-Methods

        /// <summary>
        /// Make the globals, every table reachable from them, and the metatable of strings read-only.
        /// Call this after the libraries are open and before the first script runs.
        /// </summary>
        /// <param name="state">Lua state.</param>
        internal static void Seal(LuaState state)
        {
            ArgumentNullException.ThrowIfNull(state);

            LuaTable globals = state.Environment;
            LuaTable metatable = new LuaTable();
            metatable[Metamethods.Index] = new LuaFunction("__index", MissingGlobalAsync);
            globals.Metatable = metatable;

            Stack<LuaTable> pending = new Stack<LuaTable>();
            pending.Push(globals);
            if (state.GlobalState.TryGetMetatable(new LuaValue(""), out LuaTable? strings) && strings != null) pending.Push(strings);

            while (pending.Count > 0)
            {
                LuaTable table = pending.Pop();
                if (table.IsReadOnly) continue;
                table.Freeze();
                if (table.Metatable != null) pending.Push(table.Metatable);
                foreach (KeyValuePair<LuaValue, LuaValue> pair in table)
                {
                    if (pair.Value.TryRead(out LuaTable child)) pending.Push(child);
                }
            }
        }

        /// <summary>
        /// Set the globals <c>KEYS</c> and <c>ARGV</c> for one script. The tables themselves can be changed by the script.
        /// </summary>
        /// <param name="state">Sealed Lua state.</param>
        /// <param name="keys">Value of <c>KEYS</c>.</param>
        /// <param name="arguments">Value of <c>ARGV</c>.</param>
        internal static void SetArguments(LuaState state, LuaTable keys, LuaTable arguments)
        {
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(keys);
            ArgumentNullException.ThrowIfNull(arguments);
            SetArguments(state, (LuaValue)keys, (LuaValue)arguments);
        }

        /// <summary>
        /// Remove <c>KEYS</c> and <c>ARGV</c>, as for a function, which has neither.
        /// </summary>
        /// <param name="state">Sealed Lua state.</param>
        internal static void ClearArguments(LuaState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            SetArguments(state, LuaValue.Nil, LuaValue.Nil);
        }

        #endregion

        #region Private-Methods

        private static void SetArguments(LuaState state, LuaValue keys, LuaValue arguments)
        {
            LuaTable globals = state.Environment;
            globals.Unfreeze();
            globals["KEYS"] = keys;
            globals["ARGV"] = arguments;
            globals.Freeze();
        }

        private static ValueTask<int> MissingGlobalAsync(LuaFunctionExecutionContext context, CancellationToken token)
        {
            LuaValue key = context.HasArgument(1) ? context.Arguments[1] : LuaValue.Nil;
            if (key.Type != LuaValueType.String && key.Type != LuaValueType.Number)
                throw new LuaRuntimeException(context.State, "Second argument to luaProtectedTableError must be a string or number");
            string name = key.ToLuaString(context.State.Platform.NumberFormat);
            throw new LuaRuntimeException(context.State, "Script attempted to access nonexistent global variable '" + name + "'");
        }

        #endregion
    }
}
