namespace PepperX.Core.Scripting.Functions
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// One function of a library. Immutable.
    /// </summary>
    internal sealed class FunctionDefinition
    {
        #region Internal-Members

        /// <summary>Name as the library registered it. Callers may use any letter case.</summary>
        internal string Name { get; }

        /// <summary>Description, or null. One character is one byte.</summary>
        internal string? Description { get; }

        /// <summary>Flags.</summary>
        internal ScriptFlagsEnum Flags { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="description">Description, or null.</param>
        /// <param name="flags">Flags.</param>
        internal FunctionDefinition(string name, string? description, ScriptFlagsEnum flags)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            Name = name;
            Description = description;
            Flags = flags;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The Redis names of a function's flags.
        /// </summary>
        /// <param name="flags">Flags.</param>
        /// <returns>Names.</returns>
        internal static List<string> FlagNames(ScriptFlagsEnum flags)
        {
            List<string> names = new List<string>();
            if ((flags & ScriptFlagsEnum.NoWrites) != 0) names.Add("no-writes");
            if ((flags & ScriptFlagsEnum.AllowOom) != 0) names.Add("allow-oom");
            if ((flags & ScriptFlagsEnum.AllowStale) != 0) names.Add("allow-stale");
            if ((flags & ScriptFlagsEnum.NoCluster) != 0) names.Add("no-cluster");
            if ((flags & ScriptFlagsEnum.AllowCrossSlotKeys) != 0) names.Add("allow-cross-slot-keys");
            return names;
        }

        #endregion
    }
}
