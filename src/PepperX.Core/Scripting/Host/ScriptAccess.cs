namespace PepperX.Core.Scripting.Host
{
    using System;

    /// <summary>
    /// What a caller may do with scripts. A context without one cannot run any.
    /// </summary>
    internal sealed class ScriptAccess
    {
        #region Internal-Members

        /// <summary>Runs the scripts.</summary>
        internal ScriptService Service { get; }

        /// <summary>
        /// The set of scripts that the caller sees: empty for the server's own, or a name that PepperX.Warden gives each tenant.
        /// </summary>
        internal string Scope { get; }

        /// <summary>Rules for the commands of the caller's scripts, or null for none.</summary>
        internal IScriptCommandPolicy? Policy { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="service">Service.</param>
        /// <param name="scope">Script scope.</param>
        /// <param name="policy">Rules, or null.</param>
        internal ScriptAccess(ScriptService service, string scope, IScriptCommandPolicy? policy)
        {
            Service = service ?? throw new ArgumentNullException(nameof(service));
            Scope = scope ?? throw new ArgumentNullException(nameof(scope));
            Policy = policy;
        }

        #endregion
    }
}
