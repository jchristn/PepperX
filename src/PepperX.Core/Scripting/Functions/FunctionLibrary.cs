namespace PepperX.Core.Scripting.Functions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Models;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// A library: compiled, or as another node stored it. Immutable, so any number of calls can share it.
    /// </summary>
    internal sealed class FunctionLibrary
    {
        #region Internal-Members

        /// <summary>Library name.</summary>
        internal string Name { get; }

        /// <summary>Source, with its first line.</summary>
        internal byte[] Source { get; }

        /// <summary>The compiled code, or null before the first use. Running it registers the functions.</summary>
        internal CompiledScript? Code { get; } = null;

        /// <summary>Names of the functions, also before they are compiled.</summary>
        internal IReadOnlyCollection<string> FunctionNames { get; }

        /// <summary>Bytes that the library uses in memory once it is compiled, estimated.</summary>
        internal long Size { get; }

        /// <summary>Functions by name, in any letter case. Each runs as a script of its own. Empty before the library is compiled.</summary>
        internal IReadOnlyDictionary<string, ScriptDefinition> Functions => _Functions;

        #endregion

        #region Private-Members

        // The objects that each function needs, without the characters of its texts.
        private const int _FunctionSize = 512;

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
            long size = source.Length + code.Size;
            foreach (FunctionDefinition function in functions)
            {
                _Functions[function.Name] = new ScriptDefinition(this, function, sha);
                size += _FunctionSize + (2L * (function.Name.Length + (function.Description?.Length ?? 0)));
            }
            FunctionNames = _Functions.Keys;
            Size = size;
        }

        /// <summary>
        /// Instantiate from the store. The library is compiled when someone calls one of its functions.
        /// </summary>
        /// <param name="record">Stored library.</param>
        internal FunctionLibrary(FunctionLibraryRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);
            Name = record.Name;
            Source = record.Code;
            FunctionNames = record.Functions.ToArray();
            Size = Math.Max(record.Size, record.Code.Length + ((long)_FunctionSize * record.Functions.Count));
        }

        #endregion
    }
}
