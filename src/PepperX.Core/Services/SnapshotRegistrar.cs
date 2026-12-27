namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Storage.Manifest;
    using SyslogLogging;

    /// <summary>
    /// Registers the snapshots that storage has manifests for (SN8): the step a rebuild runs once the live objects are back. An object
    /// that is one file gets a row for the file; one that is a piece list gets its version row, its pieces, and a row for each data
    /// extent (FP26), so the snapshot reads, clones, restores, and is deleted as before. What cannot be brought back is counted and
    /// named, and a later run adds it when storage has it by then. One instance does one run.
    /// </summary>
    internal sealed class SnapshotRegistrar
    {
        #region Private-Members

        private const string _Header = "[SnapshotRegistrar] ";
        private const int _LookupBatch = 1000;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ISnapshotMethods _Methods;
        private readonly IExtentStorageDriver _Storage;
        private readonly LoggingModule? _Logging;
        private readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private readonly SnapshotRegistration _Result = new SnapshotRegistration();

        // The object manifests, read once and only for a snapshot manifest that names a version without its pieces.
        private Dictionary<string, ManifestRecord>? _Versions = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="methods">Its snapshot methods.</param>
        /// <param name="storage">Extent storage.</param>
        /// <param name="logging">Logging, or null.</param>
        internal SnapshotRegistrar(IMetadataDatabaseDriver db, ISnapshotMethods methods, IExtentStorageDriver storage, LoggingModule? logging)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Methods = methods ?? throw new ArgumentNullException(nameof(methods));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Logging = logging;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Register every snapshot the database does not know, and add to those it knows what an earlier run had to leave out.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was done.</returns>
        internal async Task<SnapshotRegistration> RunAsync(CancellationToken token)
        {
            foreach (string id in await _Storage.ListSnapshotManifestsAsync(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    await RegisterAsync(id, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Result.Failed++;
                    _Logging?.Warn(_Header + "could not register snapshot " + id + " from its manifest: " + ex.Message);
                }
            }
            return _Result;
        }

        /// <summary>
        /// Read a snapshot's manifest.
        /// </summary>
        /// <param name="storage">Extent storage.</param>
        /// <param name="serializer">Serializer.</param>
        /// <param name="id">Snapshot.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Manifest, or null when there is none.</returns>
        internal static async Task<SnapshotManifest?> ReadManifestAsync(IExtentStorageDriver storage, PepperXSerializer serializer, string id, CancellationToken token)
        {
            Stream? stream = await storage.OpenSnapshotManifestAsync(id, token).ConfigureAwait(false);
            if (stream == null) return null;
            await using (stream.ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms, token).ConfigureAwait(false);
                return serializer.DeserializeJson<SnapshotManifest>(ms.ToArray());
            }
        }

        /// <summary>
        /// The entries of a manifest that a registered snapshot does not have.
        /// </summary>
        /// <param name="methods">Snapshot methods.</param>
        /// <param name="snapshotId">Snapshot.</param>
        /// <param name="objects">The manifest's entries.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries.</returns>
        internal static async Task<List<BackupObjectRecord>> AbsentAsync(ISnapshotMethods methods, string snapshotId, IEnumerable<BackupObjectRecord> objects, CancellationToken token)
        {
            HashSet<(string Key, long Sequence)> present = new HashSet<(string Key, long Sequence)>();
            string? afterKey = null;
            long afterSequence = 0;
            while (true)
            {
                List<BackupObjectRecord> batch = await methods.ReadEntriesBatchAsync(snapshotId, null, afterKey, afterSequence, _LookupBatch, token).ConfigureAwait(false);
                foreach (BackupObjectRecord record in batch) present.Add((record.Key, record.VersionSequence));
                if (batch.Count < _LookupBatch) break;
                afterKey = batch[batch.Count - 1].Key;
                afterSequence = batch[batch.Count - 1].VersionSequence;
            }
            List<BackupObjectRecord> absent = new List<BackupObjectRecord>();
            foreach (BackupObjectRecord record in objects)
            {
                if (!present.Contains((record.Key, record.VersionSequence))) absent.Add(record);
            }
            return absent;
        }

        /// <summary>
        /// Whether a registered snapshot has fewer entries than were captured.
        /// </summary>
        /// <param name="methods">Snapshot methods.</param>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when entries are missing.</returns>
        internal static async Task<bool> IsShortAsync(ISnapshotMethods methods, Snapshot snapshot, CancellationToken token)
        {
            return await methods.CountEntriesAsync(snapshot.Id, null, false, token).ConfigureAwait(false) < snapshot.ObjectCount + snapshot.VersionCount;
        }

        #endregion

        #region Private-Methods

        private async Task RegisterAsync(string id, CancellationToken token)
        {
            Snapshot? known = await _Methods.ReadAsync(id, token).ConfigureAwait(false);
            if (known != null && (known.State != SnapshotStateEnum.Ready || !await IsShortAsync(_Methods, known, token).ConfigureAwait(false))) return;
            SnapshotManifest? manifest = await ReadManifestAsync(_Storage, _Serializer, id, token).ConfigureAwait(false);
            if (manifest == null || manifest.Snapshot == null) return;

            List<BackupObjectRecord> wanted = known == null ? manifest.Objects : await AbsentAsync(_Methods, id, manifest.Objects, token).ConfigureAwait(false);
            if (known != null && wanted.Count == 0) return;
            Snapshot snapshot = known ?? manifest.Snapshot;
            snapshot.State = SnapshotStateEnum.Ready;
            SnapshotRows rows = new SnapshotRows();
            await ReadKnownRowsAsync(wanted, rows, token).ConfigureAwait(false);
            foreach (BackupObjectRecord obj in wanted)
            {
                string? reason = await AddAsync(obj, rows, token).ConfigureAwait(false);
                if (reason != null) Miss(snapshot, obj, reason);
            }

            // Data extents first: a piece refers to its extent's row.
            List<Extent> extents = new List<Extent>(rows.Files.Values);
            extents.AddRange(rows.Versions.Values);
            if (known != null)
            {
                if (rows.Entries.Count == 0 || !await _Methods.AddEntriesAsync(snapshot, extents, rows.Entries, token).ConfigureAwait(false)) return;
                _Result.ObjectsAdded += rows.Entries.Count;
                _Logging?.Info(_Header + "added " + rows.Entries.Count + " object(s) to snapshot " + id + " (" + snapshot.Name + ") of container '" + snapshot.ContainerName + "' that an earlier rebuild left out");
            }
            else
            {
                await _Methods.RegisterAsync(snapshot, extents, rows.Entries, token).ConfigureAwait(false);
                if (manifest.SearchCatalog != null && !manifest.SearchCatalog.IsEmpty)
                    await _Methods.WriteSearchCatalogAsync(snapshot.Id, _Serializer.SerializeJson(manifest.SearchCatalog), token).ConfigureAwait(false);
                // An older manifest is written again by the SnapshotManifests job.
                if (manifest.FormatVersion >= SnapshotManifest.CurrentFormat) await _Methods.MarkManifestAsync(id, id, token).ConfigureAwait(false);
                _Result.Snapshots++;
                _Logging?.Info(_Header + "registered snapshot " + id + " (" + snapshot.Name + ") of container '" + snapshot.ContainerName + "' from its manifest");
            }
            foreach (Extent extent in rows.Files.Values) _Result.Extents[extent.Id] = extent.SizeBytes;
        }

        // Which of the version rows and data extents the database has already: those of live objects and of other snapshots.
        private async Task ReadKnownRowsAsync(List<BackupObjectRecord> objects, SnapshotRows rows, CancellationToken token)
        {
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (BackupObjectRecord obj in objects)
            {
                if (obj.IsDeleteMarker || IsOneFile(obj)) continue;
                if (!String.IsNullOrEmpty(obj.ExtentId)) ids.Add(obj.ExtentId);
                if (obj.Pieces == null) continue;
                foreach (BackupPieceRecord piece in obj.Pieces) ids.Add(piece.ExtentId);
            }
            foreach (string[] batch in System.Linq.Enumerable.Chunk(ids, _LookupBatch))
                rows.Known.UnionWith(await _Db.Extents.ReadExistingIdsAsync(batch, token).ConfigureAwait(false));
        }

        private static bool IsOneFile(BackupObjectRecord obj)
        {
            return !obj.ContentForm.HasValue || obj.ContentForm.Value == ContentFormEnum.Extent;
        }

        // Add an entry and the rows it needs. Returns why it cannot be brought back, or null.
        private async Task<string?> AddAsync(BackupObjectRecord obj, SnapshotRows rows, CancellationToken token)
        {
            if (!obj.IsDeleteMarker)
            {
                string? reason = IsOneFile(obj) ? await AddFileAsync(obj, rows, token).ConfigureAwait(false) : await AddVersionAsync(obj, rows, token).ConfigureAwait(false);
                if (reason != null) return reason;
            }
            rows.Entries.Add(obj);
            return null;
        }

        private async Task<string?> AddFileAsync(BackupObjectRecord obj, SnapshotRows rows, CancellationToken token)
        {
            string fileId = String.IsNullOrEmpty(obj.FileExtentId) ? obj.ExtentId : obj.FileExtentId;
            if (String.IsNullOrEmpty(fileId)) return "the manifest names no file for it";
            if (!rows.Files.ContainsKey(fileId))
            {
                IExtentStorageDriver driver = obj.StorageDriver.HasValue ? _Storage.For(obj.StorageDriver.Value) : _Storage;
                if (!await driver.ExistsAsync(obj.StorageLocation, token).ConfigureAwait(false)) return "its file " + fileId + " is not in storage, or not enough of it";
                rows.Files[fileId] = new Extent
                {
                    Id = fileId,
                    ContainerId = obj.ContainerId,
                    Key = obj.Key,
                    State = ExtentStateEnum.Retained,
                    SizeBytes = obj.FileBytes,
                    Sha256 = obj.Sha256,
                    Md5 = obj.ValueType == ValueTypeEnum.String ? obj.Md5 : null,
                    Etag = obj.Etag,
                    ContentType = obj.ContentType,
                    StorageDriver = driver.Type,
                    StorageLocation = obj.StorageLocation,
                    HasMetadataObject = obj.HasMetadataObject,
                    CreatedUtc = obj.CreatedUtc,
                    ValueType = obj.ValueType,
                    Version = obj.Version,
                    SourceExtentId = obj.LiveExtentId,
                    Attributes = obj.ValueType == ValueTypeEnum.String ? ObjectAttributes.CloneOrNull(obj.Attributes) : null
                };
            }
            // The entry references the row that owns the file, the only one a rebuild is sure to have.
            obj.ExtentId = fileId;
            obj.FileExtentId = fileId;
            return null;
        }

        // A version without a file of its own: a piece list, inline content, or no content (a folder). Its row comes back with its ID.
        private async Task<string?> AddVersionAsync(BackupObjectRecord obj, SnapshotRows rows, CancellationToken token)
        {
            if (String.IsNullOrEmpty(obj.ExtentId)) return "the manifest names no version for it";
            // Every name of a hard-linked file, and a file that is still live as it was, have the same row.
            if (rows.Known.Contains(obj.ExtentId) || rows.Versions.ContainsKey(obj.ExtentId))
            {
                Strip(obj);
                return null;
            }
            if (rows.Lost.TryGetValue(obj.ExtentId, out string? lost)) return lost;
            string? reason = null;
            if (!obj.IsSelfContained && !await FindContentAsync(obj, token).ConfigureAwait(false))
                reason = "the snapshot's manifest does not have the content of version " + obj.ExtentId + " (it was written by an earlier build), and the object manifests no longer do";
            List<Extent> data = new List<Extent>();
            if (reason == null && obj.Pieces != null)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (BackupPieceRecord piece in obj.Pieces)
                {
                    if (!seen.Add(piece.ExtentId) || rows.Known.Contains(piece.ExtentId) || rows.Files.ContainsKey(piece.ExtentId)) continue;
                    (Extent? row, string? why) = await ReadDataAsync(piece, token).ConfigureAwait(false);
                    if (row == null)
                    {
                        reason = why;
                        break;
                    }
                    data.Add(row);
                }
            }
            if (reason != null)
            {
                rows.Lost[obj.ExtentId] = reason;
                return reason;
            }
            foreach (Extent row in data) rows.Files[row.Id] = row;
            rows.Versions[obj.ExtentId] = VersionRow(obj);
            Strip(obj);
            return null;
        }

        // The entry reads its content through the version row, as when it was captured.
        private static void Strip(BackupObjectRecord obj)
        {
            obj.Pieces = null;
            obj.InlineContent = null;
        }

        // A manifest of format 1 names a piece list without its pieces. The version's own record in the object manifests has them,
        // until a checkpoint written after the version was replaced retires it.
        private async Task<bool> FindContentAsync(BackupObjectRecord obj, CancellationToken token)
        {
            if (_Versions == null)
            {
                ManifestState state = new ManifestState();
                List<ManifestSegment> segments = new List<ManifestSegment>(await _Storage.ReadObjectManifestsAsync(new List<string>(), token).ConfigureAwait(false));
                segments.Sort((a, b) => a.Segment.CompareTo(b.Segment));
                foreach (ManifestSegment segment in segments)
                {
                    foreach (ManifestRecord record in segment.Records) state.Absorb(record);
                }
                _Versions = state.Versions;
            }
            if (!_Versions.TryGetValue(obj.ExtentId, out ManifestRecord? found) || found.ContentForm != obj.ContentForm) return false;
            if (obj.ContentForm == ContentFormEnum.Inline)
            {
                if (found.InlineBase64 == null) return false;
                obj.InlineContent = Convert.FromBase64String(found.InlineBase64);
                return true;
            }
            // A record without pieces is a file that is one hole.
            obj.Pieces = new List<BackupPieceRecord>();
            foreach (ManifestPiece piece in found.Pieces ?? new List<ManifestPiece>())
            {
                ContentPiece content = piece.ToContentPiece();
                content.StorageDriver = _Storage.Type;
                content.StorageLocation = _Storage.ResolveLocation(obj.ContainerId, piece.ExtentId) ?? String.Empty;
                obj.Pieces.Add(BackupPieceRecord.From(content));
            }
            return true;
        }

        private async Task<(Extent? Row, string? Reason)> ReadDataAsync(BackupPieceRecord piece, CancellationToken token)
        {
            IExtentStorageDriver driver = _Storage.For(piece.StorageDriver);
            try
            {
                if (!await driver.ExistsAsync(piece.StorageLocation, token).ConfigureAwait(false)) return (null, "its data extent " + piece.ExtentId + " is not in storage, or not enough of it");
                ExtentHeader header = await driver.ReadHeaderAsync(piece.StorageLocation, token).ConfigureAwait(false);
                return (new Extent
                {
                    Id = piece.ExtentId,
                    ContainerId = header.ContainerId,
                    Key = header.Key,
                    // A file that was an object before a write made it a piece is kept as any replaced file is.
                    State = header.Role == ExtentRoleEnum.Piece ? ExtentStateEnum.Piece : ExtentStateEnum.Retained,
                    SizeBytes = header.SizeBytes,
                    Sha256 = header.Sha256,
                    Md5 = header.Md5,
                    Etag = header.Etag,
                    ContentType = header.ContentType,
                    StorageDriver = driver.Type,
                    StorageLocation = piece.StorageLocation,
                    CreatedUtc = header.CreatedUtc,
                    ValueType = ValueTypeEnum.String,
                    Version = header.Version,
                    ObjectId = header.ObjectId
                }, null);
            }
            catch (Exception ex) when (ex is IOException || ex is StorageUnavailableException || ex is ExtentCorruptException)
            {
                return (null, "its data extent " + piece.ExtentId + " cannot be read: " + ex.Message);
            }
        }

        private Extent VersionRow(BackupObjectRecord obj)
        {
            return new Extent
            {
                Id = obj.ExtentId,
                ContainerId = obj.ContainerId,
                Key = obj.Key,
                State = ExtentStateEnum.Retained,
                SizeBytes = obj.SizeBytes,
                Sha256 = obj.Sha256,
                Md5 = obj.Md5,
                Etag = obj.Etag,
                ExplicitEtag = true,
                ContentType = obj.ContentType,
                StorageDriver = obj.StorageDriver ?? _Storage.Type,
                StorageLocation = String.Empty,
                HasMetadataObject = obj.HasMetadataObject,
                MetadataObjectJson = obj.MetadataObjectJson,
                Labels = new List<string>(obj.Labels),
                Tags = new Dictionary<string, string>(obj.Tags),
                CreatedUtc = obj.CreatedUtc,
                ValueType = ValueTypeEnum.String,
                Version = obj.Version,
                VersionId = obj.VersionId,
                Attributes = ObjectAttributes.CloneOrNull(obj.Attributes),
                ObjectId = obj.ObjectId,
                ContentForm = obj.ContentForm!.Value,
                InlineContent = obj.InlineContent,
                CommitPieces = obj.Pieces?.ConvertAll(piece => piece.ToContentPiece()),
                Posix = PosixAttributes.CloneOrNull(obj.Posix),
                PosixExplicit = true,
                // Its record may still be in the object manifests; when the row goes, a purge record says so.
                Manifested = true
            };
        }

        private void Miss(Snapshot snapshot, BackupObjectRecord obj, string reason)
        {
            _Result.ObjectsMissing++;
            string line = "Snapshot " + snapshot.Id + " (" + snapshot.Name + ") of container '" + snapshot.ContainerName + "' did not get back '" + RedisKeyCodec.Display(obj.Key) + "'"
                + (obj.State == ExtentStateEnum.Active ? String.Empty : " (version " + obj.VersionId + ")") + ": " + reason + ".";
            if (_Result.Missing.Count < SnapshotRegistration.MaxMissingLines) _Result.Missing.Add(line);
            _Logging?.Warn(_Header + line);
        }

        #endregion

        #region Private-Classes

        // The rows and entries one snapshot needs.
        private sealed class SnapshotRows
        {
            internal HashSet<string> Known { get; } = new HashSet<string>(StringComparer.Ordinal);

            internal Dictionary<string, Extent> Files { get; } = new Dictionary<string, Extent>(StringComparer.Ordinal);

            internal Dictionary<string, Extent> Versions { get; } = new Dictionary<string, Extent>(StringComparer.Ordinal);

            internal Dictionary<string, string> Lost { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

            internal List<BackupObjectRecord> Entries { get; } = new List<BackupObjectRecord>();
        }

        #endregion
    }
}
