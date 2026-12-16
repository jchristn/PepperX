namespace PepperX.Core.Scripting
{
    using System;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// A compiled script. It is immutable and holds no state of a run, so any number of runs can share it at the same time.
    /// </summary>
    internal sealed class CompiledScript
    {
        #region Internal-Members

        /// <summary>Name in error messages, such as <c>user_script</c>.</summary>
        internal string Name { get; }

        /// <summary>The compiled code.</summary>
        internal Prototype Prototype { get; }

        /// <summary>Approximate size of the compiled code in memory, in bytes.</summary>
        internal long Size { get; }

        /// <summary>Why the script may leave the database that it starts in, or null when it cannot.</summary>
        internal string? ReachReason { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name in error messages.</param>
        /// <param name="prototype">Compiled code.</param>
        /// <param name="reachReason">Why the script may leave its database, or null when it cannot.</param>
        internal CompiledScript(string name, Prototype prototype, string? reachReason)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            ArgumentNullException.ThrowIfNull(prototype);
            Name = name;
            Prototype = prototype;
            Size = prototype.Size;
            ReachReason = reachReason;
        }

        #endregion
    }
}
