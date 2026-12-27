namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;

    /// <summary>
    /// A change being made to objects that clients may cache (archive/FILE_PROTOCOLS_PLAN.md FP13). What clients held was taken back when it
    /// began, so what they had written themselves is under the change. Disposing it, after the change has committed and before it is
    /// answered, takes back what was granted meanwhile.
    /// </summary>
    public sealed class CachingChange : IAsyncDisposable
    {
        #region Internal-Members

        internal string ContainerId { get; }

        // Null for the commit of written data and for a change over an object protocol.
        internal FileStateProtocolEnum? Origin { get; }

        internal bool IsCommit { get; }

        internal FileStateProtocolEnum? WrittenBy { get; }

        internal bool IsBuffered { get; }

        internal HashSet<string> Keys { get; } = new HashSet<string>(StringComparer.Ordinal);

        internal HashSet<long> ObjectIds { get; } = new HashSet<long>();

        // Folders that everything in changes its path with.
        internal List<string> Folders { get; } = new List<string>();

        internal bool WholeContainer { get; set; } = false;

        // See CachingRecall.IsGone.
        internal bool IsGone { get; init; } = false;

        #endregion

        #region Private-Members

        private readonly CachingGrantService _Service;
        private int _Ended = 0;

        #endregion

        #region Constructors-and-Factories

        internal CachingChange(CachingGrantService service, string containerId, FileStateProtocolEnum? origin, bool isCommit = false, FileStateProtocolEnum? writtenBy = null, bool isBuffered = false)
        {
            _Service = service;
            ContainerId = containerId;
            Origin = origin;
            IsCommit = isCommit;
            WrittenBy = writtenBy;
            IsBuffered = isBuffered;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// End the change.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            // The change is made, whether or not its client still waits for the answer.
            if (Interlocked.Exchange(ref _Ended, 1) == 0) await _Service.RecallAsync(this, CancellationToken.None).ConfigureAwait(false);
        }

        #endregion
    }
}
