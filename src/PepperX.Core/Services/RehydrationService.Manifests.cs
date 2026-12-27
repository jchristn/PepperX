namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Storage.Manifest;

    /// <summary>
    /// The manifest step of a rebuild (archive/FILE_PROTOCOLS_PLAN.md FP1.5, docs/MULTIPROTOCOL_STORAGE_LAYOUT.md 8.5):
    /// object versions that extent headers cannot describe (inline content, piece lists, attribute changes) come back from
    /// the manifest records, with their object IDs; data extents only a record places are set aside during the scan and
    /// restored with the versions that name them. For each version row the record with the highest change counter wins;
    /// between a record and the extent header of the same object the higher change counter wins.
    /// </summary>
    public sealed partial class RehydrationService
    {
        #region Private-Methods

        /// <summary>
        /// The key each version row has now, from the queued records and the segments, read before the scan of the extent files. A
        /// file's header has the key the object had when the file was written. An object that took another key since is restored
        /// under that one at once, so it does not compete for its old key with an object that was written there afterwards.
        /// </summary>
        private async Task ReadRecordedKeysAsync(RehydrationReport report, CancellationToken token)
        {
            _RecordedKeys.Clear();
            ManifestState state = await ReadManifestStateAsync(true, report, false, token).ConfigureAwait(false);
            foreach (ManifestRecord record in state.Keys.Values)
            {
                if (!String.IsNullOrEmpty(record.VersionRowId)) _RecordedKeys[record.VersionRowId] = RedisKeyCodec.FromBase64(record.KeyBase64!);
                // A row restored from a backup shares the file of the object's earlier row, whose ID the header has.
                if (!String.IsNullOrEmpty(record.FileExtentId)
                    && !(state.Releases.TryGetValue(record.ObjectId, out ManifestRecord? gone) && gone.Deleted && gone.ChangeCounter >= record.ChangeCounter)) _RecordedKeys[SharedFile(record.FileExtentId, record.ContainerId, record.ObjectId)] = RedisKeyCodec.FromBase64(record.KeyBase64!);
            }
        }

        // The header of a file with the key its object has now.
        private void ApplyRecordedKey(ExtentHeader header, RehydrationReport report)
        {
            if (header.ValueType != ValueTypeEnum.String) return;
            string? key;
            if (!_RecordedKeys.TryGetValue(header.ExtentId, out key) && !_RecordedKeys.TryGetValue(SharedFile(header.ExtentId, header.ContainerId, header.ObjectId), out key)) return;
            if (String.Equals(header.Key, key, StringComparison.Ordinal)) return;
            header.Key = key;
            report.ManifestRenamesApplied++;
        }

        // Another object may share the file as well (a restore under another key), so the object is part of the name.
        private static string SharedFile(string fileExtentId, string containerId, long objectId)
        {
            return fileExtentId + "|" + containerId + "|" + objectId;
        }

        private async Task<ManifestState> ReadManifestStateAsync(bool mutate, RehydrationReport report, bool count, CancellationToken token)
        {
            // FP1.9: records still queued are newer than every segment. They are read before the segments, so a record that a
            // writer moves from the queue to a segment meanwhile is seen in one or the other (both is harmless).
            List<ManifestRecord> queued = mutate && _Db.Manifests != null
                ? await _Db.Manifests.ReadQueuedAsync(null, token).ConfigureAwait(false)
                : new List<ManifestRecord>();
            IReadOnlyList<ManifestSegment> segments = await _Storage.ReadObjectManifestsAsync(count ? report.Drift : new List<string>(), token).ConfigureAwait(false);
            if (count) report.ManifestSegmentsRead += segments.Count;

            List<ManifestSegment> ordered = new List<ManifestSegment>(segments);
            ordered.Sort((a, b) => a.Segment.CompareTo(b.Segment));
            ManifestState state = new ManifestState();
            foreach (ManifestSegment segment in ordered)
            {
                state.HighestSegment = segment.Segment;
                foreach (ManifestRecord record in segment.Records) state.Absorb(record);
            }
            foreach (ManifestRecord record in queued) state.Absorb(record);
            return state;
        }

        private async Task<ManifestState> RestoreManifestsAsync(Dictionary<string, RehydrationVersionFile> dataFiles, Dictionary<string, bool> versioned, bool mutate, RehydrationReport report,
            Dictionary<string, long> targetCount, Dictionary<string, long> targetBytes, HashSet<string> counted, CancellationToken token)
        {
            HashSet<string> usedData = new HashSet<string>(StringComparer.Ordinal);
            ManifestState state = await ReadManifestStateAsync(mutate, report, true, token).ConfigureAwait(false);
            if (mutate && _Db.Manifests != null) await _Db.Manifests.AdvanceSegmentsAsync(state.HighestSegment, token).ConfigureAwait(false);
            Dictionary<string, ManifestRecord> versions = state.Versions;
            Dictionary<long, ManifestRecord> releases = state.Releases;
            HashSet<string> purged = state.Purged;

            Dictionary<long, List<ManifestRecord>> byObject = new Dictionary<long, List<ManifestRecord>>();
            foreach (ManifestRecord record in versions.Values)
            {
                if (purged.Contains(record.VersionRowId!)) continue;
                List<ManifestRecord>? list;
                if (!byObject.TryGetValue(record.ObjectId, out list))
                {
                    list = new List<ManifestRecord>();
                    byObject[record.ObjectId] = list;
                }
                list.Add(record);
            }

            foreach (KeyValuePair<long, List<ManifestRecord>> entry in byObject)
            {
                token.ThrowIfCancellationRequested();
                List<ManifestRecord> list = entry.Value;
                list.Sort((a, b) => a.ChangeCounter.CompareTo(b.ChangeCounter));
                ManifestRecord top = list[list.Count - 1];
                string containerId = top.ContainerId;
                string key = RedisKeyCodec.FromBase64(top.KeyBase64!);
                if (await _Db.Containers.ReadByIdAsync(containerId, token).ConfigureAwait(false) == null)
                {
                    report.Drift.Add("Manifest records name container " + containerId + ", which has no manifest; object " + entry.Key + " is not restored.");
                    continue;
                }
                bool isVersioned = await IsVersionedAsync(containerId, versioned, token).ConfigureAwait(false);
                Extent? headerRow = await _Db.Extents.ReadActiveAsync(containerId, key, token).ConfigureAwait(false);

                // The object may have another key since its record, and its old key may be another object's by now. A version that
                // this one replaced (an older file at the key that no record gives to another object) still gives way to it there.
                string finalKey = RedisKeyCodec.FromBase64(state.Keys[top.VersionRowId!].KeyBase64!);
                if (!isVersioned && !String.Equals(finalKey, key, StringComparison.Ordinal))
                {
                    bool another = headerRow != null && headerRow.ObjectId != entry.Key && (headerRow.CreatedUtc > top.CreatedUtc
                        || (state.Keys.TryGetValue(headerRow.Id, out ManifestRecord? placed) && placed.ObjectId != entry.Key));
                    if (headerRow == null || another)
                    {
                        key = finalKey;
                        headerRow = await _Db.Extents.ReadActiveAsync(containerId, key, token).ConfigureAwait(false);
                    }
                }
                ManifestRecord? release;
                releases.TryGetValue(entry.Key, out release);

                // The extent header of the same object competes by change counter; another object's by time.
                long headerCounter = -1;
                if (headerRow != null)
                {
                    if (headerRow.ObjectId == entry.Key) headerCounter = headerRow.Version;
                    else if (headerRow.CreatedUtc > top.CreatedUtc) headerCounter = Int64.MaxValue;
                }
                long releaseCounter = release?.ChangeCounter ?? -1;
                bool topCurrent = top.ChangeCounter > headerCounter && top.ChangeCounter > releaseCounter;

                foreach (ManifestRecord record in list)
                {
                    bool current = topCurrent && ReferenceEquals(record, top);
                    if (!current && !isVersioned) continue;
                    Extent? present = await _Db.Extents.ReadByIdAsync(record.VersionRowId!, token).ConfigureAwait(false);
                    if (present == null && record.ContentForm == ContentFormEnum.Extent && !String.IsNullOrEmpty(record.FileExtentId)
                        && !String.Equals(record.FileExtentId, record.VersionRowId, StringComparison.Ordinal))
                    {
                        // Restored from a backup, the version shares the file of an earlier row, and the header brought it back with that row's ID.
                        present = await _Db.Extents.ReadByIdAsync(record.FileExtentId, token).ConfigureAwait(false);
                        if (present == null || present.State == ExtentStateEnum.Piece || !String.Equals(present.ContainerId, record.ContainerId, StringComparison.Ordinal))
                        {
                            report.Drift.Add("Object version " + record.VersionRowId + " (" + RedisKeyCodec.Display(key) + ") has its content in extent " + record.FileExtentId + ", which was not restored; neither is the version.");
                            continue;
                        }
                    }
                    if (present != null)
                    {
                        // An attribute change to a version its header restored: the record knows the newer attributes.
                        if (record.ChangeCounter > present.Version)
                        {
                            if (!mutate) report.Drift.Add("Object version " + present.Id + " (" + RedisKeyCodec.Display(key) + ") has attributes a manifest record changed.");
                            else if (await _Db.Manifests!.ApplyAttributesAsync(present.Id, record.Posix, record.ChangeCounter, token).ConfigureAwait(false)) report.ManifestVersionsRestored++;
                        }
                        continue;
                    }
                    if (mutate && await DeletedSinceAsync(record, token).ConfigureAwait(false)) continue;
                    Extent row = ToRow(record, key);
                    List<Extent> data = new List<Extent>();
                    if (!await CollectPiecesAsync(record, row, dataFiles, usedData, data, report, token).ConfigureAwait(false)) continue;
                    if (!mutate)
                    {
                        report.Drift.Add("Object version " + record.VersionRowId + " (" + RedisKeyCodec.Display(key) + ") is described by a manifest record and missing from the database.");
                        continue;
                    }

                    Extent? replaced = await _Db.Manifests!.RestoreVersionAsync(row, data, current, isVersioned, token).ConfigureAwait(false);
                    report.ManifestVersionsRestored++;
                    report.RowsAdded++;
                    if (current && !String.Equals(top.KeyBase64, RedisKeyCodec.ToBase64(key), StringComparison.Ordinal)) report.ManifestRenamesApplied++;
                    _RestoredRows.Add(row.Id);
                    if (current)
                    {
                        if (headerRow != null && counted.Remove(headerRow.Id))
                        {
                            targetCount[containerId] -= 1;
                            targetBytes[containerId] -= headerRow.SizeBytes;
                        }
                        if (!targetCount.ContainsKey(containerId)) { targetCount[containerId] = 0; targetBytes[containerId] = 0; }
                        targetCount[containerId] += 1;
                        targetBytes[containerId] += row.SizeBytes;
                        counted.Add(row.Id);
                    }
                    if (replaced != null) await _Reclaimer.ReclaimAsync(replaced, token).ConfigureAwait(false);
                }

                // A delete the manifest saw after the header's version: the header's object is not brought back.
                if (!topCurrent && mutate && release != null && release.Deleted && headerRow != null && headerRow.ObjectId == entry.Key && releaseCounter >= headerRow.Version)
                {
                    Extent? tomb = await _Db.Extents.MarkDeletingAsync(containerId, key, token).ConfigureAwait(false);
                    if (tomb != null)
                    {
                        if (counted.Remove(tomb.Id))
                        {
                            targetCount[containerId] -= 1;
                            targetBytes[containerId] -= tomb.SizeBytes;
                        }
                        report.RowsRemoved++;
                        await _Reclaimer.ReclaimAsync(tomb, token).ConfigureAwait(false);
                    }
                }
            }

            foreach (KeyValuePair<string, RehydrationVersionFile> file in dataFiles)
            {
                if (!usedData.Contains(file.Key)) AddUnreferenced(report, file.Value.Location, file.Value.Header.SizeBytes);
            }
            return state;
        }

        /// <summary>
        /// FP3.12: an object renamed after the record or header that restored it takes the key of its last rename. Runs after object
        /// IDs are made unique: a rename record names the version row it was queued for, which finds the object even when its header
        /// carried no object ID. A record whose row is no longer the current one is passed over (a later version knows its key).
        /// </summary>
        private async Task ApplyManifestRenamesAsync(IEnumerable<ManifestRecord> renames, bool mutate, RehydrationReport report, CancellationToken token)
        {
            foreach (ManifestRecord rename in renames)
            {
                token.ThrowIfCancellationRequested();
                if (String.IsNullOrEmpty(rename.KeyBase64)) continue;
                string key = RedisKeyCodec.FromBase64(rename.KeyBase64);
                Extent? current;
                if (!String.IsNullOrEmpty(rename.VersionRowId))
                {
                    current = await _Db.Extents.ReadByIdAsync(rename.VersionRowId, token).ConfigureAwait(false);
                    if (current == null || current.State != ExtentStateEnum.Active) continue;
                }
                else
                {
                    current = await _Db.Extents.ReadCurrentByObjectIdAsync(rename.ObjectId, token).ConfigureAwait(false);
                    if (current == null) continue;
                }
                if (!String.Equals(current.ContainerId, rename.ContainerId, StringComparison.Ordinal)) continue;
                if (String.Equals(current.Key, key, StringComparison.Ordinal)) continue;
                if (!mutate)
                {
                    report.Drift.Add("Object " + current.ObjectId + " (" + RedisKeyCodec.Display(current.Key) + ") was renamed to " + RedisKeyCodec.Display(key) + " by a manifest record.");
                    continue;
                }
                if (await _Db.Manifests!.ApplyRenameAsync(rename.ContainerId, current.ObjectId, key, token).ConfigureAwait(false)) report.ManifestRenamesApplied++;
                else report.Drift.Add("Object " + current.ObjectId + " was renamed to " + RedisKeyCodec.Display(key) + " by a manifest record, but another object holds that key; it keeps " + RedisKeyCodec.Display(current.Key) + ".");
            }
        }

        /// <summary>
        /// FP4.10: give every hard-linked file this run restored exactly the names of its last <c>Links</c> record. Runs after the
        /// renames, so the file is under one of them already. A name another object holds is left to that object and reported. A file
        /// the database already had keeps the names the database gives it, and names the manifests have beyond those are reported.
        /// </summary>
        private async Task ApplyManifestLinksAsync(IEnumerable<ManifestRecord> records, bool mutate, RehydrationReport report, CancellationToken token)
        {
            if (_Db.Namespace == null || _Db.Manifests == null) return;
            foreach (ManifestRecord links in records)
            {
                token.ThrowIfCancellationRequested();
                Extent? current = String.IsNullOrEmpty(links.VersionRowId) ? null : await _Db.Extents.ReadByIdAsync(links.VersionRowId, token).ConfigureAwait(false);
                if (current == null || current.State != ExtentStateEnum.Active)
                {
                    // Written again since the record: the version that is current now has the object's ID, unless this run made the ID up.
                    current = await _Db.Extents.ReadCurrentByObjectIdAsync(links.ObjectId, token).ConfigureAwait(false);
                    if (current == null || _AllocatedObjectIds.Contains(current.Id)) continue;
                }
                if (!String.Equals(current.ContainerId, links.ContainerId, StringComparison.Ordinal)) continue;

                List<string> has = await _Db.Namespace.NamesOfAsync(current.ContainerId, current.ObjectId, token).ConfigureAwait(false);
                if (has.Count == 0) continue;
                HashSet<string> held = new HashSet<string>(has, StringComparer.Ordinal);
                HashSet<string> recorded = new HashSet<string>(StringComparer.Ordinal);
                foreach (string name in links.NamesBase64!) recorded.Add(RedisKeyCodec.FromBase64(name));

                bool restored = mutate && _RestoredRows.Contains(current.Id);
                string linkTo = has[0];
                foreach (string name in recorded)
                {
                    if (held.Contains(name)) continue;
                    if (!restored)
                    {
                        report.Drift.Add("Object " + current.ObjectId + " (" + RedisKeyCodec.Display(current.Key) + ") has the name " + RedisKeyCodec.Display(name) + " (a hard link) in the manifests and not in the database; the database is kept as it is.");
                        continue;
                    }
                    try
                    {
                        await _Db.Namespace.LinkAsync(current.ContainerId, linkTo, name, null, token).ConfigureAwait(false);
                        held.Add(name);
                        report.HardLinksRestored++;
                    }
                    catch (PepperX.Core.Exceptions.PepperXException ex)
                    {
                        report.Drift.Add("Object " + current.ObjectId + " (" + RedisKeyCodec.Display(current.Key) + ") did not get its name " + RedisKeyCodec.Display(name) + " (a hard link) back: " + ex.Message);
                    }
                }
                if (!restored) continue;
                foreach (string name in has)
                {
                    // The file's header has a name that was removed since; the object has others now.
                    if (!recorded.Contains(name)) await _Db.Namespace.UnlinkNameAsync(current.ContainerId, name, token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// FP1.9: whether a purge of the version's row was queued after the repair read the queue. A row is missing from a
        /// live database only once it is destroyed, and destroying a manifested row queues its purge in the same
        /// transaction, so this check just before a missing version is put back closes the window.
        /// </summary>
        private async Task<bool> DeletedSinceAsync(ManifestRecord record, CancellationToken token)
        {
            if (_Db.Manifests == null) return false;
            foreach (ManifestRecord later in await _Db.Manifests.ReadQueuedAsync(record.ObjectId, token).ConfigureAwait(false))
            {
                if (later.Kind == ManifestRecordKindEnum.Purge && String.Equals(later.VersionRowId, record.VersionRowId, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        // The rows the pieces of a record name: data extents set aside by the scan, rows the database has, or an earlier
        // version's file that lost to a newer one in the scan (kept as Retained). False when a piece's bytes are gone.
        private async Task<bool> CollectPiecesAsync(ManifestRecord record, Extent row, Dictionary<string, RehydrationVersionFile> dataFiles, HashSet<string> usedData,
            List<Extent> data, RehydrationReport report, CancellationToken token)
        {
            if (record.Pieces == null) return true;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (ManifestPiece piece in record.Pieces)
            {
                if (!seen.Add(piece.ExtentId)) continue;
                RehydrationVersionFile? file;
                if (dataFiles.TryGetValue(piece.ExtentId, out file))
                {
                    Extent dataRow = BuildExtent(file.Header, file.Location);
                    dataRow.State = ExtentStateEnum.Piece;
                    data.Add(dataRow);
                    usedData.Add(piece.ExtentId);
                    continue;
                }
                if (await _Db.Extents.ReadByIdAsync(piece.ExtentId, token).ConfigureAwait(false) != null) continue;

                string? location = _Storage.ResolveLocation(record.ContainerId, piece.ExtentId);
                ExtentHeader? header = null;
                if (location != null)
                {
                    try
                    {
                        header = await _Storage.ReadHeaderAsync(location, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is System.IO.FileNotFoundException || ex is PepperX.Core.Exceptions.StorageUnavailableException || ex is PepperX.Core.Exceptions.ExtentCorruptException)
                    {
                        header = null;
                    }
                }
                if (header == null || location == null)
                {
                    report.Drift.Add("Object version " + record.VersionRowId + " (" + RedisKeyCodec.Display(row.Key) + ") names extent " + piece.ExtentId + ", which is not in storage; it is not restored.");
                    return false;
                }
                Extent retained = BuildExtent(header, location.StartsWith('/') ? header.ContainerId + location : location);
                retained.State = ExtentStateEnum.Retained;
                data.Add(retained);
                report.UnreferencedExtentIds.Remove(piece.ExtentId);
            }
            return true;
        }

        private Extent ToRow(ManifestRecord record, string key)
        {
            Extent row = new Extent
            {
                Id = record.VersionRowId!,
                ContainerId = record.ContainerId,
                Key = key,
                State = ExtentStateEnum.Active,
                SizeBytes = record.SizeBytes,
                Sha256 = record.Sha256 ?? String.Empty,
                Md5 = record.Md5,
                Etag = record.Etag,
                ContentType = record.ContentType,
                StorageDriver = _Storage.Type,
                StorageLocation = String.Empty,
                Labels = record.Labels != null ? new List<string>(record.Labels) : new List<string>(),
                Tags = record.Tags != null ? new Dictionary<string, string>(record.Tags) : new Dictionary<string, string>(),
                CreatedUtc = record.CreatedUtc,
                LastUpdateUtc = DateTime.UtcNow,
                ExpiresUtc = record.ExpiresUtc,
                ValueType = ValueTypeEnum.String,
                Version = record.ChangeCounter,
                VersionId = record.VersionId ?? Constants.NullVersionId,
                Attributes = ObjectAttributes.CloneOrNull(record.Attributes),
                ObjectId = record.ObjectId,
                ContentForm = record.ContentForm,
                InlineContent = record.InlineBase64 != null ? Convert.FromBase64String(record.InlineBase64) : null,
                HasMetadataObject = record.MetadataObjectBase64 != null,
                MetadataObjectJson = record.MetadataObjectBase64 != null ? Convert.FromBase64String(record.MetadataObjectBase64) : null,
                Posix = PosixAttributes.CloneOrNull(record.Posix),
                PosixExplicit = true,
                Manifested = true
            };
            if (record.Pieces != null)
            {
                List<ContentPiece> pieces = new List<ContentPiece>(record.Pieces.Count);
                foreach (ManifestPiece piece in record.Pieces) pieces.Add(piece.ToContentPiece());
                row.CommitPieces = pieces;
            }
            return row;
        }

        #endregion
    }
}
