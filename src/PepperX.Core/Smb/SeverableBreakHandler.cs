namespace PepperX.Core.Smb
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;

    /// <summary>
    /// The break handler of an instance behind a <see cref="SeverableCifsStateStore"/>: once the instance is cut off, break
    /// requests for it go unanswered, as they would for a crashed controller.
    /// </summary>
    internal sealed class SeverableBreakHandler : IOpenCifsSharedStateBreakHandler
    {
        #region Private-Members

        private readonly SeverableCifsStateStore _Owner;
        private readonly IOpenCifsSharedStateBreakHandler _Inner;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="owner">The store whose switch applies.</param>
        /// <param name="inner">The instance's handler.</param>
        internal SeverableBreakHandler(SeverableCifsStateStore owner, IOpenCifsSharedStateBreakHandler inner)
        {
            _Owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<OpenCifsSharedBreakResult> HandleBreakAsync(OpenCifsSharedBreakRequest request, CancellationToken cancellationToken)
        {
            _Owner.ThrowIfSevered();
            long objectId = unchecked((long)request.File.FileId);
            Func<long, Task>? returned = _Owner.WritesReturned;
            if (returned == null || (request.BreakCaching & Smb2LeaseState.WriteCaching) == 0 || (_Owner.CachingOf(objectId) & Smb2LeaseState.WriteCaching) == 0)
                return _Inner.HandleBreakAsync(request, cancellationToken);
            return ReturnWritesAsync(returned, objectId, request, cancellationToken);
        }

        #endregion

        #region Private-Methods

        private async Task<OpenCifsSharedBreakResult> ReturnWritesAsync(Func<long, Task> returned, long objectId, OpenCifsSharedBreakRequest request, CancellationToken cancellationToken)
        {
            OpenCifsSharedBreakResult result = await _Inner.HandleBreakAsync(request, cancellationToken).ConfigureAwait(false);
            await returned(objectId).ConfigureAwait(false);
            return result;
        }

        #endregion
    }
}
