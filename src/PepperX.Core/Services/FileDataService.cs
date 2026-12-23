namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The file data path (FILE_PROTOCOLS_PLAN.md FP2, design/files/MULTIPROTOCOL_STORAGE_LAYOUT.md 4.12 and 4.13): reads and
    /// writes of byte ranges of an object named by its object ID, as NFS and SMB make them. A read maps the range to pieces
    /// (holes read as zeros); a committed write is one new data extent and one new piece list, committed in one transaction
    /// with the size, times, and change counter. One instance per controller.
    /// </summary>
    public sealed partial class FileDataService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// This controller's write verifier (FP2.3): 16 hexadecimal digits from its boot instance ID. It changes when the
        /// controller restarts, which tells an NFS client to resend its uncommitted writes.
        /// </summary>
        public string WriteVerifier
        {
            get
            {
                return _WriteVerifier;
            }
        }

        #endregion

        #region Private-Members

        private readonly IMetadataDatabaseDriver _Db;
        private readonly ObjectWriteService _Writes;
        private readonly ContentResolver _Content;
        private readonly PepperXSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly string _WriteVerifier;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="storage">Extent storage.</param>
        /// <param name="writes">The object write service, which makes every commit.</param>
        /// <param name="settings">Settings; the Files section is read live.</param>
        /// <param name="logging">Logging, or null.</param>
        public FileDataService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, ObjectWriteService writes, PepperXSettings settings, LoggingModule? logging = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            if (storage == null) throw new ArgumentNullException(nameof(storage));
            _Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            _Content = new ContentResolver(db, storage);
            _WriteVerifier = Guid.NewGuid().ToString("N").Substring(0, 16);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a range of an object: committed content, with holes as zeros.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">Offset of the first byte, zero or greater.</param>
        /// <param name="count">Most bytes to read, 0 to <see cref="FilesSettings.MaxRangeIoBytes"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes and whether the read reached the end.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        public async Task<FileReadResult> ReadAsync(long objectId, long offset, int count, CancellationToken token = default)
        {
            ThrowIfDisposed();
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > FilesSettings.MaxRangeIoBytes) throw new ArgumentOutOfRangeException(nameof(count), "A read is 0 to " + FilesSettings.MaxRangeIoBytes + " bytes.");
            Extent current = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
            long size = current.SizeBytes;
            long start = Math.Min(offset, size);
            int length = (int)Math.Min(count, size - start);
            byte[] data = new byte[length];
            if (length > 0)
            {
                await using (ExtentPayloadStream stream = await _Content.OpenAsync(current, start, length, true, token).ConfigureAwait(false))
                {
                    int at = 0;
                    while (at < length)
                    {
                        int read = await stream.ReadAsync(data.AsMemory(at), token).ConfigureAwait(false);
                        if (read == 0) break;
                        at += read;
                    }
                }
            }
            return new FileReadResult { Data = data, Eof = start + length >= size, SizeBytes = size };
        }

        /// <summary>
        /// Write bytes at an offset of an object and commit them: one new data extent and one new piece list. Bytes past the
        /// old end and before the offset are a hole.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">Offset of the first byte, zero or greater.</param>
        /// <param name="data">The bytes, at most <see cref="FilesSettings.MaxRangeIoBytes"/>. Copied before the call returns.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write's result, committed.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        public async Task<FileWriteResult> WriteAsync(long objectId, long offset, ReadOnlyMemory<byte> data, CancellationToken token = default)
        {
            ThrowIfDisposed();
            ValidateWrite(offset, data);
            FileDataTelemetry.RecordClientWrite(data.Length);
            RangeChange change = new RangeChange();
            RangeSpan span = new RangeSpan(offset);
            span.Add(data.ToArray());
            if (span.Length > 0) change.Spans.Add(span);
            else change.NewSizeAtLeast = offset;
            ContentCommitResult committed = await _Writes.CommitObjectAsync(objectId, change, null, token).ConfigureAwait(false);
            return new FileWriteResult
            {
                ObjectId = objectId,
                Offset = offset,
                BytesWritten = data.Length,
                SizeBytes = committed.SizeBytes,
                Committed = true,
                WriteVerifier = _WriteVerifier,
                ChangeCounter = committed.ChangeCounter,
                VersionId = committed.VersionId
            };
        }

        /// <summary>
        /// The object's size.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Size in bytes.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        public async Task<long> GetSizeAsync(long objectId, CancellationToken token = default)
        {
            ThrowIfDisposed();
            Extent current = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
            return current.SizeBytes;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        private static void ValidateWrite(long offset, ReadOnlyMemory<byte> data)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (data.Length > FilesSettings.MaxRangeIoBytes) throw new ArgumentOutOfRangeException(nameof(data), "A write is at most " + FilesSettings.MaxRangeIoBytes + " bytes.");
        }

        private void ThrowIfDisposed()
        {
            if (_Disposed) throw new ObjectDisposedException(nameof(FileDataService));
        }

        #endregion
    }
}
