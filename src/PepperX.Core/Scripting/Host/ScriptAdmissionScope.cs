namespace PepperX.Core.Scripting.Host
{
    using System.Collections.Generic;

    /// <summary>
    /// The running and waiting scripts of one scope, guarded by the lock of the <see cref="ScriptAdmission"/>.
    /// </summary>
    internal sealed class ScriptAdmissionScope
    {
        #region Internal-Members

        /// <summary>Scripts that have a slot.</summary>
        internal int Running { get; set; } = 0;

        /// <summary>Callers without one, in order of arrival.</summary>
        internal LinkedList<ScriptAdmissionWaiter> Waiting { get; } = new LinkedList<ScriptAdmissionWaiter>();

        #endregion
    }
}
