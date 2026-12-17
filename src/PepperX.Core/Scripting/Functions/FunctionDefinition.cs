namespace PepperX.Core.Scripting.Functions
{
    using System;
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
    }
}
