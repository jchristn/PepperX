namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Resp;

    /// <summary>
    /// Keeps a script in the container of its request, as the command interface keeps every other command. <c>COPY ... DB</c>
    /// depends on its arguments, so the container resolver refuses it.
    /// </summary>
    internal sealed class SingleContainerScriptPolicy : IScriptCommandPolicy
    {
        #region Private-Members

        private readonly IScriptCommandPolicy? _Rules;
        private static readonly HashSet<string> _ReachesOtherContainers = new HashSet<string>(StringComparer.Ordinal) { "select", "move", "flushall" };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="rules">Rules that also apply, or null for none.</param>
        internal SingleContainerScriptPolicy(IScriptCommandPolicy? rules = null)
        {
            _Rules = rules;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public bool Allows(RespCommandSpec spec, IReadOnlyList<byte[]> args, DataTypeContainer container)
        {
            ArgumentNullException.ThrowIfNull(spec);
            return !_ReachesOtherContainers.Contains(spec.Name) && (_Rules == null || _Rules.Allows(spec, args, container));
        }

        #endregion
    }
}
