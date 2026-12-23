namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// Content commits through the unified storage model (FILE_PROTOCOLS_PLAN.md FP1.3): a write of a byte range, a change
    /// of size, and a small whole write that may be stored inline. Each commit is one new version row (copy on write) whose
    /// content is inline bytes or a piece list over immutable extents; earlier extents are referenced, never copied. The
    /// whole-object write paths do not come here and keep the single-extent fast path (FP1.2).
    /// </summary>
    public sealed partial class ObjectWriteService
    {
        #region Public-Members

        /// <summary>
        /// Refuses a commit that needs a piece list while the cluster has not turned multi-piece content on (FP1.7), or null
        /// to allow it. Inline content and whole-object writes do not ask.
        /// </summary>
        public Func<CancellationToken, Task>? MultiPieceGate { get; set; } = null;

        /// <summary>
        /// Writes the queued manifest records of an object (container identifier, object ID) to the storage nodes and returns
        /// once none is left queued, for a commit with <see cref="ContentCommitOptions.SyncManifest"/> or inline content
        /// (F21), or null when nothing writes manifests (Memory mode). It runs after the database commit; see
        /// <see cref="FlushManifestAsync"/> for why.
        /// </summary>
        public Func<string, long, CancellationToken, Task>? ManifestFlush { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Write bytes at an offset of an object, creating it when it does not exist. Bytes past the old end and before the
        /// offset are a hole and read as zeros. The rest of the object is kept by reference.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="offset">Offset of the first byte, zero or greater.</param>
        /// <param name="data">The bytes, read to the end.</param>
        /// <param name="options">Options, or null for the defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was committed.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is negative.</exception>
        /// <exception cref="ObjectTooLargeException">The object would exceed <c>Storage.MaxObjectBytes</c>.</exception>
        public async Task<ContentCommitResult> WriteRangeAsync(string containerName, string key, long offset, Stream data, ContentCommitOptions? options, CancellationToken token)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            ContentCommitOptions opts = options ?? new ContentCommitOptions();
            Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);

            // The bytes arrive in pieces of at most the container's piece size, each its own data extent (F3).
            List<byte[]> chunks = await ReadChunksAsync(data, container.PieceBytes, token).ConfigureAwait(false);
            long length = 0;
            foreach (byte[] chunk in chunks) length += chunk.LongLength;
            if (offset + length > _StorageSettings.MaxObjectBytes)
                throw new ObjectTooLargeException("Payload exceeds the maximum object size of " + _StorageSettings.MaxObjectBytes + " bytes.");

            return await CommitAsync(container, key, opts, new RangeChange(offset, length, chunks), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Change the size of an object: bytes past a smaller size go, and a larger size adds a hole. Creates an empty object
        /// of that size when the key does not exist.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="size">New size, zero or greater.</param>
        /// <param name="options">Options, or null for the defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was committed.</returns>
        public async Task<ContentCommitResult> SetSizeAsync(string containerName, string key, long size, ContentCommitOptions? options, CancellationToken token)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            if (size < 0) throw new ArgumentOutOfRangeException(nameof(size));
            if (size > _StorageSettings.MaxObjectBytes) throw new ObjectTooLargeException("Size exceeds the maximum object size of " + _StorageSettings.MaxObjectBytes + " bytes.");
            Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
            return await CommitAsync(container, key, options ?? new ContentCommitOptions(), new RangeChange(size), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Change an object's file attributes in place (FILE_PROTOCOLS_PLAN.md FP1.6): any of mode, owner, group, access and
        /// modification times, and Windows attributes; the change time becomes now. The content, ETag, and version ID stay,
        /// and a rebuild keeps the change.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="update">The attributes to change; a property left out keeps its value.</param>
        /// <param name="syncManifest">Write the manifest record to the storage nodes before returning.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated object version.</returns>
        /// <exception cref="ArgumentException">A read-only property is set, or a value is out of range.</exception>
        /// <exception cref="ObjectNotFoundException">The key has no current string.</exception>
        public async Task<Extent> SetAttributesAsync(string containerName, string key, PepperX.Core.Models.FileAttributes update, bool syncManifest, CancellationToken token)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            if (update == null) throw new ArgumentNullException(nameof(update));
            Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
            Extent? current = await _Db.Extents.ReadActiveAsync(container.Id, key, token).ConfigureAwait(false);
            if (current == null || current.ValueType != ValueTypeEnum.String) throw new ObjectNotFoundException(containerName, key);
            PosixAttributes posix = update.ApplyTo(current.Posix ?? PosixAttributes.Defaults);
            ValidatePosix(posix, nameof(update));
            Extent? updated = await _Db.Extents.SetPosixAsync(container.Id, key, posix, token).ConfigureAwait(false);
            if (updated == null) throw new ObjectNotFoundException(containerName, key);
            if (syncManifest) await FlushManifestAsync(container.Id, updated.ObjectId, updated.Version, token).ConfigureAwait(false);
            return updated;
        }

        /// <summary>
        /// Replace an object's whole content through the file model: inline when it fits <c>Files.InlineMaxBytes</c> and
        /// <see cref="ContentCommitOptions.AllowInline"/> is set, otherwise a piece list of data extents.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="data">The content, read to the end.</param>
        /// <param name="options">Options, or null for the defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was committed.</returns>
        public async Task<ContentCommitResult> WriteContentAsync(string containerName, string key, Stream data, ContentCommitOptions? options, CancellationToken token)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            if (data == null) throw new ArgumentNullException(nameof(data));
            Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
            List<byte[]> chunks = await ReadChunksAsync(data, container.PieceBytes, token).ConfigureAwait(false);
            long length = 0;
            foreach (byte[] chunk in chunks) length += chunk.LongLength;
            if (length > _StorageSettings.MaxObjectBytes) throw new ObjectTooLargeException("Payload exceeds the maximum object size of " + _StorageSettings.MaxObjectBytes + " bytes.");
            RangeChange change = new RangeChange(0, length, chunks) { Replace = true };
            return await CommitAsync(container, key, options ?? new ContentCommitOptions(), change, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private async Task<ContentCommitResult> CommitAsync(Container container, string key, ContentCommitOptions options, RangeChange change, CancellationToken token)
        {
            long inlineMax = Math.Min(_FilesSettings.InlineMaxBytes, Settings.FilesSettings.MaxInlineBytes);
            List<Extent> written = new List<Extent>();
            Dictionary<string, Extent> materialized = new Dictionary<string, Extent>(StringComparer.Ordinal);
            bool committed = false;
            try
            {
                int attempts = _StorageSettings.ReplaceRetryCount + 1;
                for (int attempt = 0; ; attempt++)
                {
                    Extent? current = await _Db.Extents.ReadActiveAsync(container.Id, key, token).ConfigureAwait(false);
                    if (current != null && current.ValueType != ValueTypeEnum.String)
                        throw new PepperXException(ApiErrorEnum.Conflict, 409, "Key '" + DataTypes.RedisKeyCodec.Display(key) + "' holds a " + current.ValueType + ", not bytes.");
                    long oldSize = current?.SizeBytes ?? 0;
                    long newSize = change.Replace ? change.Length : (change.IsResize ? change.NewSize : Math.Max(oldSize, change.Offset + change.Length));

                    Extent row = NewContentRow(container, key, current, options, newSize);
                    // FP1.7: an older node cannot read inline or multi-piece content, so neither is written until every node can.
                    if (MultiPieceGate != null) await MultiPieceGate.Invoke(token).ConfigureAwait(false);
                    if (options.AllowInline && newSize <= inlineMax)
                    {
                        row.ContentForm = ContentFormEnum.Inline;
                        row.InlineContent = await ComposeInlineAsync(current, change, newSize, token).ConfigureAwait(false);
                        row.Sha256 = Convert.ToHexString(SHA256.HashData(row.InlineContent)).ToLowerInvariant();
                        row.Md5 = Convert.ToHexString(MD5.HashData(row.InlineContent)).ToLowerInvariant();
                    }
                    else
                    {
                        if (written.Count == 0 && change.Chunks.Count > 0)
                        {
                            long at = change.Offset;
                            foreach (byte[] chunk in change.Chunks)
                            {
                                written.Add(await WriteDataExtentAsync(container, key, current?.ObjectId ?? 0, at, chunk, token).ConfigureAwait(false));
                                at += chunk.LongLength;
                            }
                        }
                        List<ContentPiece> basePieces = change.Replace
                            ? new List<ContentPiece>()
                            : await BasePiecesAsync(container, current, materialized, token).ConfigureAwait(false);
                        List<ContentPiece> pieces = change.IsResize
                            ? PieceList.Truncate(basePieces, newSize)
                            : PieceList.Overlay(PieceList.Truncate(basePieces, newSize), PiecesOf(written, change.Offset));
                        row.ContentForm = ContentFormEnum.Pieces;
                        row.CommitPieces = pieces;
                        List<Extent> data = new List<Extent>(written);
                        foreach (Extent m in materialized.Values) data.Add(m);
                        row.CommitDataExtents = data.Count > 0 ? data : null;
                    }

                    ObjectWriteCondition condition = current != null ? ObjectWriteCondition.Current(current.Id, current.Version) : ObjectWriteCondition.Absent();
                    ExtentReplaceResult result;
                    try
                    {
                        result = await _Db.Extents.ReplaceWithResultAsync(row, condition, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when ((ex is ConditionalWriteConflictException || ex is ConcurrentModificationException) && attempt < attempts - 1)
                    {
                        // Another write committed first: the change is placed again over what it made. Data extents already
                        // written are kept; a materialized copy of an inline version that is no longer current is not.
                        await AbandonMaterializedAsync(materialized, current).ConfigureAwait(false);
                        continue;
                    }

                    committed = true;
                    foreach (string oldId in result.ReclaimedIds) FinishOldExtent(oldId);
                    _Cache.Get(container.Id)?.Remove(key);
                    _Events?.Publish(ObjectEventTypeEnum.Written, container.Id, container.Name, key, row.Id, row.SizeBytes, row.ExpiresUtc);
                    // F21: inline content lives only in the row and its manifest record, so the record is on the storage nodes
                    // before the write is acknowledged, and a small object is as rebuildable as it was in 0.6.0.
                    if (options.SyncManifest || row.ContentForm == ContentFormEnum.Inline) await FlushManifestAsync(container.Id, row.ObjectId, row.Version, token).ConfigureAwait(false);

                    return new ContentCommitResult
                    {
                        ObjectId = row.ObjectId,
                        ExtentId = row.Id,
                        VersionId = row.VersionId,
                        ChangeCounter = row.Version,
                        SizeBytes = row.SizeBytes,
                        ContentForm = row.ContentForm,
                        PieceCount = row.CommitPieces?.Count ?? 0,
                        Etag = row.Etag ?? row.Md5
                    };
                }
            }
            finally
            {
                if (!committed)
                {
                    foreach (Extent data in written) await AbandonWriteAsync(data.State == ExtentStateEnum.Pending, data.Id, data.StorageLocation).ConfigureAwait(false);
                    foreach (Extent data in materialized.Values) await AbandonWriteAsync(data.State == ExtentStateEnum.Pending, data.Id, data.StorageLocation).ConfigureAwait(false);
                }
            }
        }

        private Extent NewContentRow(Container container, string key, Extent? current, ContentCommitOptions options, long size)
        {
            DateTime now = DateTime.UtcNow;
            Extent row = new Extent
            {
                ContainerId = container.Id,
                Key = key,
                State = ExtentStateEnum.Active,
                SizeBytes = size,
                Sha256 = String.Empty,
                ContentType = options.ContentType ?? current?.ContentType,
                StorageDriver = _Storage.Type,
                StorageLocation = String.Empty,
                ValueType = ValueTypeEnum.String,
                Labels = current != null ? new List<string>(current.Labels) : new List<string>(),
                Tags = current != null ? new Dictionary<string, string>(current.Tags) : new Dictionary<string, string>(),
                ExpiresUtc = current?.ExpiresUtc,
                Attributes = KeepDescriptiveAttributes(current?.Attributes),
                ObjectId = current?.ObjectId ?? 0,
                Manifested = true,
                CreatedUtc = now,
                LastUpdateUtc = now
            };
            if (options.Posix != null)
            {
                row.Posix = PosixAttributes.NullIfDefault(options.Posix.Clone());
                row.PosixExplicit = true;
            }
            else if (current == null)
            {
                // FP1.6: a new object takes the container's default attributes, then the Files settings.
                row.Posix = DefaultPosix(container);
                row.PosixExplicit = true;
            }
            return row;
        }

        /// <summary>
        /// The attributes a new object has when its writer names none (FP1.6): the container's defaults, else the Files
        /// settings. Null when those are the built-in defaults.
        /// </summary>
        internal PosixAttributes? DefaultPosix(Container container)
        {
            PosixAttributes posix = new PosixAttributes
            {
                Mode = container.DefaultFileMode ?? _FilesSettings.DefaultFileMode,
                Uid = container.DefaultUid ?? _FilesSettings.DefaultUid,
                Gid = container.DefaultGid ?? _FilesSettings.DefaultGid
            };
            return PosixAttributes.NullIfDefault(posix);
        }

        /// <summary>
        /// F21: write a committed version's manifest record to the storage nodes before the write is acknowledged.
        /// </summary>
        /// <remarks>
        /// The record is written after the database commit, not before, and this order is safe. The record is queued in the
        /// commit's own transaction, so once the commit returns it is as durable as the row (the database is the source of
        /// truth while it lives), and the background manifest writer writes it even if this flush fails. Writing it before the
        /// commit is not harmless: the change counter and version row are assigned by the commit, and a record for a commit
        /// that then fails (a lost condition, a conflict) would describe a version that never existed, which a rebuild could
        /// restore over the real one by change counter. The flush only shortens the window in which losing the whole database
        /// would lose the version. When it fails, the caller learns that the write is committed
        /// (<see cref="ManifestPendingException"/>), so it does not repeat a write that already happened.
        /// </remarks>
        private async Task FlushManifestAsync(string containerId, long objectId, long changeCounter, CancellationToken token)
        {
            if (ManifestFlush == null) return;
            try
            {
                await ManifestFlush.Invoke(containerId, objectId, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw new ManifestPendingException(objectId, changeCounter, null);
            }
            catch (Exception ex)
            {
                throw new ManifestPendingException(objectId, changeCounter, ex);
            }
        }

        /// <summary>
        /// Refuse attributes whose owner or group is out of range.
        /// </summary>
        internal static void ValidatePosix(PosixAttributes posix, string parameter)
        {
            if (posix.Uid < 0 || posix.Uid > PepperX.Core.Settings.FilesSettings.MaxPosixId) throw new ArgumentException("FileAttributes.Uid must be 0 to " + PepperX.Core.Settings.FilesSettings.MaxPosixId + ".", parameter);
            if (posix.Gid < 0 || posix.Gid > PepperX.Core.Settings.FilesSettings.MaxPosixId) throw new ArgumentException("FileAttributes.Gid must be 0 to " + PepperX.Core.Settings.FilesSettings.MaxPosixId + ".", parameter);
        }

        // The user metadata and content headers describe the object; the checksum and part layout describe bytes that changed.
        private static ObjectAttributes? KeepDescriptiveAttributes(ObjectAttributes? attributes)
        {
            if (attributes == null) return null;
            ObjectAttributes kept = attributes.Clone();
            kept.ChecksumAlgorithm = null;
            kept.ChecksumValue = null;
            kept.ChecksumType = null;
            kept.PartSizes = null;
            kept.PartChecksums = null;
            return kept;
        }

        private async Task<byte[]> ComposeInlineAsync(Extent? current, RangeChange change, long newSize, CancellationToken token)
        {
            byte[] content = new byte[newSize];
            if (current != null && !change.Replace && current.SizeBytes > 0)
            {
                await using (ExtentPayloadStream stream = await _ReadService.Content.OpenAsync(current, 0, Math.Min(current.SizeBytes, newSize), true, token).ConfigureAwait(false))
                {
                    int at = 0;
                    while (at < content.Length)
                    {
                        int read = await stream.ReadAsync(content.AsMemory(at), token).ConfigureAwait(false);
                        if (read == 0) break;
                        at += read;
                    }
                }
            }
            long position = change.Offset;
            foreach (byte[] chunk in change.Chunks)
            {
                Buffer.BlockCopy(chunk, 0, content, (int)position, chunk.Length);
                position += chunk.LongLength;
            }
            return content;
        }

        private async Task<List<ContentPiece>> BasePiecesAsync(Container container, Extent? current, Dictionary<string, Extent> materialized, CancellationToken token)
        {
            List<ContentPiece> pieces = new List<ContentPiece>();
            if (current == null || current.SizeBytes == 0) return pieces;
            switch (current.ContentForm)
            {
                case ContentFormEnum.Pieces:
                    foreach (ContentPiece piece in await _ReadService.Content.PiecesOfAsync(current, token).ConfigureAwait(false)) pieces.Add(piece.Clone());
                    return pieces;
                case ContentFormEnum.Inline:
                    // Inline bytes become a data extent of their own so the new version can name them.
                    Extent? data;
                    if (!materialized.TryGetValue(current.Id, out data))
                    {
                        data = await WriteDataExtentAsync(container, current.Key, current.ObjectId, 0, current.InlineContent ?? Array.Empty<byte>(), token).ConfigureAwait(false);
                        materialized[current.Id] = data;
                    }
                    pieces.Add(PieceOf(data, 0));
                    return pieces;
                case ContentFormEnum.None:
                    return pieces;
                default:
                    // The fast path's one extent becomes one piece over the file it already has: nothing is copied.
                    ContentPiece whole = new ContentPiece(0, current.SizeBytes, current.FileExtentId ?? current.Id, 0, null)
                    {
                        StorageDriver = current.StorageDriver,
                        StorageLocation = current.StorageLocation
                    };
                    pieces.Add(whole);
                    return pieces;
            }
        }

        private async Task AbandonMaterializedAsync(Dictionary<string, Extent> materialized, Extent? current)
        {
            if (current == null) return;
            Extent? data;
            if (!materialized.TryGetValue(current.Id, out data)) return;
            materialized.Remove(current.Id);
            await AbandonWriteAsync(data.State == ExtentStateEnum.Pending, data.Id, data.StorageLocation).ConfigureAwait(false);
        }

        private async Task<Extent> WriteDataExtentAsync(Container container, string key, long objectId, long objectOffset, byte[] bytes, CancellationToken token)
        {
            ExtentHeader header = new ExtentHeader
            {
                ExtentId = IdGenerator.GenerateExtentId(),
                ContainerId = container.Id,
                ContainerName = container.Name,
                Key = key,
                CreatedUtc = DateTime.UtcNow,
                Role = ExtentRoleEnum.Piece,
                ObjectId = objectId
            };
            string? intentLocation = await RecordIntentAsync(container, key, header, token).ConfigureAwait(false);
            // A data extent is not the object: the intent's object lookup is for whole-object writes, so the header keeps the
            // object ID it was given and no attributes.
            header.ObjectId = objectId;
            header.Posix = null;
            string? location = intentLocation;
            try
            {
                ExtentWriteResult result;
                using (MemoryStream source = new MemoryStream(bytes, false))
                {
                    result = await _Storage.WriteAsync(header, source, token).ConfigureAwait(false);
                }
                location = result.Location;
                Extent data = new Extent
                {
                    Id = header.ExtentId,
                    ContainerId = container.Id,
                    Key = key,
                    State = intentLocation != null ? ExtentStateEnum.Pending : ExtentStateEnum.Piece,
                    SizeBytes = result.SizeBytes,
                    Sha256 = result.Sha256,
                    Md5 = result.Md5,
                    StorageDriver = _Storage.Type,
                    StorageLocation = result.Location,
                    ObjectId = objectId,
                    CreatedUtc = header.CreatedUtc,
                    LastUpdateUtc = header.CreatedUtc
                };
                data.CommitCrc32c = PepperX.Core.S3.Crc32c.HashToUInt32(bytes);
                data.CommitObjectOffset = objectOffset;
                return data;
            }
            catch (Exception)
            {
                await AbandonWriteAsync(intentLocation != null, header.ExtentId, location).ConfigureAwait(false);
                throw;
            }
        }

        private static List<ContentPiece> PiecesOf(List<Extent> written, long offset)
        {
            List<ContentPiece> pieces = new List<ContentPiece>(written.Count);
            foreach (Extent data in written) pieces.Add(PieceOf(data, data.CommitObjectOffset));
            return pieces;
        }

        private static ContentPiece PieceOf(Extent data, long objectOffset)
        {
            return new ContentPiece(objectOffset, Math.Max(1, data.SizeBytes), data.Id, 0, data.CommitCrc32c)
            {
                StorageDriver = data.StorageDriver,
                StorageLocation = data.StorageLocation
            };
        }

        private static async Task<List<byte[]>> ReadChunksAsync(Stream data, int chunkBytes, CancellationToken token)
        {
            List<byte[]> chunks = new List<byte[]>();
            while (true)
            {
                byte[] buffer = new byte[chunkBytes];
                int filled = 0;
                while (filled < buffer.Length)
                {
                    int read = await data.ReadAsync(buffer.AsMemory(filled), token).ConfigureAwait(false);
                    if (read == 0) break;
                    filled += read;
                }
                if (filled == 0) break;
                if (filled < buffer.Length) Array.Resize(ref buffer, filled);
                chunks.Add(buffer);
                if (filled < chunkBytes) break;
            }
            return chunks;
        }

        #endregion
    }
}
