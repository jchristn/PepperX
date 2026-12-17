namespace PepperX.Core.Scripting.Functions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// Collects what a library registers while its code runs. That happens once for <c>FUNCTION LOAD</c>, and again before each
    /// call, because every call starts with fresh local variables.
    /// </summary>
    internal sealed class FunctionLoader
    {
        #region Internal-Members

        /// <summary>Key of the registered Lua functions in the state's registry, where the memory limit counts them.</summary>
        internal const string CallbacksKey = "pepperx.callbacks";

        /// <summary>Library name, for the log.</summary>
        internal string Library { get; }

        /// <summary>The server.</summary>
        internal IScriptServerCommands Server { get; }

        /// <summary>Whether the library may write to the server's log.</summary>
        internal bool AllowLog { get; init; } = true;

        /// <summary>Messages that the library has logged.</summary>
        internal int Messages { get; set; } = 0;

        /// <summary>Functions by name, in any letter case. The last registration of a name counts, as in Redis.</summary>
        internal Dictionary<string, FunctionDefinition> Functions { get; } = new Dictionary<string, FunctionDefinition>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Private-Members

        private const int _DefinitionSize = 256;

        private readonly LuaState _State;
        private readonly LuaTable _Callbacks;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. The state's budget must have started.
        /// </summary>
        /// <param name="state">Lua state that runs the library.</param>
        /// <param name="library">Library name.</param>
        /// <param name="server">Server.</param>
        internal FunctionLoader(LuaState state, string library, IScriptServerCommands server)
        {
            _State = state ?? throw new ArgumentNullException(nameof(state));
            Library = library ?? throw new ArgumentNullException(nameof(library));
            Server = server ?? throw new ArgumentNullException(nameof(server));
            _Callbacks = new LuaTable(0, 0, state.Budget);
            state.Registry[CallbacksKey] = _Callbacks;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add a function.
        /// </summary>
        /// <param name="definition">Function.</param>
        /// <param name="callback">Its code.</param>
        internal void Add(FunctionDefinition definition, LuaValue callback)
        {
            ArgumentNullException.ThrowIfNull(definition);
            _State.Budget.Hold(_DefinitionSize + (2L * (definition.Name.Length + (definition.Description?.Length ?? 0))));
            Functions[definition.Name] = definition;
            _Callbacks[definition.Name.ToLowerInvariant()] = callback;
        }

        /// <summary>
        /// The code of a function.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Its code, or nil when the library did not register it.</returns>
        internal LuaValue Find(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            return _Callbacks[name.ToLowerInvariant()];
        }

        #endregion
    }
}
