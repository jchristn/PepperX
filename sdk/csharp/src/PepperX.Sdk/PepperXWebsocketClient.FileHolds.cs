namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// The files that NFS and SMB clients have open and the byte ranges they have locked, and their release. The envelope's body is
    /// the REST body, and the results are those of the REST routes.
    /// </summary>
    public sealed partial class PepperXWebsocketClient
    {
        #region Public-Methods-File-Holds

        /// <summary>
        /// List the open files and byte-range locks of NFS and SMB clients, the oldest first
        /// (<c>FileHoldEnumerate</c>).
        /// </summary>
        /// <param name="query">Filters and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter is malformed (400).</exception>
        public async Task<EnumerationResult<FileHold>> EnumerateFileHoldsAsync(FileHoldQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.FileHoldEnumerate, null, null, query ?? new FileHoldQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<FileHold>>(response);
        }

        /// <summary>
        /// Enumerate every open file and lock that matches the query, across pages.
        /// </summary>
        /// <param name="query">Filters and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The open files and locks, the oldest first.</returns>
        public IAsyncEnumerable<FileHold> AllFileHoldsAsync(FileHoldQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<FileHoldQuery, FileHold>(EnumerateFileHoldsAsync, query, token);
        }

        /// <summary>
        /// Release one open file or lock (<see cref="FileHoldReleaseRequest.Id"/>), or everything a client holds
        /// (<see cref="FileHoldReleaseRequest.ClientId"/>) (<c>FileHoldRelease</c>).
        /// Meant for a client that is known to be gone: nothing checks that it is. A client that is still there loses its lock or
        /// open file without being asked, and another client may change the file. An open takes its locks along. The call takes up to
        /// about 10 seconds when another node or a Warden serves the client; what that server has not answered by then is
        /// <see cref="FileHoldReleaseOutcomeEnum.Pending"/>, and the server does it when it can.
        /// </summary>
        /// <param name="request">What to release: exactly one of <see cref="FileHoldReleaseRequest.Id"/> and
        /// <see cref="FileHoldReleaseRequest.ClientId"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome of each open file and lock.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        /// <exception cref="PepperXException">The request names neither or both of the two, or the client ID of 32 zeros (400); or
        /// nothing matches any more (404).</exception>
        public async Task<FileHoldReleaseResult> ReleaseFileHoldsAsync(FileHoldReleaseRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.FileHoldRelease, null, null, request, token).ConfigureAwait(false);
            return Require<FileHoldReleaseResult>(response);
        }

        #endregion
    }
}
