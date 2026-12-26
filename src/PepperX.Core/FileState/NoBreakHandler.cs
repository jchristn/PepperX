namespace PepperX.Core.FileState
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;

    /// <summary>
    /// Break handler of an SMB instance that never holds an oplock or a lease.
    /// </summary>
    internal sealed class NoBreakHandler : IOpenCifsSharedStateBreakHandler
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        internal NoBreakHandler()
        {
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<OpenCifsSharedBreakResult> HandleBreakAsync(OpenCifsSharedBreakRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            return Task.FromResult(new OpenCifsSharedBreakResult(request.TargetOpenId, OpenCifsSharedBreakOutcome.NotNeeded, Smb2LeaseState.None));
        }

        #endregion
    }
}
