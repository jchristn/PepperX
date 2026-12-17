namespace PepperX.Core.Scripting.Host
{
    using System;

    /// <summary>
    /// A local variable of a script, for <see cref="ScriptSharingAnalyzer"/>.
    /// </summary>
    internal sealed class ScriptLocal
    {
        #region Internal-Members

        /// <summary>Name.</summary>
        internal string Name { get; }

        /// <summary>What the variable holds for as long as it exists.</summary>
        internal ScriptValueEnum Kind { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="kind">What the variable holds.</param>
        internal ScriptLocal(string name, ScriptValueEnum kind)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Kind = kind;
        }

        #endregion
    }
}
