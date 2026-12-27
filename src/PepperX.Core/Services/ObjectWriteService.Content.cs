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
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Content commits through the unified storage model (archive/FILE_PROTOCOLS_PLAN.md FP1.3): a write of a byte range, a change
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

        /// <summary>
        /// Called with the object ID after a range commit leaves an object as a piece list (FP2.5): the compactor queues it.
        /// Not called for a compaction's own commits. Null when nothing compacts.
        /// </summary>
        public Action<long>? PieceListCommitted { get; set; } = null;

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

            return await CommitAsync(container, key, 0, opts, new RangeChange(offset, chunks), token).ConfigureAwait(false);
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
            return await CommitAsync(container, key, 0, options ?? new ContentCommitOptions(), new RangeChange(size), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Change an object's file attributes in place (archive/FILE_PROTOCOLS_PLAN.md FP1.6): any of mode, owner, group, access and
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
            // A client that caches a file caches its attributes and those its folder's listing shows.
            await using CachingChange? changing = await _Db.ChangingAsync(container.Id, key, token).ConfigureAwait(false);
            Extent? updated = await _Db.Extents.SetPosixAsync(container.Id, key, posix, token).ConfigureAwait(false);
            if (updated == null) throw new ObjectNotFoundException(containerName, key);
            // FP4.4: an attribute change is a committed change, so it is announced as a metadata update, whatever protocol made it.
            if (_Events != null && _Events.Active)
            {
                _Events.Publish(new PepperX.Core.Events.ObjectEvent
                {
                    EventType = ObjectEventTypeEnum.MetadataUpdated,
                    ContainerId = container.Id,
                    ContainerName = container.Name,
                    Key = EventKey(key, updated.Key),
                    ExtentId = updated.Id,
                    ObjectId = updated.ObjectId > 0 ? updated.ObjectId : null,
                    SizeBytes = updated.SizeBytes,
                    ExpiresUtc = updated.ExpiresUtc,
                    ValueType = ValueTypeEnum.String,
                    Command = SetAttributesEventCommand,
                    Version = updated.Version,
                    TimestampUtc = DateTime.UtcNow
                });
            }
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
            RangeChange change = new RangeChange(0, chunks) { Replace = true };
            return await CommitAsync(container, key, 0, options ?? new ContentCommitOptions(), change, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Announce a change to a name that no write of content made (archive/FILE_PROTOCOLS_PLAN.md FP4.4): a hard link gives an object
        /// one more key (<c>Written</c>, created), and removing one of an object's names takes a key away (<c>Deleted</c>) while
        /// the object lives on under its other names.
        /// </summary>
        /// <param name="eventType">Written or Deleted.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">The full key of the name.</param>
        /// <param name="row">The object's current row, or null when unknown.</param>
        internal void AnnounceName(ObjectEventTypeEnum eventType, Container container, string key, Extent? row)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (_Events == null || !_Events.Active) return;
            _Events.Publish(PepperX.Core.Events.ObjectEvent.ForName(eventType, container, key, row));
        }

        /// <summary>
        /// Commit a change to an object named by its ID (archive/FILE_PROTOCOLS_PLAN.md FP2.1): the file data path's entry point. The
        /// object's current row is found by its ID on each attempt, so the change lands on the object wherever its key is.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="change">The change.</param>
        /// <param name="options">Options, or null for the defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was committed.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        internal async Task<ContentCommitResult> CommitObjectAsync(long objectId, RangeChange change, ContentCommitOptions? options, CancellationToken token)
        {
            if (objectId <= 0) throw new ArgumentOutOfRangeException(nameof(objectId));
            if (change == null) throw new ArgumentNullException(nameof(change));
            Extent current = await RequireObjectAsync(objectId, token).ConfigureAwait(false);
            Container container = await RequireContainerByIdAsync(current.ContainerId, token).ConfigureAwait(false);
            return await CommitAsync(container, current.Key, objectId, options ?? new ContentCommitOptions(), change, token).ConfigureAwait(false);
        }

        /// <summary>
        /// RESP <c>APPEND</c> or <c>SETRANGE</c> on a large string as a range commit (FP2.6): only the new bytes are written, as
        /// a new data extent, and the rest of the value keeps its pieces. Returns the new length, or null, committing nothing,
        /// when the command should take the data-type engine's path: the key is missing, not a string, has an expiry, carries
        /// a metadata object, is at most <c>Files.InlineMaxBytes</c>, would grow past <paramref name="maxBytes"/>, or an older
        /// node cannot read piece lists.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="offset">Offset for <c>SETRANGE</c>, or -1 for <c>APPEND</c>.</param>
        /// <param name="value">Bytes, 1 or more.</param>
        /// <param name="maxBytes">Largest string the engine allows.</param>
        /// <param name="command">Command name for the event (<c>append</c>, <c>setrange</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>New length, or null.</returns>
        internal async Task<long?> RespRangeAsync(string containerId, string key, long offset, byte[] value, long maxBytes, string command, CancellationToken token)
        {
            if (value.Length == 0) return null;
            Extent? current = await _Db.Extents.ReadActiveAsync(containerId, key, token).ConfigureAwait(false);
            if (current == null || current.ValueType != ValueTypeEnum.String || current.ExpiresUtc != null || current.HasMetadataObject) return null;
            if (current.SizeBytes <= Math.Min(_FilesSettings.InlineMaxBytes, Settings.FilesSettings.MaxInlineBytes)) return null;
            long end = offset < 0 ? current.SizeBytes + value.Length : Math.Max(current.SizeBytes, offset + value.Length);
            if (end > maxBytes || end > _StorageSettings.MaxObjectBytes) return null;
            if (!await PieceListsAllowedAsync(token).ConfigureAwait(false)) return null;

            Container container = await RequireContainerByIdAsync(containerId, token).ConfigureAwait(false);
            RangeChange change = offset < 0
                ? new RangeChange(0, new List<byte[]> { value }) { Append = true }
                : new RangeChange(offset, new List<byte[]> { value });
            ContentCommitOptions options = new ContentCommitOptions { EventCommand = command, ExpectedRowId = current.Id, FailOnConflict = true };
            try
            {
                ContentCommitResult result = await CommitAsync(container, key, 0, options, change, token).ConfigureAwait(false);
                return result.SizeBytes;
            }
            catch (Exception ex) when (ex is ConditionalWriteConflictException || ex is ConcurrentModificationException)
            {
                // The key changed since it was read (another write, an expiry set, a type change): the engine's path decides.
                return null;
            }
        }

        // An event names an object by its current name (FP4.9, F25). A row found by object ID carries its stored key, which can
        // lag behind a folder rename until the rename job reaches it; only then is the entry tree asked. A key the caller gave
        // is already current.
        private async Task<string> CurrentKeyAsync(Container container, long objectId, string storedKey, CancellationToken token)
        {
            if (objectId <= 0 || _Db.RenameJobs == null) return storedKey;
            return await _Db.RenameJobs.CurrentKeyAsync(container.Id, objectId, storedKey, token).ConfigureAwait(false);
        }

        // The caller's key is current; the stored key differs from it only in case (a case-insensitive container keeps the
        // spelling of the first write) or because a rename job has not reached the row yet.
        private static string EventKey(string requested, string stored)
        {
            return String.Equals(requested, stored, StringComparison.OrdinalIgnoreCase) ? stored : requested;
        }

        /// <summary>
        /// The current string row of an object, by its ID.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The row.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        internal async Task<Extent> RequireObjectAsync(long objectId, CancellationToken token)
        {
            Extent? current = await _Db.Extents.ReadCurrentByObjectIdAsync(objectId, token).ConfigureAwait(false);
            if (current == null || current.ValueType != ValueTypeEnum.String) throw new ObjectNotFoundException(String.Empty, "object " + objectId);
            return current;
        }

        private async Task<Container> RequireContainerByIdAsync(string containerId, CancellationToken token)
        {
            Container? container = await _Db.Containers.ReadByIdAsync(containerId, token).ConfigureAwait(false);
            if (container == null) throw new ContainerNotFoundException(containerId);
            return container;
        }

        private async Task<ContentCommitResult> CommitAsync(Container container, string key, long objectId, ContentCommitOptions options, RangeChange change, CancellationToken token)
        {
            await using CachingChange? changing = await ChangingAsync(container, key, objectId, options, token).ConfigureAwait(false);
            long inlineMax = Math.Min(_FilesSettings.InlineMaxBytes, Settings.FilesSettings.MaxInlineBytes);
            // Whose bytes these are, for the write amplification metric: the compactor's, the file data path's (which names the
            // object, not the key), or an object protocol's.
            string source = options.KeepIdentity ? _SourceCompaction : objectId > 0 ? _SourceFile : _SourceObject;
            WrittenSpans? written = null;
            Dictionary<string, Extent> materialized = new Dictionary<string, Extent>(StringComparer.Ordinal);
            bool committed = false;
            try
            {
                int attempts = _StorageSettings.ReplaceRetryCount + 1;
                for (int attempt = 0; ; attempt++)
                {
                    Extent? current;
                    if (objectId > 0)
                    {
                        // The file data path names the object, not the key: each attempt finds it again by its ID.
                        current = await RequireObjectAsync(objectId, token).ConfigureAwait(false);
                        key = current.Key;
                    }
                    else
                    {
                        current = await _Db.Extents.ReadActiveAsync(container.Id, key, token).ConfigureAwait(false);
                    }
                    if (options.ExpectedRowId != null && !String.Equals(current?.Id, options.ExpectedRowId, StringComparison.Ordinal))
                        throw new ConditionalWriteConflictException(key);
                    if (current != null && current.ValueType != ValueTypeEnum.String)
                        throw new PepperXException(ApiErrorEnum.Conflict, 409, "Key '" + DataTypes.RedisKeyCodec.Display(key) + "' holds a " + current.ValueType + ", not bytes.");
                    long oldSize = current?.SizeBytes ?? 0;
                    long appendBase = change.Append ? oldSize : 0;
                    long newSize = SizeAfter(change, oldSize, appendBase);
                    if (newSize > _StorageSettings.MaxObjectBytes)
                        throw new ObjectTooLargeException("The object would exceed the maximum object size of " + _StorageSettings.MaxObjectBytes + " bytes.");

                    Extent row = NewContentRow(container, key, current, options, newSize);
                    if (current != null && current.HasMetadataObject)
                    {
                        // FP4.9: the new version has no file whose header could hold the metadata object, so its row does. When it
                        // cannot be read the write fails: it is never dropped silently.
                        row.MetadataObjectJson = current.MetadataObjectJson
                            ?? MetadataObjectCodec.Encode(await MetadataObjectCodec.ReadAsync(_Storage.For(current), current, token).ConfigureAwait(false));
                        row.HasMetadataObject = row.MetadataObjectJson != null;
                    }
                    // FP1.7: an older node cannot read inline or multi-piece content, so neither is written until every node can.
                    if (MultiPieceGate != null) await MultiPieceGate.Invoke(token).ConfigureAwait(false);
                    if (options.AllowInline && newSize <= inlineMax)
                    {
                        row.ContentForm = ContentFormEnum.Inline;
                        row.InlineContent = await ComposeInlineAsync(current, change, newSize, appendBase, token).ConfigureAwait(false);
                        row.Sha256 = Convert.ToHexString(SHA256.HashData(row.InlineContent)).ToLowerInvariant();
                        row.Md5 = Convert.ToHexString(MD5.HashData(row.InlineContent)).ToLowerInvariant();
                    }
                    else
                    {
                        // FP2.1: all of a commit's new bytes go to one data extent, cut into pieces of at most the piece size.
                        if (written == null && change.Spans.Count > 0)
                            written = await WriteSpansAsync(container, key, current?.ObjectId ?? 0, change, container.PieceBytes, source, token).ConfigureAwait(false);
                        List<ContentPiece> pieces = change.Replace
                            ? new List<ContentPiece>()
                            : await BasePiecesAsync(container, current, materialized, source, token).ConfigureAwait(false);
                        pieces = ApplyChange(pieces, change, newSize, appendBase, written);
                        row.ContentForm = ContentFormEnum.Pieces;
                        row.CommitPieces = pieces;
                        List<Extent> data = new List<Extent>();
                        if (written != null) data.Add(written.Data);
                        foreach (Extent m in materialized.Values) data.Add(m);
                        row.CommitDataExtents = data.Count > 0 ? data : null;
                    }
                    ApplyCommitOptions(row, current, options);
                    // F26: an object unlinked while open stays nameless: its new version replaces its unlinked row, and nothing
                    // that follows a name (events, manifest records, the compactor's queue) hears of it.
                    bool unlinked = current != null && current.State == ExtentStateEnum.Unlinked;
                    if (unlinked) row.State = ExtentStateEnum.Unlinked;

                    ObjectWriteCondition condition = current != null ? ObjectWriteCondition.Current(current.Id, current.Version) : ObjectWriteCondition.Absent();
                    ExtentReplaceResult result;
                    try
                    {
                        result = unlinked
                            ? await _Db.Extents.ReplaceUnlinkedAsync(row, current!.Id, token).ConfigureAwait(false)
                            : await _Db.Extents.ReplaceWithResultAsync(row, condition, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when ((ex is ConditionalWriteConflictException || ex is ConcurrentModificationException) && attempt < attempts - 1 && !options.FailOnConflict)
                    {
                        // Another write committed first: the change is placed again over what it made. The data extent already
                        // written is kept; a materialized copy of an inline version that is no longer current is not.
                        await AbandonMaterializedAsync(materialized, current).ConfigureAwait(false);
                        continue;
                    }

                    committed = true;
                    foreach (string oldId in result.ReclaimedIds) FinishOldExtent(oldId);
                    if (unlinked) return CommitResult(row, written, materialized, key, container);
                    _Cache.Get(container.Id)?.Remove(key);
                    if (options.KeepIdentity)
                    {
                        // FP4.4: a compaction changes where the bytes are, not what a client sees (same content, version, and
                        // entity tag), so it is not announced: subscribers and RESP keyspace notifications see no write.
                    }
                    else if (options.EventCommand != null && _Events != null && _Events.Active)
                    {
                        string eventKey = await CurrentKeyAsync(container, objectId, key, token).ConfigureAwait(false);
                        _Events.Publish(new PepperX.Core.Events.ObjectEvent
                        {
                            EventType = ObjectEventTypeEnum.Written,
                            ContainerId = container.Id,
                            ContainerName = container.Name,
                            Key = eventKey,
                            ExtentId = row.Id,
                            ObjectId = row.ObjectId > 0 ? row.ObjectId : null,
                            SizeBytes = row.SizeBytes,
                            ExpiresUtc = row.ExpiresUtc,
                            ValueType = ValueTypeEnum.String,
                            Command = options.EventCommand,
                            Created = current == null,
                            Version = row.Version,
                            TimestampUtc = DateTime.UtcNow
                        });
                    }
                    else if (_Events != null && _Events.Active)
                    {
                        string eventKey = await CurrentKeyAsync(container, objectId, key, token).ConfigureAwait(false);
                        _Events.Publish(ObjectEventTypeEnum.Written, container.Id, container.Name, eventKey, row.Id, row.SizeBytes, row.ExpiresUtc, row.ObjectId, current == null);
                    }
                    if (row.ContentForm == ContentFormEnum.Pieces && !options.KeepIdentity) PieceListCommitted?.Invoke(row.ObjectId);
                    // F21: inline content lives only in the row and its manifest record, so the record is on the storage nodes
                    // before the write is acknowledged, and a small object is as rebuildable as it was in 0.6.0.
                    if (options.SyncManifest || row.ContentForm == ContentFormEnum.Inline) await FlushManifestAsync(container.Id, row.ObjectId, row.Version, token).ConfigureAwait(false);

                    return CommitResult(row, written, materialized, key, container);
                }
            }
            finally
            {
                if (!committed)
                {
                    if (written != null) await AbandonWriteAsync(written.Data.State == ExtentStateEnum.Pending, written.Data.Id, written.Data.StorageLocation).ConfigureAwait(false);
                    foreach (Extent data in materialized.Values) await AbandonWriteAsync(data.State == ExtentStateEnum.Pending, data.Id, data.StorageLocation).ConfigureAwait(false);
                }
            }
        }

        // FP13: what clients cache of the object goes first. Not for a compaction, which changes nothing they see, nor for a RESP command,
        // which has seen to it.
        private ValueTask<CachingChange?> ChangingAsync(Container container, string key, long objectId, ContentCommitOptions options, CancellationToken token)
        {
            CachingGrantService? caching = _Db.CachingGrants;
            if (caching == null || options.KeepIdentity || options.EventCommand != null) return new ValueTask<CachingChange?>((CachingChange?)null);
            return objectId > 0 ? caching.BeginCommitAsync(container.Id, objectId, options.WrittenBy, options.IsBuffered, token) : caching.BeginAsync(container.Id, key, token);
        }

        private static ContentCommitResult CommitResult(Extent row, WrittenSpans? written, Dictionary<string, Extent> materialized, string key, Container container)
        {
            return new ContentCommitResult
            {
                ObjectId = row.ObjectId,
                ExtentId = row.Id,
                VersionId = row.VersionId,
                ChangeCounter = row.Version,
                SizeBytes = row.SizeBytes,
                ContentForm = row.ContentForm,
                PieceCount = row.CommitPieces?.Count ?? 0,
                Etag = row.Etag ?? row.Md5,
                DataBytesWritten = (written?.Data.SizeBytes ?? 0) + SumSizes(materialized.Values),
                Key = key,
                ContainerName = container.Name
            };
        }

        private static long SumSizes(IEnumerable<Extent> extents)
        {
            long total = 0;
            foreach (Extent e in extents) total += e.SizeBytes;
            return total;
        }

        /// <summary>
        /// The object's size after a change: the set size (or the current one), grown to the end of every span and placed
        /// range. Punching a hole does not change it.
        /// </summary>
        internal static long SizeAfter(RangeChange change, long oldSize, long appendBase)
        {
            long size = change.Replace ? 0 : oldSize;
            if (change.NewSize.HasValue) size = change.NewSize.Value;
            size = Math.Max(size, change.NewSizeAtLeast);
            foreach (RangeSpan span in change.Spans) size = Math.Max(size, appendBase + span.End);
            foreach (List<ContentPiece> group in change.Placed)
            {
                if (group.Count > 0) size = Math.Max(size, group[group.Count - 1].ObjectEnd);
            }
            return size;
        }

        /// <summary>
        /// Lay a change over a piece list: the new size, the holes, the placed pieces, then the spans' pieces.
        /// </summary>
        private static List<ContentPiece> ApplyChange(List<ContentPiece> pieces, RangeChange change, long newSize, long appendBase, WrittenSpans? written)
        {
            List<ContentPiece> result = PieceList.Truncate(pieces, newSize);
            foreach (long[] hole in change.Holes) result = PieceList.Punch(result, hole[0], Math.Min(hole[1], newSize));
            foreach (List<ContentPiece> group in change.Placed)
            {
                if (group.Count > 0) result = PieceList.Overlay(result, group);
            }
            if (written != null)
            {
                for (int i = 0; i < change.Spans.Count; i++)
                {
                    long start = appendBase + change.Spans[i].Offset;
                    List<ContentPiece> placed = new List<ContentPiece>(written.PerSpan[i].Count);
                    foreach (ContentPiece relative in written.PerSpan[i])
                    {
                        ContentPiece piece = relative.Clone();
                        piece.ObjectOffset = start + relative.ObjectOffset;
                        placed.Add(piece);
                    }
                    if (placed.Count > 0) result = PieceList.Overlay(result, placed);
                }
            }
            return result;
        }

        /// <summary>
        /// What the options ask of a row beyond its content: a write session's version (F16), a compaction's kept change
        /// counter, entity tag, and times.
        /// </summary>
        private static void ApplyCommitOptions(Extent row, Extent? current, ContentCommitOptions options)
        {
            if (current == null) return;
            if (!String.IsNullOrEmpty(options.RewriteVersionId) && String.Equals(current.VersionId, options.RewriteVersionId, StringComparison.Ordinal))
            {
                // FP2.8: a later commit of a write session replaces the session's version instead of adding one.
                row.VersionId = options.RewriteVersionId;
                row.RewritesCurrentVersion = true;
            }
            if (options.ModifiedUtc.HasValue) row.PosixUpdate = new PepperX.Core.Models.FileAttributes { ModifiedUtc = options.ModifiedUtc };
            if (options.KeepIdentity)
            {
                // FP2.5: a compaction changes how the bytes are stored, nothing else a client sees: the same version, entity
                // tag, digests, times, and attributes. Only the change counter moves.
                row.VersionId = current.VersionId;
                row.RewritesCurrentVersion = true;
                row.Etag = current.Etag;
                row.ExplicitEtag = true;
                row.Sha256 = current.Sha256;
                row.Md5 = current.Md5;
                row.CreatedUtc = current.CreatedUtc;
                row.LastUpdateUtc = current.LastUpdateUtc;
                row.Posix = current.Posix?.Clone();
                row.PosixExplicit = true;
                row.Attributes = ObjectAttributes.CloneOrNull(current.Attributes);
                row.ContentType = current.ContentType;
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
                // FP3.12: content written to a symbolic link makes it an ordinary file, so the link's content type does not carry over.
                ContentType = options.ContentType ?? (current != null && String.Equals(current.ContentType, PepperX.Core.Database.Memory.MemoryNamespaceMethods.SymlinkContentType, StringComparison.Ordinal) ? null : current?.ContentType),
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

        private async Task<byte[]> ComposeInlineAsync(Extent? current, RangeChange change, long newSize, long appendBase, CancellationToken token)
        {
            byte[] content = new byte[newSize];
            if (current != null && !change.Replace && current.SizeBytes > 0)
            {
                await using (ExtentPayloadStream stream = await _ReadService.Content.OpenAsync(current, 0, Math.Min(current.SizeBytes, newSize), true, token).ConfigureAwait(false))
                {
                    await FillAsync(stream, content, 0, content.Length, token).ConfigureAwait(false);
                }
            }
            foreach (long[] hole in change.Holes)
            {
                long from = Math.Min(hole[0], newSize);
                long to = Math.Min(hole[1], newSize);
                if (to > from) Array.Clear(content, (int)from, (int)(to - from));
            }
            foreach (List<ContentPiece> group in change.Placed)
            {
                foreach (ContentPiece piece in group)
                {
                    Extent source = new Extent { Id = piece.ExtentId, ContentForm = ContentFormEnum.Pieces, SizeBytes = piece.Length, StoredPieces = new List<ContentPiece> { Rebased(piece) } };
                    await using (ExtentPayloadStream stream = await _ReadService.Content.OpenAsync(source, 0, piece.Length, true, token).ConfigureAwait(false))
                    {
                        await FillAsync(stream, content, (int)piece.ObjectOffset, (int)piece.Length, token).ConfigureAwait(false);
                    }
                }
            }
            foreach (RangeSpan span in change.Spans) span.CopyTo(content, appendBase + span.Offset);
            return content;
        }

        private static ContentPiece Rebased(ContentPiece piece)
        {
            ContentPiece copy = piece.Clone();
            copy.ObjectOffset = 0;
            return copy;
        }

        private static async Task FillAsync(Stream stream, byte[] target, int offset, int count, CancellationToken token)
        {
            int at = 0;
            while (at < count)
            {
                int read = await stream.ReadAsync(target.AsMemory(offset + at, count - at), token).ConfigureAwait(false);
                if (read == 0) break;
                at += read;
            }
        }

        private async Task<List<ContentPiece>> BasePiecesAsync(Container container, Extent? current, Dictionary<string, Extent> materialized, string source, CancellationToken token)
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
                        data = await WriteDataExtentAsync(container, current.Key, current.ObjectId, 0, current.InlineContent ?? Array.Empty<byte>(), source, token).ConfigureAwait(false);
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

        private Task<Extent> WriteDataExtentAsync(Container container, string key, long objectId, long objectOffset, byte[] bytes, string source, CancellationToken token)
        {
            uint crc = PepperX.Core.S3.Crc32c.HashToUInt32(bytes);
            return WriteDataStreamAsync(container, key, objectId, objectOffset, () => new MemoryStream(bytes, false), crc, IdGenerator.GenerateExtentId(), source, token);
        }

        /// <summary>
        /// Write a change's spans as one data extent (FP2.1), each span cut into pieces of at most the piece size. Cuts fall
        /// on multiples of the piece size in the object (the compactor's windows), except in an append, whose offsets are not
        /// known until the commit.
        /// </summary>
        private async Task<WrittenSpans> WriteSpansAsync(Container container, string key, long objectId, RangeChange change, int pieceBytes, string source, CancellationToken token)
        {
            string extentId = IdGenerator.GenerateExtentId();
            List<List<ContentPiece>> perSpan = new List<List<ContentPiece>>(change.Spans.Count);
            List<ReadOnlyMemory<byte>> parts = new List<ReadOnlyMemory<byte>>();
            long extentOffset = 0;
            foreach (RangeSpan span in change.Spans)
            {
                List<ContentPiece> pieces = new List<ContentPiece>();
                long within = 0;
                PepperX.Core.S3.Crc32c crc = new PepperX.Core.S3.Crc32c();
                long pieceStart = 0;
                foreach (ReadOnlyMemory<byte> part in span.Parts)
                {
                    parts.Add(part);
                    int consumed = 0;
                    while (consumed < part.Length)
                    {
                        long absolute = change.Append ? within : span.Offset + within;
                        long toBoundary = pieceBytes - (absolute % pieceBytes);
                        int take = (int)Math.Min(part.Length - consumed, toBoundary);
                        crc.Append(part.Span.Slice(consumed, take));
                        consumed += take;
                        within += take;
                        if (take == toBoundary)
                        {
                            pieces.Add(new ContentPiece(pieceStart, within - pieceStart, extentId, extentOffset + pieceStart, crc.GetCurrentHashAsUInt32()));
                            crc.Reset();
                            pieceStart = within;
                        }
                    }
                }
                if (within > pieceStart) pieces.Add(new ContentPiece(pieceStart, within - pieceStart, extentId, extentOffset + pieceStart, crc.GetCurrentHashAsUInt32()));
                perSpan.Add(pieces);
                extentOffset += span.Length;
            }

            Extent data = await WriteDataStreamAsync(container, key, objectId, change.Append ? 0 : change.Spans[0].Offset, () => new MemoryPartsStream(parts), null, extentId, source, token).ConfigureAwait(false);
            foreach (List<ContentPiece> pieces in perSpan)
            {
                foreach (ContentPiece piece in pieces)
                {
                    piece.StorageDriver = data.StorageDriver;
                    piece.StorageLocation = data.StorageLocation;
                }
            }
            return new WrittenSpans(data, perSpan);
        }

        private async Task<Extent> WriteDataStreamAsync(Container container, string key, long objectId, long objectOffset, Func<Stream> open, uint? crc, string extentId, string source, CancellationToken token)
        {
            ExtentHeader header = new ExtentHeader
            {
                ExtentId = extentId,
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
                using (Stream bytes = open())
                {
                    result = await _Storage.WriteAsync(header, bytes, token).ConfigureAwait(false);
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
                data.CommitCrc32c = crc;
                data.CommitObjectOffset = objectOffset;
                FileDataTelemetry.RecordExtentWrite(source, result.SizeBytes);
                return data;
            }
            catch (Exception)
            {
                await AbandonWriteAsync(intentLocation != null, header.ExtentId, location).ConfigureAwait(false);
                throw;
            }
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
