namespace PepperX.Core.Storage.Conversion
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Core.Storage.Format;

    /// <summary>
    /// Moves the files of the old Disk driver to storage nodes, offline. A row names the storage nodes only once its extent is there and was read
    /// back, so it can be stopped anywhere and started again. The old files are only read.
    /// </summary>
    public sealed class StorageConverter
    {
        /// <summary>
        /// Extents that are converted at a time.
        /// </summary>
        public int Parallelism
        {
            get
            {
                return _Parallelism;
            }
            set
            {
                _Parallelism = Math.Clamp(value, 1, 64);
            }
        }

        /// <summary>
        /// Called after every batch, with the report so far.
        /// </summary>
        public Action<ConversionReport>? Progressed { get; set; } = null;

        private const int _BatchRows = 256;
        private static readonly TimeSpan _ClearTime = TimeSpan.FromSeconds(60);
        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private readonly IMetadataDatabaseDriver _Db;
        private readonly IStorageConversionMethods _Rows;
        private readonly LegacyDiskReader _Old;
        private readonly DistributedExtentStorageDriver _New;
        private readonly ObjectDeleteService _Deletes;
        private int _Parallelism = 8;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Database.</param>
        /// <param name="old">Old files.</param>
        /// <param name="storage">Storage nodes.</param>
        /// <param name="deletes">Removes the objects that are given up.</param>
        public StorageConverter(IMetadataDatabaseDriver db, LegacyDiskReader old, DistributedExtentStorageDriver storage, ObjectDeleteService deletes)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Rows = db.StorageConversion ?? throw new InvalidOperationException("Only a PostgreSQL database has files to convert.");
            _Old = old ?? throw new ArgumentNullException(nameof(old));
            _New = storage ?? throw new ArgumentNullException(nameof(storage));
            _Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
        }

        /// <summary>
        /// Convert everything that is left.
        /// </summary>
        /// <param name="skipDamaged">True to remove objects whose file cannot be converted, false to leave them as they are and list them.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Report.</returns>
        public async Task<ConversionReport> ConvertAsync(bool skipDamaged, CancellationToken token = default)
        {
            ConversionReport report = new ConversionReport();
            await ForEachBatchAsync(report, (rows, ct) => ConvertFileAsync(rows, skipDamaged, report, ct), token).ConfigureAwait(false);
            await ConvertManifestsAsync(report, token).ConfigureAwait(false);
            await ConvertExportsAsync(report, token).ConfigureAwait(false);
            await ConvertPartsAsync(report, token).ConfigureAwait(false);
            await FindUnreferencedAsync(report, token).ConfigureAwait(false);
            // Last, so an interrupted run leaves a database that no controller accepts.
            if (report.Damaged.Count == 0 || skipDamaged) report.Extents += await _Rows.FinishWithoutFileAsync(token).ConfigureAwait(false);
            return report;
        }

        /// <summary>
        /// Read every old file that is left to convert, and change nothing.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Report.</returns>
        public async Task<ConversionReport> VerifyAsync(CancellationToken token = default)
        {
            ConversionReport report = new ConversionReport();
            await ForEachBatchAsync(report, async (rows, ct) =>
            {
                if (!rows.Exists(IsKept)) return;
                try
                {
                    Extent? text = rows.Find(row => row.ValueType == ValueTypeEnum.String && IsKept(row));
                    await using (ExtentPayloadStream payload = await _Old.OpenAsync(rows[0].StorageLocation, ct).ConfigureAwait(false))
                    {
                        string actual = Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(payload, ct).ConfigureAwait(false));
                        CheckDigest(actual, payload.Header.Sha256, text);
                        Count(report, rows.Count, payload.Header.SizeBytes);
                    }
                }
                catch (Exception ex) when (IsDamage(ex))
                {
                    AddDamaged(report, rows, ex.Message);
                }
            }, token).ConfigureAwait(false);
            await FindUnreferencedAsync(report, token).ConfigureAwait(false);
            return report;
        }

        private static bool IsKept(Extent row)
        {
            // What was being written or deleted when the controllers stopped is not kept: the janitor removes the rows.
            return row.State != ExtentStateEnum.Pending && row.State != ExtentStateEnum.Deleting;
        }

        private static bool IsDamage(Exception ex)
        {
            return ex is ExtentCorruptException || ex is FileNotFoundException || ex is DirectoryNotFoundException || ex is InvalidDataException || ex is EndOfStreamException || ex is System.Text.Json.JsonException;
        }

        private static void CheckDigest(string actual, string header, Extent? text)
        {
            if (!String.Equals(actual, header, StringComparison.OrdinalIgnoreCase)) throw new ExtentCorruptException("Its bytes do not have the SHA-256 in its header.");
            if (text != null && !String.Equals(actual, text.Sha256, StringComparison.OrdinalIgnoreCase)) throw new ExtentCorruptException("Its bytes do not have the SHA-256 in the database.");
        }

        private static void Count(ConversionReport report, long extents, long bytes)
        {
            lock (report)
            {
                report.Extents += extents;
                report.Bytes += bytes;
            }
        }

        private static void AddDamaged(ConversionReport report, IEnumerable<Extent> rows, string reason)
        {
            lock (report)
            {
                foreach (Extent row in rows.Where(IsKept)) report.Damaged.Add(new DamagedExtent(row, reason));
            }
        }

        private async Task ForEachBatchAsync(ConversionReport report, Func<List<Extent>, CancellationToken, Task> body, CancellationToken token)
        {
            ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _Parallelism, CancellationToken = token };
            string? after = null;
            while (true)
            {
                List<Extent> rows = await _Rows.ListAsync(after, _BatchRows, token).ConfigureAwait(false);
                if (rows.Count == 0) return;
                after = rows[rows.Count - 1].Id;
                // Several rows may share a file: a value that was restored from a backup, for one.
                await Parallel.ForEachAsync(rows.GroupBy(row => row.StorageLocation, StringComparer.Ordinal), options, async (file, ct) => await body(file.ToList(), ct).ConfigureAwait(false)).ConfigureAwait(false);
                Progressed?.Invoke(report);
            }
        }

        private async Task ConvertFileAsync(List<Extent> rows, bool skipDamaged, ConversionReport report, CancellationToken token)
        {
            string from = rows[0].StorageLocation;
            string to = LegacyDiskReader.ConvertLocation(from);
            List<string> ids = rows.ConvertAll(row => row.Id);
            if (rows.Exists(IsKept))
            {
                try
                {
                    Count(report, rows.Count, await CopyAsync(from, to, rows.Find(row => row.ValueType == ValueTypeEnum.String && IsKept(row)), token).ConfigureAwait(false));
                }
                catch (Exception ex) when (IsDamage(ex))
                {
                    await DealWithDamageAsync(rows, to, ex.Message, skipDamaged, report, token).ConfigureAwait(false);
                    return;
                }
            }
            await _Rows.FinishAsync(ids, to, token).ConfigureAwait(false);
        }

        private async Task<long> CopyAsync(string from, string to, Extent? text, CancellationToken token)
        {
            string extentId = LegacyDiskReader.ExtentIdOf(from);
            long bytes = 0;
            // Converted for another row, or by a run that was stopped before it could say so.
            if (!await _New.ExistsAsync(to, token).ConfigureAwait(false) || !await IsWholeAsync(to, token).ConfigureAwait(false))
            {
                await ClearAsync(extentId, to, token).ConfigureAwait(false);
                try
                {
                    bytes = await WriteAsync(from, to, extentId, text, token).ConfigureAwait(false);
                }
                catch (StorageUnavailableException)
                {
                    // A shard that a stopped run had just sent may have been kept after its row was given up.
                    await ClearAsync(extentId, to, token).ConfigureAwait(false);
                    await _New.RemoveLeftoversAsync(extentId, token).ConfigureAwait(false);
                    bytes = await WriteAsync(from, to, extentId, text, token).ConfigureAwait(false);
                }
                // Read back, because the old file may be deleted on the word of this tool.
                if (!await IsWholeAsync(to, token).ConfigureAwait(false))
                {
                    await _New.DeleteAsync(to, CancellationToken.None).ConfigureAwait(false);
                    // Not the old file's fault, so the run stops and can be started again.
                    throw new StorageUnavailableException("Extent " + extentId + " could not be read back from the storage nodes as it was written.");
                }
            }
            ExtentExpiryRecord? expiry = await _Old.ReadExpiryRecordAsync(from, token).ConfigureAwait(false);
            if (expiry != null && await _New.ReadExpiryRecordAsync(to, token).ConfigureAwait(false) == null) await _New.WriteExpiryRecordAsync(to, expiry, token).ConfigureAwait(false);
            return bytes;
        }

        private async Task<bool> IsWholeAsync(string location, CancellationToken token)
        {
            try
            {
                await using (ExtentPayloadStream check = await _New.OpenReadAsync(location, true, token).ConfigureAwait(false))
                {
                    return true;
                }
            }
            catch (Exception ex) when (IsDamage(ex))
            {
                return false;
            }
        }

        private async Task<long> WriteAsync(string from, string to, string extentId, Extent? text, CancellationToken token)
        {
            await using (ExtentPayloadStream payload = await _Old.OpenAsync(from, token).ConfigureAwait(false))
            {
                string expected = payload.Header.Sha256;
                ExtentHeader header = payload.Header;
                // The two differ only in a file that was renamed by hand, and the location says which extent the row means.
                header.ExtentId = extentId;
                ExtentWriteResult written = await _New.WriteAsync(header, payload, token).ConfigureAwait(false);
                try
                {
                    CheckDigest(written.Sha256, expected, text);
                }
                catch (ExtentCorruptException)
                {
                    await _New.DeleteAsync(to, CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
                return written.SizeBytes;
            }
        }

        /// <summary>
        /// Remove what a run that was stopped left of an extent. Its files have the names that the next write uses.
        /// </summary>
        private async Task ClearAsync(string extentId, string to, CancellationToken token)
        {
            Stopwatch waited = Stopwatch.StartNew();
            while ((await _Db.Shards!.ReadAsync(new string[] { extentId }, token, true).ConfigureAwait(false)).Count > 0)
            {
                if (waited.Elapsed > _ClearTime) throw new StorageUnavailableException("What an earlier run left of extent " + extentId + " cannot be removed: its storage node does not answer.");
                await _New.DeleteAsync(to, token).ConfigureAwait(false);
                if (await _New.DeleteDueShardsAsync(token).ConfigureAwait(false) == 0) await Task.Delay(50, token).ConfigureAwait(false);
            }
        }

        private async Task DealWithDamageAsync(List<Extent> rows, string to, string reason, bool skipDamaged, ConversionReport report, CancellationToken token)
        {
            List<Extent> lost = new List<Extent>();
            foreach (Extent row in rows)
            {
                // The value of a hash, a list, and so on is in the database. Only its snapshot was in the file, and it is written anew.
                bool isInDatabase = row.ValueType != ValueTypeEnum.String && !row.HasMetadataObject && (row.State == ExtentStateEnum.Active || row.State == ExtentStateEnum.Noncurrent);
                if (isInDatabase)
                {
                    await _Rows.ForgetSnapshotAsync(row.Id, token).ConfigureAwait(false);
                    Count(report, 1, 0);
                }
                else if (row.State != ExtentStateEnum.Snapshot || !await ForgetSnapshotAsync(row, to, report, token).ConfigureAwait(false)) lost.Add(row);
            }
            AddDamaged(report, lost, reason);
            if (!skipDamaged) return;
            foreach (Extent row in lost)
            {
                if (row.State == ExtentStateEnum.Active || row.State == ExtentStateEnum.Noncurrent)
                {
                    Container? container = await _Db.Containers.ReadByIdAsync(row.ContainerId, token).ConfigureAwait(false);
                    if (container != null && container.IsVersioned) await _Deletes.DeleteVersionAsync(container.Name, row.Key, row.VersionId, token).ConfigureAwait(false);
                    else if (container != null) await _Deletes.DeleteAsync(container.Name, row.Key, token).ConfigureAwait(false);
                }
            }
            // What is left of them is for the janitor, and for backups, whose restore says which objects are missing.
            await _Rows.FinishAsync(lost.ConvertAll(row => row.Id), to, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The row of a snapshot itself. It is no loss when the database has the value and no backup needs this state of it.
        /// </summary>
        private async Task<bool> ForgetSnapshotAsync(Extent snapshot, string to, ConversionReport report, CancellationToken token)
        {
            Extent? live = String.IsNullOrEmpty(snapshot.SourceExtentId) ? null : await _Db.Extents.ReadByIdAsync(snapshot.SourceExtentId, token).ConfigureAwait(false);
            if (live == null || live.HasMetadataObject || (live.State != ExtentStateEnum.Active && live.State != ExtentStateEnum.Noncurrent)) return false;
            if (await _Rows.IsInBackupAsync(snapshot.Id, token).ConfigureAwait(false)) return false;
            // The next snapshot of the value gives this row up.
            await _Rows.ForgetSnapshotAsync(live.Id, token).ConfigureAwait(false);
            await _Rows.FinishAsync(new string[] { snapshot.Id }, to, token).ConfigureAwait(false);
            Count(report, 1, 0);
            return true;
        }

        private async Task ConvertManifestsAsync(ConversionReport report, CancellationToken token)
        {
            foreach (ContainerManifest manifest in await _Old.ReadContainerManifestsAsync(token).ConfigureAwait(false))
            {
                if (await _New.ReadContainerManifestAsync(manifest.Id, token).ConfigureAwait(false) == null) await _New.WriteContainerManifestAsync(manifest, token).ConfigureAwait(false);
            }
            foreach (FunctionLibraryManifest manifest in await _Old.ReadFunctionManifestsAsync(token).ConfigureAwait(false))
            {
                if (await _New.ReadFunctionManifestAsync(manifest.Scope, token).ConfigureAwait(false) == null) await _New.WriteFunctionManifestAsync(manifest, token).ConfigureAwait(false);
            }
        }

        private async Task ConvertExportsAsync(ConversionReport report, CancellationToken token)
        {
            foreach (string id in _Old.ListBackupExports())
            {
                await using (Stream? present = await _New.OpenBackupExportAsync(id, token).ConfigureAwait(false))
                {
                    if (present != null) continue;
                }
                try
                {
                    BackupExport export;
                    await using (Stream stream = _Old.OpenBackupExport(id))
                    using (MemoryStream json = new MemoryStream())
                    {
                        await stream.CopyToAsync(json, token).ConfigureAwait(false);
                        export = _Serializer.DeserializeJson<BackupExport>(json.ToArray());
                    }
                    // An export names the place of each file.
                    foreach (BackupObjectRecord record in export.Objects)
                    {
                        if (!String.IsNullOrEmpty(record.StorageLocation)) record.StorageLocation = LegacyDiskReader.ConvertLocation(record.StorageLocation);
                        record.StorageDriver = StorageDriverTypeEnum.Distributed;
                    }
                    if (!String.IsNullOrEmpty(export.Backup.ExportLocation)) export.Backup.ExportLocation = "backups/" + id;
                    using (MemoryStream json = new MemoryStream(Encoding.UTF8.GetBytes(_Serializer.SerializeJson(export, false) ?? "{}"), false))
                    {
                        await _New.WriteBackupExportAsync(id, json, token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (IsDamage(ex))
                {
                    report.Problems.Add("The export of backup " + id + " cannot be converted, so the backup cannot be restored: " + ex.Message);
                }
            }
        }

        private async Task ConvertPartsAsync(ConversionReport report, CancellationToken token)
        {
            foreach (LegacyPart part in await _Rows.ListPartsAsync(token).ConfigureAwait(false))
            {
                try
                {
                    await using (Stream stream = _Old.OpenFile(part.Location))
                    {
                        MultipartStageResult staged = await _New.WritePartAsync(part.UploadId, part.PartNumber, stream, token).ConfigureAwait(false);
                        if (!String.Equals(staged.Sha256, part.Sha256, StringComparison.OrdinalIgnoreCase)) throw new ExtentCorruptException("its bytes do not have the SHA-256 in the database");
                        await _Rows.FinishPartAsync(part.Id, staged.Location, token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (IsDamage(ex))
                {
                    report.Problems.Add("Part " + part.PartNumber + " of upload " + part.UploadId + " cannot be converted, and its client has to send it again: " + ex.Message);
                }
            }
        }

        private async Task FindUnreferencedAsync(ConversionReport report, CancellationToken token)
        {
            foreach (string[] batch in _Old.ListExtents().Chunk(1000))
            {
                HashSet<string> known = await _Rows.FindKnownAsync(batch.Select(LegacyDiskReader.ExtentIdOf).ToList(), token).ConfigureAwait(false);
                report.Unreferenced.AddRange(batch.Where(location => !known.Contains(LegacyDiskReader.ExtentIdOf(location))));
            }
        }
    }
}
