namespace PepperX.Core.Smb
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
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
            return _Inner.HandleBreakAsync(request, cancellationToken);
        }

        #endregion
    }
}
