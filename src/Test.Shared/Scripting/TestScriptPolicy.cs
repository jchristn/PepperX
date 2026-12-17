namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Resp;
    using PepperX.Core.Scripting.Host;

    /// <summary>
    /// Allows listed commands in listed containers.
    /// </summary>
    internal sealed class TestScriptPolicy : IScriptCommandPolicy
    {
        #region Internal-Members

        /// <summary>How long each check takes.</summary>
        internal TimeSpan Delay { get; set; } = TimeSpan.Zero;

        #endregion

        #region Private-Members

        private readonly Dictionary<string, HashSet<string>> _Allowed = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="commands">Commands allowed in it.</param>
        internal TestScriptPolicy(string containerId, params string[] commands)
        {
            Allow(containerId, commands);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public bool Allows(RespCommandSpec spec, IReadOnlyList<byte[]> args, DataTypeContainer container)
        {
            long start = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(start) < Delay) Thread.SpinWait(20);
            return _Allowed.TryGetValue(container.Id, out HashSet<string>? commands) && commands.Contains(spec.Name);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Allow commands in a container.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="commands">Commands.</param>
        internal void Allow(string containerId, params string[] commands)
        {
            _Allowed[containerId] = new HashSet<string>(commands, StringComparer.Ordinal);
        }

        #endregion
    }
}
