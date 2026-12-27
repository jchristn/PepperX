namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;

    /// <summary>
    /// Truncate, extend, holes, and the NFSv4.2 space operations (archive/FILE_PROTOCOLS_PLAN.md FP2.4) over pieces: a smaller size drops
    /// the pieces past it and trims the last one, a larger size adds a hole, <c>DEALLOCATE</c> punches a hole, <c>ALLOCATE</c>
    /// grows the size, and <c>SEEK</c> finds data and holes in the piece list and this controller's buffered writes.
    /// </summary>
    public sealed partial class FileDataService
    {
        #region Public-Methods

        /// <summary>
        /// Set the object's size (NFS <c>SETATTR</c> size, SMB end of file). A smaller size drops the bytes past it, buffered
        /// ones included; a larger size adds a hole that reads as zeros. Committed with the object's buffered writes, as one
        /// commit.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="size">New size, zero or greater.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="modifiedUtc">Modification time the commit gives the object, or null for the time of the commit.</param>
        /// <returns>The committed state.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        public Task<FileCommitResult> SetSizeAsync(long objectId, long size, CancellationToken token = default, DateTime? modifiedUtc = null)
        {
            if (size < 0) throw new ArgumentOutOfRangeException(nameof(size));
            return CommitWithBufferAsync(objectId, (dirty, change, committedSize) =>
            {
                AddBuffered(dirty.Ranges.TruncateTo(size));
                change.NewSize = size;
                dirty.ModifiedUtc = modifiedUtc;
                return true;
            }, token);
        }

        /// <summary>
        /// Punch a hole (NFSv4.2 <c>DEALLOCATE</c>, SMB <c>FSCTL_SET_ZERO_DATA</c>): the range reads as zeros and holds no
        /// piece. The size does not change; the part of the range past the end is ignored.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">First byte.</param>
        /// <param name="length">Bytes, 1 or more.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The committed state.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        public Task<FileCommitResult> DeallocateAsync(long objectId, long offset, long length, CancellationToken token = default)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));
            long end = offset > Int64.MaxValue - length ? Int64.MaxValue : offset + length;
            return CommitWithBufferAsync(objectId, (dirty, change, committedSize) =>
            {
                AddBuffered(dirty.Ranges.Clear(offset, end));
                long size = Math.Max(committedSize, dirty.Ranges.End);
                if (offset >= size) return dirty.Ranges.Count > 0;
                change.Holes.Add(new long[] { offset, Math.Min(end, size) });
                return true;
            }, token);
        }

        /// <summary>
        /// Make sure a range is part of the object (NFSv4.2 <c>ALLOCATE</c>): the size grows to the range's end when it is
        /// smaller, and the new range is a hole. Bytes already there are untouched. PepperX does not reserve storage ahead of
        /// writes, so a later write can still fail for lack of space.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">First byte.</param>
        /// <param name="length">Bytes, 1 or more.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The committed state.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        public Task<FileCommitResult> AllocateAsync(long objectId, long offset, long length, CancellationToken token = default)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));
            long end = offset + length;
            return CommitWithBufferAsync(objectId, (dirty, change, committedSize) =>
            {
                if (end <= Math.Max(committedSize, dirty.Ranges.End)) return dirty.Ranges.Count > 0;
                change.NewSizeAtLeast = end;
                return true;
            }, token);
        }

        /// <summary>
        /// Find the next data or hole at or after an offset (NFSv4.2 <c>SEEK</c>), counting this controller's buffered writes
        /// as data. The end of the object is a hole.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">Offset to start from.</param>
        /// <param name="target">Data or a hole.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was found.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        public async Task<FileSeekResult> SeekAsync(long objectId, long offset, FileSeekTargetEnum target, CancellationToken token = default)
        {
            ThrowIfDisposed();
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            Extent current = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
            List<long[]> data = await DataRangesAsync(current, token).ConfigureAwait(false);
            long size = current.SizeBytes;
            FileDirtyObject? dirty;
            if (_Dirty.TryGetValue(objectId, out dirty))
            {
                await dirty.Gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (!dirty.Removed && dirty.Ranges.Count > 0)
                    {
                        foreach (RangeSpan span in dirty.Ranges.ToSpans()) data.Add(new long[] { span.Offset, span.End });
                        size = Math.Max(size, dirty.Ranges.End);
                    }
                }
                finally
                {
                    dirty.Gate.Release();
                }
            }
            List<long[]> merged = Merge(data, size);
            FileSeekResult result = new FileSeekResult { SizeBytes = size, Offset = size };
            if (offset >= size)
            {
                result.Eof = true;
                return result;
            }

            if (target == FileSeekTargetEnum.Data)
            {
                foreach (long[] range in merged)
                {
                    if (range[1] <= offset) continue;
                    result.Found = true;
                    result.Offset = Math.Max(offset, range[0]);
                    return result;
                }
                result.Eof = true;
                return result;
            }

            long at = offset;
            foreach (long[] range in merged)
            {
                if (range[1] <= at) continue;
                if (range[0] > at) break;
                at = range[1];
            }
            result.Found = true;
            result.Offset = Math.Min(at, size);
            result.Eof = result.Offset >= size;
            return result;
        }

        #endregion

        #region Private-Methods

        // Commit a change built under the object's gate together with its buffered writes. The builder edits the dirty ranges
        // and the change and returns false when there is nothing to commit.
        private async Task<FileCommitResult> CommitWithBufferAsync(long objectId, Func<FileDirtyObject, RangeChange, long, bool> build, CancellationToken token)
        {
            ThrowIfDisposed();
            await RecallHereAsync(objectId, CachingConflictEnum.Write, token).ConfigureAwait(false);
            FileCommitResult result = await CommitChangeAsync(objectId, build, token).ConfigureAwait(false);
            // A client may have begun to cache the file meanwhile; the commit spares those of this node.
            await RecallHereAsync(objectId, CachingConflictEnum.Write, CancellationToken.None).ConfigureAwait(false);
            return result;
        }

        private async Task<FileCommitResult> CommitChangeAsync(long objectId, Func<FileDirtyObject, RangeChange, long, bool> build, CancellationToken token)
        {
            while (true)
            {
                FileDirtyObject dirty = _Dirty.GetOrAdd(objectId, id => new FileDirtyObject(id));
                await dirty.Gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (dirty.Removed) continue;
                    Extent current = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
                    RangeChange change = new RangeChange();
                    long bytesBefore = dirty.Ranges.Bytes;
                    dirty.NoteWriter(CachingGrantService.Origin());
                    if (!build(dirty, change, current.SizeBytes))
                    {
                        Forget(dirty);
                        return new FileCommitResult { ObjectId = objectId, SizeBytes = current.SizeBytes, ChangeCounter = current.Version, VersionId = current.VersionId, WriteVerifier = _WriteVerifier };
                    }
                    long bytes = dirty.Ranges.Bytes;
                    change.Spans.AddRange(dirty.Ranges.ToSpans());
                    ContentCommitResult committed = await CommitBufferedAsync(dirty, change, bytes, token).ConfigureAwait(false);
                    _Commits.Note(objectId);
                    Interlocked.Add(ref _BufferedBytes, -bytes);
                    if (bytes > 0)
                    {
                        Interlocked.Increment(ref _Flushes);
                        Interlocked.Add(ref _FlushedBytes, bytes);
                        Telemetry.FileDataTelemetry.RecordFlush("commit", bytes);
                    }
                    Telemetry.FileDataTelemetry.RecordPieces(committed.PieceCount);
                    Interlocked.Add(ref _ExtentBytes, committed.DataBytesWritten);
                    dirty.Ranges.Reset();
                    dirty.OldestDirtyTimestamp = 0;
                    dirty.ModifiedUtc = null;
                    Remember(dirty, committed.SizeBytes, committed.ChangeCounter, committed.VersionId);
                    OnCommitted(dirty, committed);
                    Forget(dirty);
                    return new FileCommitResult
                    {
                        ObjectId = objectId,
                        SizeBytes = committed.SizeBytes,
                        ChangeCounter = committed.ChangeCounter,
                        VersionId = committed.VersionId,
                        WriteVerifier = _WriteVerifier,
                        BytesFlushed = bytes,
                        DataBytesWritten = committed.DataBytesWritten
                    };
                }
                finally
                {
                    dirty.Gate.Release();
                }
            }
        }

        // The ranges of committed content that hold data, unmerged.
        private async Task<List<long[]>> DataRangesAsync(Extent current, CancellationToken token)
        {
            List<long[]> ranges = new List<long[]>();
            if (current.SizeBytes == 0) return ranges;
            switch (current.ContentForm)
            {
                case ContentFormEnum.Pieces:
                    foreach (ContentPiece piece in await _Content.PiecesOfAsync(current, token).ConfigureAwait(false)) ranges.Add(new long[] { piece.ObjectOffset, piece.ObjectEnd });
                    break;
                case ContentFormEnum.None:
                    break;
                default:
                    ranges.Add(new long[] { 0, current.SizeBytes });
                    break;
            }
            return ranges;
        }

        private static List<long[]> Merge(List<long[]> ranges, long size)
        {
            ranges.Sort((a, b) => a[0].CompareTo(b[0]));
            List<long[]> merged = new List<long[]>();
            foreach (long[] range in ranges)
            {
                long start = range[0];
                long end = Math.Min(range[1], size);
                if (end <= start) continue;
                if (merged.Count > 0 && merged[merged.Count - 1][1] >= start)
                {
                    merged[merged.Count - 1][1] = Math.Max(merged[merged.Count - 1][1], end);
                    continue;
                }
                merged.Add(new long[] { start, end });
            }
            return merged;
        }

        #endregion
    }
}
