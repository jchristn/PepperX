namespace PepperX.Core.Scripting.Host
{
    using System;

    /// <summary>
    /// A script that is ready to run. Immutable, so any number of runs can share it.
    /// </summary>
    internal sealed class ScriptDefinition
    {
        #region Internal-Members

        /// <summary>SHA-1 of the source, in lowercase hexadecimal.</summary>
        internal string Sha { get; }

        /// <summary>The compiled code.</summary>
        internal CompiledScript Code { get; }

        /// <summary>Flags from the first line.</summary>
        internal ScriptFlagsEnum Flags { get; }

        /// <summary>Whether the script has a <c>#!lua</c> line. Redis checks such a script once, before it starts.</summary>
        internal bool HasShebang { get; }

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
            Code = code;
            Flags = shebang?.Flags ?? ScriptFlagsEnum.None;
            HasShebang = shebang != null;
        }

        #endregion
    }
}
