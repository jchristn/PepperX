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

        #endregion

        #region Private-Methods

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
