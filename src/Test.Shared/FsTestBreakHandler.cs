namespace Test.Shared
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;

    /// <summary>
    /// An OpenCIFS break handler for FsLockSuite that acknowledges every break, keeping read caching, and records what it
    /// received.
    /// </summary>
    public sealed class FsTestBreakHandler : IOpenCifsSharedStateBreakHandler
    {
        #region Public-Members

        /// <summary>
        /// The instance this handler serves.
        /// </summary>
        public string InstanceId { get; }

        /// <summary>
        /// Break requests received, in order. A copy.
        /// </summary>
        public List<OpenCifsSharedBreakRequest> Received
        {
            get
            {
                lock (_Lock)
                {
                    return new List<OpenCifsSharedBreakRequest>(_Received);
                }
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly List<OpenCifsSharedBreakRequest> _Received = new List<OpenCifsSharedBreakRequest>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="instanceId">Instance served.</param>
        public FsTestBreakHandler(string instanceId)
        {
            InstanceId = instanceId;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<OpenCifsSharedBreakResult> HandleBreakAsync(OpenCifsSharedBreakRequest request, CancellationToken cancellationToken)
        {
            lock (_Lock)
            {
                _Received.Add(request);
            }
            return Task.FromResult(new OpenCifsSharedBreakResult(request.TargetOpenId, OpenCifsSharedBreakOutcome.Acknowledged, Smb2LeaseState.ReadCaching));
        }

        #endregion
    }
}
