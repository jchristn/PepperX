namespace PepperX.Core.Scripting.Host
{
    using System;
    using PepperX.Core.Scripting.Functions;

    /// <summary>
    /// A script that is ready to run. Immutable, so any number of runs can share it.
    /// </summary>
    internal sealed class ScriptDefinition
    {
        #region Internal-Members

        /// <summary>SHA-1 of the source, in lowercase hexadecimal. For a function, of its library.</summary>
        internal string Sha { get; }

        /// <summary>Name in messages and the log: the SHA-1 of a script, or the name of a function.</summary>
        internal string Label { get; }

        /// <summary>Library that has to run first to get the function, or null for a script.</summary>
        internal FunctionLibrary? Library { get; } = null;

        /// <summary>The function, or null for a script.</summary>
        internal FunctionDefinition? Function { get; } = null;

        /// <summary>The compiled code.</summary>
        internal CompiledScript Code { get; }

        /// <summary>Flags from the first line.</summary>
        internal ScriptFlagsEnum Flags { get; }

        /// <summary>Whether the script has a <c>#!lua</c> line, or is a function. Redis checks their flags once, before they start.</summary>
        internal bool HasShebang { get; }

        /// <summary>
        /// Whether the script can be refused because memory is over the limit. Redis refuses one with a <c>#!</c> line before it starts, whatever it
        /// calls, and any other at its first command that adds data. False only when the source shows that there is none. The flags and a
        /// read-only call also count, see <see cref="ScriptExecutionRequest.WaitsForMemory"/>.
        /// </summary>
        internal bool NeedsMemory { get; init; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="sha">SHA-1 of the source.</param>
        /// <param name="code">Compiled code.</param>
        /// <param name="shebang">First line of the script, or null.</param>
        internal ScriptDefinition(string sha, CompiledScript code, ScriptShebang? shebang)
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            ArgumentNullException.ThrowIfNull(code);
            Sha = sha;
            Label = sha;
            Code = code;
            Flags = shebang?.Flags ?? ScriptFlagsEnum.None;
            HasShebang = shebang != null;
        }

        /// <summary>
        /// Instantiate for a function.
        /// </summary>
        /// <param name="library">Its library.</param>
        /// <param name="function">Function.</param>
        /// <param name="sha">SHA-1 of the library's source.</param>
        internal ScriptDefinition(FunctionLibrary library, FunctionDefinition function, string sha)
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            Library = library ?? throw new ArgumentNullException(nameof(library));
            Function = function ?? throw new ArgumentNullException(nameof(function));
            Sha = sha;
            Label = function.Name;
            Code = library.Code ?? throw new ArgumentException("The library is not compiled.", nameof(library));
            Flags = function.Flags;
            HasShebang = true;
        }

        #endregion
    }
}
