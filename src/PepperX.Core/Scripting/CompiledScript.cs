namespace PepperX.Core.Scripting
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Scripting.Lua.CodeAnalysis;
    using PepperX.Core.Scripting.Lua;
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

        /// <summary>Approximate size of the compiled code in memory, in bytes, with all nested functions and texts.</summary>
        internal long Size { get; }

        /// <summary>Why the script may leave the database that it starts in, or null when it cannot.</summary>
        internal string? ReachReason { get; }

        /// <summary>
        /// Why the script has to run alone in its database, or null when it touches only the keys that its caller declares.
        /// </summary>
        internal string? ExclusiveReason { get; }

        /// <summary>
        /// Whether a script that may share its database uses commands or functions whose time grows with a value.
        /// </summary>
        internal bool ReadsWholeValues { get; init; } = false;

        /// <summary>
        /// Whether it has a loop over <c>ARGV</c>.
        /// </summary>
        internal bool LoopsOverArguments { get; init; } = false;

        /// <summary>Whether it reads single elements of hashes, lists, and sets, or texts.</summary>
        internal bool ReadsElements { get; init; } = false;

        /// <summary>How many writes it can make at most.</summary>
        internal int Writes { get; init; } = 0;

        /// <summary>Whether it builds texts or tables that can be longer than what it reads.</summary>
        internal bool BuildsTexts { get; init; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name in error messages.</param>
        /// <param name="prototype">Compiled code.</param>
        /// <param name="reachReason">Why the script may leave its database, or null when it cannot.</param>
        /// <param name="exclusiveReason">Why the script has to run alone in its database, or null when its keys are enough.</param>
        internal CompiledScript(string name, Prototype prototype, string? reachReason, string? exclusiveReason)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            ArgumentNullException.ThrowIfNull(prototype);
            Name = name;
            Prototype = prototype;
            Size = Measure(prototype, new HashSet<string>(ReferenceEqualityComparer.Instance));
            ReachReason = reachReason;
            ExclusiveReason = reachReason ?? exclusiveReason;
        }

        #endregion

        #region Private-Methods

        // The compiler limits the depth of nesting.
        private static long Measure(Prototype prototype, HashSet<string> texts)
        {
            long size = prototype.Size + Text(prototype.ChunkName, texts);
            foreach (ref readonly LuaValue constant in prototype.Constants)
            {
                if (constant.TryReadString(out string text)) size += Text(text, texts);
            }
            foreach (ref readonly LocalVariable variable in prototype.LocalVariables) size += Text(variable.Name, texts);
            foreach (ref readonly UpValueDesc upValue in prototype.UpValues) size += Text(upValue.Name, texts);
            foreach (Prototype child in prototype.ChildPrototypes) size += Measure(child, texts);
            return size;
        }

        private static long Text(string? text, HashSet<string> texts)
        {
            return text == null || !texts.Add(text) ? 0 : 24 + (text.Length * 2L);
        }

        #endregion
    }
}
