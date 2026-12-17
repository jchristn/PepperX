namespace PepperX.Core.Scripting.Functions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// A library that is ready to run. Immutable, so any number of calls can share it.
    /// </summary>
    internal sealed class FunctionLibrary
    {
        #region Internal-Members

        /// <summary>Library name.</summary>
        internal string Name { get; }

        /// <summary>Source, with its first line.</summary>
        internal byte[] Source { get; }

        /// <summary>The compiled code. Running it registers the functions.</summary>
        internal CompiledScript Code { get; }

        /// <summary>Functions by name, in any letter case. Each runs as a script of its own.</summary>
        internal IReadOnlyDictionary<string, ScriptDefinition> Functions => _Functions;

        #endregion

        #region Private-Members

        private readonly Dictionary<string, ScriptDefinition> _Functions = new Dictionary<string, ScriptDefinition>(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Library name.</param>
        /// <param name="source">Source, with its first line.</param>
        /// <param name="code">Compiled code.</param>
        /// <param name="functions">Functions that the code registers.</param>
        internal FunctionLibrary(string name, byte[] source, CompiledScript code, IEnumerable<FunctionDefinition> functions)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            ArgumentNullException.ThrowIfNull(functions);
            Name = name;
            Source = source ?? throw new ArgumentNullException(nameof(source));
            Code = code ?? throw new ArgumentNullException(nameof(code));
            string sha = ScriptHost.Sha(source);
            foreach (FunctionDefinition function in functions) _Functions[function.Name] = new ScriptDefinition(this, function, sha);
        }

        #endregion
    }
}
