namespace PepperX.Core.Scripting.Libraries
{
    using System;
    using PepperX.Core.Scripting.Lua;

    /// <summary>
    /// The libraries that Redis adds to Lua: <c>cjson</c>, <c>cmsgpack</c>, <c>struct</c>, and <c>bit</c>.
    /// </summary>
    internal static class RedisLibraries
    {
        #region Internal-Methods

        /// <summary>
        /// Add the libraries to the globals of a state. Call this before <see cref="ScriptSandbox.Seal"/>.
        /// </summary>
        /// <param name="state">Lua state whose globals can still be changed.</param>
        internal static void Open(LuaState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            LuaTable globals = state.Environment;
            globals["cjson"] = CjsonLibrary.Open(state);
            globals["cmsgpack"] = CmsgpackLibrary.Open(state);
            globals["struct"] = StructLibrary.Open(state);
            globals["bit"] = BitLibrary.Open(state);
        }

        /// <summary>
        /// Give the options of the global <c>cjson</c> their defaults. They are the only part of these libraries that a
        /// script can change. Call this between two scripts.
        /// </summary>
        /// <param name="state">Lua state. A state without the libraries is left alone.</param>
        internal static void Reset(LuaState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            CjsonLibrary.Reset(state);
        }

        #endregion
    }
}
