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

        /// <summary>Which declaration of the script it is, in order.</summary>
        internal int Declaration { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="kind">What the variable holds.</param>
        /// <param name="declaration">Which declaration it is.</param>
        internal ScriptLocal(string name, ScriptValueEnum kind, int declaration)
        {
            Declaration = declaration;
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Kind = kind;
        }

        #endregion
    }
}
