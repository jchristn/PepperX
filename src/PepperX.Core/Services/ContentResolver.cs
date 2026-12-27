namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// The one internal content abstraction (archive/FILE_PROTOCOLS_PLAN.md FP1.3): opens the bytes of a string object version
    /// whatever its content form, one whole extent (the fast path, unchanged), inline bytes in the row, or a piece list over
    /// immutable extents with holes read as zeros, so no protocol handler sees the difference. Thread safe.
    /// </summary>
    public sealed class ContentResolver
    {
        #region Private-Members

        private readonly IMetadataDatabaseDriver _Db;
        private readonly IExtentStorageDriver _Storage;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a resolver.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="storage">Extent storage.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public ContentResolver(IMetadataDatabaseDriver db, IExtentStorageDriver storage)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a version row has a file of its own to open (the single-extent form).
        /// </summary>
        /// <param name="extent">Version row.</param>
        /// <returns>True for the single-extent form.</returns>
        public static bool HasFile(Extent extent)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            return extent.ContentForm == ContentFormEnum.Extent && !String.IsNullOrEmpty(extent.StorageLocation);
        }

        /// <summary>
        /// Open a string version's bytes, or a window of them.
        /// </summary>
        /// <param name="extent">Version row.</param>
        /// <param name="offset">Start of the window, or null for the whole content.</param>
        /// <param name="count">Window length, or null to the end.</param>
        /// <param name="verify">Verify checksums (the file's digest for one extent, each whole piece's CRC32C).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload, with a header describing the version.</returns>
        public async Task<ExtentPayloadStream> OpenAsync(Extent extent, long? offset, long? count, bool verify, CancellationToken token)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            switch (extent.ContentForm)
            {
                case ContentFormEnum.Inline:
                    return OpenInline(extent, offset, count);
                case ContentFormEnum.Pieces:
                    return await OpenPiecesAsync(extent, offset, count, verify, token).ConfigureAwait(false);
                case ContentFormEnum.None:
                    return ExtentPayloadStream.FromMemory(Array.Empty<byte>(), HeaderOf(extent));
                default:
                    if (offset.HasValue)
                    {
                        long start = Math.Min(offset.Value, extent.SizeBytes);
                        long length = Math.Min(count ?? Int64.MaxValue, extent.SizeBytes - start);
                        return await _Storage.For(extent).OpenReadRangeAsync(extent.StorageLocation, start, length, token).ConfigureAwait(false);
                    }
                    return await _Storage.For(extent).OpenReadAsync(extent.StorageLocation, verify, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Open the bytes of a string recorded in a snapshot or backup. A version with a file of its own is read from the file
        /// the record names; any other form is read through its row, which the snapshot or backup holds.
        /// </summary>
        /// <param name="record">The record.</param>
        /// <param name="offset">Start of the window, or null for the whole content.</param>
        /// <param name="count">Window length, or null to the end.</param>
        /// <param name="verify">Verify checksums.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload.</returns>
        /// <exception cref="System.IO.FileNotFoundException">The row is gone.</exception>
        public async Task<ExtentPayloadStream> OpenRecordAsync(BackupObjectRecord record, long? offset, long? count, bool verify, CancellationToken token)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            IExtentStorageDriver driver = record.StorageDriver.HasValue ? _Storage.For(record.StorageDriver.Value) : _Storage;
            if (!record.ContentForm.HasValue || record.ContentForm.Value == ContentFormEnum.Extent)
            {
                if (offset.HasValue) return await driver.OpenReadRangeAsync(record.StorageLocation, offset.Value, count ?? Math.Max(0, record.SizeBytes - offset.Value), token).ConfigureAwait(false);
                return await driver.OpenReadAsync(record.StorageLocation, verify, token).ConfigureAwait(false);
            }
            if (record.IsSelfContained)
            {
                // FP1.9: an export of format 2 carries the content, so the version's row is not needed; so does a Memory-mode
                // snapshot, which holds the pieces' in-memory payloads (FP4.5).
                Extent carried = new Extent
                {
                    Id = record.ExtentId,
                    ContainerId = record.ContainerId,
                    Key = record.Key,
                    SizeBytes = record.SizeBytes,
                    ContentForm = record.ContentForm.Value,
                    InlineContent = record.InlineContent,
                    MetadataObjectJson = record.MetadataObjectJson,
                    StoredPieces = record.HeldPieces ?? record.Pieces?.ConvertAll(p => p.ToContentPiece())
                };
                return await OpenAsync(carried, offset, count, verify, token).ConfigureAwait(false);
            }
            Extent? row = await _Db.Extents.ReadByIdAsync(record.ExtentId, token).ConfigureAwait(false);
            if (row == null) throw new FileNotFoundException("The version row " + record.ExtentId + " of key '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(record.Key) + "' is gone.", record.ExtentId);
            return await OpenAsync(row, offset, count, verify, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The pieces of a version: those it carries (Memory mode), or those in the database.
        /// </summary>
        /// <param name="extent">Version row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Pieces in object order; empty for a version that is not a piece list.</returns>
        public async Task<IReadOnlyList<ContentPiece>> PiecesOfAsync(Extent extent, CancellationToken token)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            if (extent.ContentForm != ContentFormEnum.Pieces) return new List<ContentPiece>();
            if (extent.StoredPieces != null) return extent.StoredPieces;
            return await _Db.Extents.ReadPiecesAsync(extent.Id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// A header that describes a version with no file of its own, as the file of a single-extent version would.
        /// </summary>
        /// <param name="extent">Version row.</param>
        /// <returns>Header.</returns>
        public static ExtentHeader HeaderOf(Extent extent)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            return new ExtentHeader
            {
                ExtentId = extent.Id,
                ContainerId = extent.ContainerId,
                Key = extent.Key,
                ContentType = extent.ContentType,
                SizeBytes = extent.SizeBytes,
                Sha256 = extent.Sha256,
                Md5 = extent.Md5,
                Etag = extent.Etag,
                CreatedUtc = extent.CreatedUtc,
                ExpiresUtc = extent.ExpiresUtc,
                ValueType = extent.ValueType,
                Version = extent.Version,
                VersionId = extent.VersionId,
                Attributes = extent.Attributes,
                Object = MetadataObjectCodec.Decode(extent.MetadataObjectJson),
                ObjectId = extent.ObjectId,
                Posix = extent.Posix
            };
        }

        #endregion

        #region Private-Methods

        private static ExtentPayloadStream OpenInline(Extent extent, long? offset, long? count)
        {
            byte[] content = extent.InlineContent ?? Array.Empty<byte>();
            long start = offset.HasValue ? Math.Min(offset.Value, content.LongLength) : 0;
            long length = Math.Min(count ?? Int64.MaxValue, content.LongLength - start);
            MemoryStream inner = new MemoryStream(content, (int)start, (int)length, false);
            return new ExtentPayloadStream(inner, HeaderOf(extent), length);
        }

        private async Task<ExtentPayloadStream> OpenPiecesAsync(Extent extent, long? offset, long? count, bool verify, CancellationToken token)
        {
            IReadOnlyList<ContentPiece> pieces = await PiecesOfAsync(extent, token).ConfigureAwait(false);
            long size = extent.SizeBytes;
            long start = offset.HasValue ? Math.Min(offset.Value, size) : 0;
            long end = start + Math.Min(count ?? Int64.MaxValue, size - start);

            List<Func<CancellationToken, Task<Stream>>> openers = new List<Func<CancellationToken, Task<Stream>>>();
            long position = start;
            foreach (ContentPiece piece in pieces)
            {
                if (piece.ObjectEnd <= position) continue;
                if (piece.ObjectOffset >= end) break;
                if (piece.ObjectOffset > position)
                {
                    long hole = piece.ObjectOffset - position;
                    openers.Add(_ => Task.FromResult<Stream>(new ZeroReadStream(hole)));
                    position = piece.ObjectOffset;
                }
                long within = position - piece.ObjectOffset;
                long take = Math.Min(piece.ObjectEnd, end) - position;
                bool whole = within == 0 && take == piece.Length;
                ContentPiece captured = piece;
                openers.Add(ct => OpenPieceAsync(captured, within, take, verify && whole, ct));
                position += take;
            }
            if (position < end)
            {
                long tail = end - position;
                openers.Add(_ => Task.FromResult<Stream>(new ZeroReadStream(tail)));
            }

            ConcatReadStream inner = new ConcatReadStream(openers, end - start);
            return new ExtentPayloadStream(inner, HeaderOf(extent), end - start);
        }

        private async Task<Stream> OpenPieceAsync(ContentPiece piece, long within, long take, bool verify, CancellationToken token)
        {
            Stream stream;
            if (piece.MemorySource != null)
            {
                stream = new MemoryPayloadStream(piece.MemorySource, piece.ExtentOffset + within, take);
            }
            else
            {
                stream = await _Storage.For(piece.StorageDriver).OpenReadRangeAsync(piece.StorageLocation, piece.ExtentOffset + within, take, token).ConfigureAwait(false);
            }
            if (verify && piece.Crc32c.HasValue) return new Crc32cVerifyingStream(stream, piece.Crc32c.Value, "a piece of extent " + piece.ExtentId);
            return stream;
        }

        #endregion
    }
}
