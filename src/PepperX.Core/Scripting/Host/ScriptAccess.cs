namespace PepperX.Core.Scripting.Host
{
    using System;
    using PepperX.Core.DataTypes.Engine;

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
        internal string Scope => Context?.Scope ?? String.Empty;

        /// <summary>Rules for the caller's scripts, or null for none.</summary>
        internal ScriptContext? Context { get; } = null;

        /// <summary>Refuses commands of the caller's scripts, or null for none.</summary>
        internal IScriptCommandPolicy? Policy { get; } = null;

        /// <summary>Finds the databases of the caller's scripts, or null for those of the server.</summary>
        internal IDataTypeContainerResolver? Resolver { get; } = null;

        /// <summary>Commands that <see cref="Context"/> refused, or null without one.</summary>
        internal ScriptDenials? Denials { get; } = null;

        #endregion

        #region Private-Members

        private static readonly IScriptCommandPolicy _SingleContainer = new SingleContainerScriptPolicy();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for a caller without rules.
        /// </summary>
        /// <param name="service">Service.</param>
        internal ScriptAccess(ScriptService service)
        {
            Service = service ?? throw new ArgumentNullException(nameof(service));
        }

        /// <summary>
        /// Instantiate for a caller with rules.
        /// </summary>
        /// <param name="service">Service.</param>
        /// <param name="context">Rules.</param>
        /// <param name="resolver">Finds the databases that the rules name, or null when they name none.</param>
        /// <param name="denials">Receives refused commands.</param>
        internal ScriptAccess(ScriptService service, ScriptContext context, IDataTypeContainerResolver? resolver, ScriptDenials denials) : this(service)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
            Policy = context;
            Denials = denials ?? throw new ArgumentNullException(nameof(denials));
            if (context.Databases != null && resolver == null) throw new ArgumentNullException(nameof(resolver));
            Resolver = resolver;
        }

        /// <summary>
        /// Instantiate for a caller whose scripts stay in one container.
        /// </summary>
        /// <param name="service">Service.</param>
        /// <param name="resolver">Finds that container only. It lists no other, so a script never waits for one.</param>
        internal ScriptAccess(ScriptService service, IDataTypeContainerResolver resolver) : this(service)
        {
            Resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
            Policy = _SingleContainer;
        }

        /// <summary>
        /// Instantiate for a caller with rules, whose scripts stay in one container.
        /// </summary>
        /// <param name="service">Service.</param>
        /// <param name="resolver">Finds that container only.</param>
        /// <param name="context">Rules.</param>
        /// <param name="denials">Receives refused commands.</param>
        internal ScriptAccess(ScriptService service, IDataTypeContainerResolver resolver, ScriptContext context, ScriptDenials denials) : this(service, resolver)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
            Denials = denials ?? throw new ArgumentNullException(nameof(denials));
            Policy = new SingleContainerScriptPolicy(context);
        }

        #endregion
    }
}
