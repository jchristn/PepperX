namespace PepperX.Core.Scripting.Host
{
    using System.Threading.Tasks;

    /// <summary>
    /// A caller waiting for a <see cref="ScriptSlot"/>, guarded by the lock of the <see cref="ScriptAdmission"/>.
    /// </summary>
    internal sealed class ScriptAdmissionWaiter
    {
        #region Internal-Members

        /// <summary>Memory to reserve, in bytes.</summary>
        internal long Bytes { get; }

        /// <summary>When the caller came first. One that gave up its place for a moment keeps its turn.</summary>
        internal long Order { get; }

        /// <summary>Most scripts that the caller's scope may run at once, or 0 for no limit.</summary>
        internal int ScopeLimit { get; }

        /// <summary>Completes when the caller has its slot.</summary>
        internal TaskCompletionSource<bool> Admitted { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="bytes">Memory to reserve, in bytes.</param>
        /// <param name="scopeLimit">Most scripts of the scope, or 0.</param>
        /// <param name="order">When it came first.</param>
        internal ScriptAdmissionWaiter(long bytes, int scopeLimit, long order)
        {
            Bytes = bytes;
            Order = order;
            ScopeLimit = scopeLimit;
        }

        #endregion
    }
}
