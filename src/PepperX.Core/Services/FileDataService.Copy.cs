namespace PepperX.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// Server-side copy and clone (archive/FILE_PROTOCOLS_PLAN.md FP2.7): within a container the destination range names the source
    /// range's pieces, so nothing is copied; across containers a copy moves the bytes and a clone is refused.
    /// </summary>
    public sealed partial class FileDataService
    {
        #region Public-Methods

        /// <summary>
        /// Copy a range of one object to another (or the same) object (NFS <c>COPY</c>, SMB copychunk). Both objects' buffered
        /// writes are committed first, so the copy sees this controller's writes. Within a container the copy is one commit of
        /// piece references; across containers the bytes are copied in commits of at most
        /// <see cref="FilesSettings.MaxRangeIoBytes"/>.
        /// </summary>
        /// <param name="sourceObjectId">Source object ID.</param>
        /// <param name="sourceOffset">First source byte.</param>
        /// <param name="destinationObjectId">Destination object ID.</param>
        /// <param name="destinationOffset">Where the range lands.</param>
        /// <param name="length">Bytes; clipped to the source's end. 0 copies to the source's end (NFS <c>COPY</c> with count 0).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was copied.</returns>
        /// <exception cref="ObjectNotFoundException">An object is missing.</exception>
        public async Task<FileCopyResult> CopyAsync(long sourceObjectId, long sourceOffset, long destinationObjectId, long destinationOffset, long length, CancellationToken token = default)
        {
            ThrowIfDisposed();
            if (sourceOffset < 0) throw new ArgumentOutOfRangeException(nameof(sourceOffset));
            if (destinationOffset < 0) throw new ArgumentOutOfRangeException(nameof(destinationOffset));
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            FileCopyResult? referenced = await CopyByReferenceAsync(sourceObjectId, sourceOffset, destinationObjectId, destinationOffset, length, token).ConfigureAwait(false);
            if (referenced != null) return referenced;

            // Another container: the bytes move.
            long end = length == 0 ? Int64.MaxValue : sourceOffset + length;
            long copied = 0;
            long written = 0;
            FileCommitResult last = await CommitAsync(destinationObjectId, token).ConfigureAwait(false);
            while (sourceOffset + copied < end)
            {
                int chunk = (int)Math.Min(FilesSettings.MaxRangeIoBytes, end - sourceOffset - copied);
                FileReadResult read = await ReadAsync(sourceObjectId, sourceOffset + copied, chunk, token).ConfigureAwait(false);
                if (read.Data.Length == 0) break;
                FileWriteResult wrote = await WriteAsync(destinationObjectId, destinationOffset + copied, read.Data, FileWriteStabilityEnum.FileSync, token).ConfigureAwait(false);
                copied += read.Data.Length;
                written += read.Data.Length;
                last = new FileCommitResult { ObjectId = destinationObjectId, SizeBytes = wrote.SizeBytes, ChangeCounter = wrote.ChangeCounter, VersionId = wrote.VersionId, WriteVerifier = _WriteVerifier };
                if (read.Eof) break;
            }
            return new FileCopyResult { BytesCopied = copied, ByReference = false, DataBytesWritten = written, Destination = last };
        }

        /// <summary>
        /// Clone a range (NFSv4.2 <c>CLONE</c>, SMB <c>FSCTL_DUPLICATE_EXTENTS_TO_FILE</c>): as <see cref="CopyAsync"/> by
        /// reference, and refused when the objects are in different containers (NFS answers <c>NFS4ERR_XDEV</c>).
        /// </summary>
        /// <param name="sourceObjectId">Source object ID.</param>
        /// <param name="sourceOffset">First source byte.</param>
        /// <param name="destinationObjectId">Destination object ID.</param>
        /// <param name="destinationOffset">Where the range lands.</param>
        /// <param name="length">Bytes; 0 clones to the source's end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was cloned.</returns>
        /// <exception cref="PepperXException">The objects are in different containers (400).</exception>
        public async Task<FileCopyResult> CloneAsync(long sourceObjectId, long sourceOffset, long destinationObjectId, long destinationOffset, long length, CancellationToken token = default)
        {
            ThrowIfDisposed();
            if (sourceOffset < 0) throw new ArgumentOutOfRangeException(nameof(sourceOffset));
            if (destinationOffset < 0) throw new ArgumentOutOfRangeException(nameof(destinationOffset));
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            FileCopyResult? referenced = await CopyByReferenceAsync(sourceObjectId, sourceOffset, destinationObjectId, destinationOffset, length, token).ConfigureAwait(false);
            if (referenced == null) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "A clone must stay within one container.");
            return referenced;
        }

        #endregion

        #region Private-Methods

        private async Task<FileCopyResult?> CopyByReferenceAsync(long sourceObjectId, long sourceOffset, long destinationObjectId, long destinationOffset, long length, CancellationToken token)
        {
            await CommitAsync(sourceObjectId, token).ConfigureAwait(false);
            if (destinationObjectId != sourceObjectId) await CommitAsync(destinationObjectId, token).ConfigureAwait(false);
            ContentCommitResult? committed = await _Writes.CopyRangeAsync(sourceObjectId, sourceOffset, destinationObjectId, destinationOffset, length, token).ConfigureAwait(false);
            if (committed == null) return null;
            Interlocked.Add(ref _ExtentBytes, committed.DataBytesWritten);
            FileDirtyObject? dirty;
            if (_Dirty.TryGetValue(destinationObjectId, out dirty)) OnCommitted(dirty, committed);
            return new FileCopyResult
            {
                BytesCopied = committed.BytesCopied,
                ByReference = true,
                DataBytesWritten = committed.DataBytesWritten,
                Destination = new FileCommitResult
                {
                    ObjectId = destinationObjectId,
                    SizeBytes = committed.SizeBytes,
                    ChangeCounter = committed.ChangeCounter,
                    VersionId = committed.VersionId,
                    WriteVerifier = _WriteVerifier,
                    DataBytesWritten = committed.DataBytesWritten
                }
            };
        }

        #endregion
    }
}
