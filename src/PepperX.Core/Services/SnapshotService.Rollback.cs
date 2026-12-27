namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;

    /// <summary>
    /// Rollbacks and restores of snapshots as jobs (archive/FILE_PROTOCOLS_PLAN.md FP27.8). Each object is saved with the job's cursor and
    /// counts in its own transaction, so the controller that takes over a stopped one's job goes on after the last of them.
    /// </summary>
    public sealed partial class SnapshotService
    {
        #region Private-Members

        private const int _RollbackPageSize = 1000;

        #endregion

        #region Private-Methods-Rollback

        private async Task<SnapshotRollbackResult> RollbackCoreAsync(string containerName, string nameOrId, SnapshotRollbackRequest? request, bool dryRun, CancellationToken token)
        {
            ISnapshotMethods methods = Require();
            request ??= new SnapshotRollbackRequest();
            long ts = Stopwatch.GetTimestamp();
            Container container = await _Containers.RequireAsync(containerName, token).ConfigureAwait(false);
            SnapshotUse use = await UseAsync(containerName, nameOrId, token).ConfigureAwait(false);
            Task<Job> run;
            try
            {
                Snapshot snapshot = use.Snapshot;
                if (!String.Equals(snapshot.ContainerId, container.Id, StringComparison.Ordinal))
                {
                    throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Snapshot '" + snapshot.Name + "' was taken of an earlier container named '" + containerName
                        + "'; restore it into this one with POST .../restore instead.");
                }

                SnapshotRollbackResult result = new SnapshotRollbackResult { ContainerName = container.Name, SnapshotId = snapshot.Id, DryRun = dryRun };
                if (dryRun)
                {
                    result.Changes = new List<SnapshotRollbackChange>();
                    await PreviewAsync(methods, container, snapshot, result, token).ConfigureAwait(false);
                    result.DurationMs = Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
                    return result;
                }

                // The same rollback, asked for again while its job is open (its controller stopped, or its caller gave up): that job
                // is waited for, with the safety snapshot it has. A failed one ends here; the container may have changed since.
                string purpose = container.Id + "/" + snapshot.Id;
                Job? open = await _Db.Jobs!.ReadOpenAsync(JobKinds.SnapshotRollback, purpose, token).ConfigureAwait(false);
                if (open != null && open.State == JobStateEnum.Failed)
                {
                    await _Db.Jobs.CancelAsync(open.Id, false, token).ConfigureAwait(false);
                    open = null;
                }
                JobCreateResult job;
                if (open != null)
                {
                    job = new JobCreateResult { Job = open, Created = false };
                }
                else
                {
                    if (request.PreserveCurrent)
                    {
                        SnapshotCreateRequest safety = new SnapshotCreateRequest
                        {
                            Name = String.IsNullOrWhiteSpace(request.SafetySnapshotName) ? DefaultName("pre-rollback") : request.SafetySnapshotName,
                            Description = "Taken before rolling back to snapshot '" + snapshot.Name + "' (" + snapshot.Id + ")."
                        };
                        Snapshot taken = await CreateAsync(container.Name, safety, SnapshotKindEnum.Safety, null, token).ConfigureAwait(false);
                        result.SafetySnapshotId = taken.Id;
                        result.SafetySnapshotName = taken.Name;
                    }
                    JobCreate create = new JobCreate
                    {
                        Kind = JobKinds.SnapshotRollback,
                        PurposeKey = purpose,
                        ContainerId = container.Id,
                        Unit = "keys",
                        Payload = new JsonObject { ["Container"] = container.Name, ["SnapshotId"] = snapshot.Id, ["Snapshot"] = snapshot.Name, [_ResultField] = JsonSerializer.SerializeToNode(result) }
                    };
                    await _Jobs.PrepareRunAsync(create).ConfigureAwait(false);
                    job = await _Db.Jobs.CreateAsync(create, token).ConfigureAwait(false);
                }
                // From here on the job goes on when the caller gives up: a container left half rolled back is worse than one that
                // finishes unwatched.
                run = StartHeld(job, _RollbackJobs, use);
            }
            finally
            {
                if (!use.Handed) await use.DisposeAsync().ConfigureAwait(false);
            }

            SnapshotRollbackResult done = RollbackResultOf(await run.ConfigureAwait(false), true);
            done.DurationMs = Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
            return done;
        }

        private async Task PreviewAsync(ISnapshotMethods methods, Container container, Snapshot snapshot, SnapshotRollbackResult result, CancellationToken token)
        {
            DateTime now = DateTime.UtcNow;
            string? after = null;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                EnumerationResult<Extent> live = await LivePageAsync(container, after, _RollbackPageSize, token).ConfigureAwait(false);
                if (live.Objects.Count == 0) break;
                foreach (Extent gone in await NotHeldAsync(methods, container, snapshot, live.Objects, now, token).ConfigureAwait(false))
                {
                    result.KeysDeleted++;
                    AddChange(result, gone.Key, SnapshotRollbackChangeEnum.Delete);
                }
                after = live.Objects[live.Objects.Count - 1].Key;
                if (live.EndOfResults) break;
            }

            HardLinkRestorer links = new HardLinkRestorer(_Db, _Deletes, container);
            string? afterKey = null;
            long afterSeq = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                List<BackupObjectRecord> batch = await methods.ReadEntriesBatchAsync(snapshot.Id, null, afterKey, afterSeq, _Settings.CloneCopyBatchSize, token).ConfigureAwait(false);
                await RequireStillThereAsync(methods, snapshot, token).ConfigureAwait(false);
                if (batch.Count == 0) break;
                foreach (BackupObjectRecord record in batch)
                {
                    if (record.State != ExtentStateEnum.Active || record.IsDeleteMarker) continue;
                    if (IsExpired(record, now))
                    {
                        result.ExpiredSkipped++;
                        continue;
                    }
                    try
                    {
                        string? source = await links.SourceOfAsync(record, token).ConfigureAwait(false);
                        if (await IsAsHeldAsync(links, container, record, source, token).ConfigureAwait(false))
                        {
                            result.KeysUnchanged++;
                        }
                        else
                        {
                            AddChange(result, record.Key, SnapshotRollbackChangeEnum.Restore);
                            result.KeysRestored++;
                        }
                        links.Restored(record);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        result.Failed++;
                        Warn(result.Warnings, "Key '" + RedisKeyCodec.Display(record.Key) + "' could not be restored: " + ex.Message);
                    }
                }
                BackupObjectRecord last = batch[batch.Count - 1];
                afterKey = last.Key;
                afterSeq = last.VersionSequence;
                if (batch.Count < _Settings.CloneCopyBatchSize) break;
            }
        }

        // Steps: the live keys the snapshot does not hold are deleted, then the snapshot's current objects are restored where the
        // live value differs, each in batches.
        private async Task<JobStepResult> RunRollbackStepAsync(JobStepContext context, CancellationToken token)
        {
            ISnapshotMethods methods = RequireMethods();
            try
            {
                ApplyState<SnapshotRollbackResult> run = context.State as ApplyState<SnapshotRollbackResult>
                    ?? await ReadApplyAsync(context.Job, RollbackResultOf(context.Job, false), token).ConfigureAwait(false);
                context.State = run;
                ApplyCursor cursor = ApplyCursor.Decode(context.Cursor);
                switch (cursor.Phase)
                {
                    case ApplyCursor.Delete:
                        return await DeleteBatchAsync(context, methods, run, cursor, token).ConfigureAwait(false);
                    case ApplyCursor.Restore:
                        return await RollbackBatchAsync(context, methods, run, cursor, token).ConfigureAwait(false);
                    default:
                        await context.CheckpointAsync("rollback-applied").ConfigureAwait(false);
                        await RequireContainerStillThereAsync(run.Target).ConfigureAwait(false);
                        SnapshotRollbackResult result = RollbackResultOf(context.Job, true);
                        JobStepResult done = JobStepResult.Done(0);
                        done.Payload = run.Payload(context.Job, result);
                        _Logging?.Info(_Header + "rolled container '" + run.Target.Name + "' back to snapshot " + run.Snapshot.Id + ": " + result.KeysRestored + " restored, "
                            + result.KeysDeleted + " deleted, " + result.KeysUnchanged + " unchanged, " + result.Failed + " failed");
                        Publish(ObjectEventTypeEnum.SnapshotRolledBack, run.Target.Id, run.Target.Name, run.Snapshot.Id, run.Snapshot.Name, null);
                        return done;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not JobLeaseLostException && !IsTransient(ex))
            {
                _Logging?.Warn(_Header + "rollback job " + context.Job.Id + " stopped part way: " + ex.Message);
                return JobStepResult.Fail(ex);
            }
        }

        private async Task<JobStepResult> DeleteBatchAsync(JobStepContext context, ISnapshotMethods methods, ApplyState<SnapshotRollbackResult> run, ApplyCursor cursor, CancellationToken token)
        {
            int limit = context.BatchSize > 0 ? context.BatchSize : _RollbackPageSize;
            EnumerationResult<Extent> live = await LivePageAsync(run.Target, cursor.Key, limit, token).ConfigureAwait(false);
            long units = 0;
            bool changed = false;
            if (live.Objects.Count > 0)
            {
                foreach (Extent gone in await NotHeldAsync(methods, run.Target, run.Snapshot, live.Objects, context.Job.CreatedUtc, token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        await using CachingChange? changing = await _Db.ChangingAsync(run.Target.Id, gone.Key, token).ConfigureAwait(false);
                        bool removed = false;
                        await context.WriteAsync(cursor.MoveTo(gone.Key, 0).Encode(), units + 1, 0, changed ? run.Payload(context.Job, run.Result) : null, async () =>
                        {
                            removed = await RemoveKeyAsync(run.Target, gone, token).ConfigureAwait(false);
                        }, token).ConfigureAwait(false);
                        changed = false;
                        // Deleted by somebody else meanwhile: not one of this job's.
                        units = removed ? 0 : -1;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && ex is not JobLeaseLostException && !IsTransient(ex))
                    {
                        run.Result.Failed++;
                        changed = true;
                        Warn(run.Result.Warnings, "Key '" + RedisKeyCodec.Display(gone.Key) + "' could not be deleted: " + ex.Message);
                    }
                    await context.CheckpointAsync("rollback-delete").ConfigureAwait(false);
                }
                cursor = cursor.MoveTo(live.Objects[live.Objects.Count - 1].Key, 0);
            }
            if (live.Objects.Count > 0 && !live.EndOfResults)
            {
                JobStepResult more = JobStepResult.More(cursor.Encode(), units);
                if (changed) more.Payload = run.Payload(context.Job, run.Result);
                return more;
            }
            // The job counts keys, deleted and restored alike; how many of them were deleted is known here.
            run.Result.KeysDeleted = context.Job.UnitsDone + units;
            JobStepResult next = JobStepResult.More(ApplyCursor.At(ApplyCursor.Restore).Encode(), units);
            next.Payload = run.Payload(context.Job, run.Result);
            return next;
        }

        private async Task<JobStepResult> RollbackBatchAsync(JobStepContext context, ISnapshotMethods methods, ApplyState<SnapshotRollbackResult> run, ApplyCursor cursor, CancellationToken token)
        {
            Container container = run.Target;
            int limit = context.BatchSize > 0 ? context.BatchSize : _Settings.CloneCopyBatchSize;
            List<BackupObjectRecord> batch = await methods.ReadEntriesBatchAsync(run.Snapshot.Id, null, cursor.Key, cursor.Sequence, limit, token).ConfigureAwait(false);
            await RequireStillThereAsync(methods, run.Snapshot, token).ConfigureAwait(false);
            // FP4.9: the names of a file follow each other in key order, possibly on another controller: those before this one were
            // restored or are as the snapshot has them, except those that the payload lists.
            HardLinkRestorer links = new HardLinkRestorer(_Db, _Deletes, container, (record, name) => RedisKeyComparer.Instance.Compare(name, record.Key) < 0 && !run.NotLinked.Contains(name));
            bool changed = false;
            foreach (BackupObjectRecord record in batch)
            {
                token.ThrowIfCancellationRequested();
                cursor = cursor.MoveTo(record.Key, record.VersionSequence);
                if (record.State != ExtentStateEnum.Active || record.IsDeleteMarker) continue;
                if (IsExpired(record, context.Job.CreatedUtc))
                {
                    run.Result.ExpiredSkipped++;
                    changed = true;
                    continue;
                }
                try
                {
                    string? source = await links.SourceOfAsync(record, token).ConfigureAwait(false);
                    if (await IsAsHeldAsync(links, container, record, source, token).ConfigureAwait(false))
                    {
                        links.Restored(record);
                        run.Result.KeysUnchanged++;
                        changed = true;
                        continue;
                    }
                    await using CachingChange? changing = await _Db.ChangingAsync(container.Id, record.Key, token).ConfigureAwait(false);
                    await context.WriteAsync(cursor.Encode(), 1, 0, changed ? run.Payload(context.Job, run.Result) : null,
                        () => source != null ? links.LinkAsync(source, record, token) : RestoreRecordAsync(record, container, links, token), token).ConfigureAwait(false);
                    changed = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not JobLeaseLostException && !IsTransient(ex))
                {
                    run.Result.Failed++;
                    if (record.Links != null) run.NotLinked.Add(record.Key);
                    changed = true;
                    Warn(run.Result.Warnings, "Key '" + RedisKeyCodec.Display(record.Key) + "' could not be restored: " + ex.Message);
                }
                await context.CheckpointAsync("rollback-object").ConfigureAwait(false);
            }
            JobStepResult more = JobStepResult.More((batch.Count < limit ? ApplyCursor.At(ApplyCursor.Finish) : cursor).Encode(), 0);
            if (changed) more.Payload = run.Payload(context.Job, run.Result);
            return more;
        }

        private Task<EnumerationResult<Extent>> LivePageAsync(Container container, string? after, int limit, CancellationToken token)
        {
            EnumerationQuery query = new EnumerationQuery { MaxResults = limit, Ordering = EnumerationOrderEnum.KeyAscending, KeyAfter = after };
            return _Db.Extents.EnumerateAsync(container.Id, query, token);
        }

        // The live objects of a page whose keys the snapshot does not hold, or holds expired.
        private async Task<List<Extent>> NotHeldAsync(ISnapshotMethods methods, Container container, Snapshot snapshot, List<Extent> live, DateTime now, CancellationToken token)
        {
            List<string> keys = new List<string>(live.Count);
            foreach (Extent e in live) keys.Add(e.Key);
            List<BackupObjectRecord> held = await methods.ReadEntriesOfKeysAsync(snapshot.Id, keys, token).ConfigureAwait(false);
            await RequireStillThereAsync(methods, snapshot, token).ConfigureAwait(false);
            HashSet<string> current = new HashSet<string>(StringComparer.Ordinal);
            foreach (BackupObjectRecord r in held)
            {
                if (r.State == ExtentStateEnum.Active && !r.IsDeleteMarker && !IsExpired(r, now)) current.Add(r.Key);
            }
            List<Extent> gone = new List<Extent>();
            foreach (Extent e in live)
            {
                if (current.Contains(e.Key) || await IsLinkToHeldObjectAsync(methods, container, snapshot, e, e.Key, token).ConfigureAwait(false)) continue;
                gone.Add(e);
            }
            return gone;
        }

        // Whether a key holds what the snapshot has for it. With a source, that is being another name of the source's file.
        private async Task<bool> IsAsHeldAsync(HardLinkRestorer links, Container container, BackupObjectRecord record, string? source, CancellationToken token)
        {
            if (source != null) return await links.AreOneObjectAsync(source, record.Key, token).ConfigureAwait(false);
            Extent? live = await _Db.Extents.ReadActiveAsync(container.Id, record.Key, token).ConfigureAwait(false);
            return live != null && (Same(live, record) || SameContent(live, record)) && !await links.HasOtherNamesAsync(live, record, token).ConfigureAwait(false);
        }

        // One name of a file with others goes alone; the file lives on, so the name is announced as every other key that goes is.
        private async Task<bool> RemoveKeyAsync(Container container, Extent live, CancellationToken token)
        {
            if (_Db.Namespace == null || !await _Db.Namespace.UnlinkNameAsync(container.Id, live.Key, token).ConfigureAwait(false))
                return await _Deletes.DeleteAsync(container.Name, live.Key, token).ConfigureAwait(false);
            if (_Events != null && _Events.Active)
            {
                Extent? row = live.ObjectId > 0 ? await _Db.Extents.ReadCurrentByObjectIdAsync(live.ObjectId, token).ConfigureAwait(false) : null;
                _Events.Publish(ObjectEvent.ForName(ObjectEventTypeEnum.Deleted, container, live.Key, row));
            }
            return true;
        }

        private static void AddChange(SnapshotRollbackResult result, string key, SnapshotRollbackChangeEnum change)
        {
            if (result.Changes!.Count >= _MaxRollbackChanges) result.ChangesTruncated = true;
            else result.Changes.Add(new SnapshotRollbackChange { Key = key, Change = change });
        }

        // The counts of deleted and restored keys are the job's own, which are saved with each key. The payload has the first of the
        // two from the moment the deletes are done.
        private static SnapshotRollbackResult RollbackResultOf(Job job, bool counts)
        {
            SnapshotRollbackResult result = JsonSerializer.Deserialize<SnapshotRollbackResult>(job.Payload![_ResultField]!.ToJsonString())!;
            if (counts) result.KeysRestored = job.UnitsDone - result.KeysDeleted;
            return result;
        }

        #endregion

        #region Private-Methods-Restore

        private async Task<SnapshotRestoreResult> RestoreCoreAsync(string containerName, string nameOrId, SnapshotRestoreRequest? request, CancellationToken token)
        {
            ISnapshotMethods methods = Require();
            request ??= new SnapshotRestoreRequest();
            long ts = Stopwatch.GetTimestamp();
            HashSet<string> named = new HashSet<string>(StringComparer.Ordinal);
            int asked = request.Keys?.Count ?? 0;
            if (request.Keys != null) named.UnionWith(request.Keys);
            if (request.KeysBase64 != null)
            {
                foreach (string encoded in request.KeysBase64)
                {
                    if (!RedisKeyCodec.TryFromBase64(encoded, out string? decoded) || decoded == null)
                        throw new PepperXException(ApiErrorEnum.BadRequest, 400, "KeysBase64 holds '" + encoded + "', which is not base64.");
                    named.Add(decoded);
                    asked++;
                }
            }
            if (asked > 1000) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Keys and KeysBase64 together name at most 1000 keys per call.");
            if (named.Count == 0 && String.IsNullOrEmpty(request.Prefix) && !request.All)
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Name Keys, KeysBase64, or Prefix, or set All to restore every object; to make the container match the snapshot, roll back instead.");

            SnapshotUse use = await UseAsync(containerName, nameOrId, token).ConfigureAwait(false);
            Task<Job> run;
            try
            {
                Snapshot snapshot = use.Snapshot;
                string targetName = String.IsNullOrWhiteSpace(request.TargetContainer) ? containerName : request.TargetContainer!;
                bool created = await _Db.Containers.ReadByNameAsync(targetName, token).ConfigureAwait(false) == null;
                Container target = await EnsureContainerAsync(targetName, token).ConfigureAwait(false);
                JsonObject payload = new JsonObject
                {
                    ["Container"] = target.Name,
                    ["SnapshotId"] = snapshot.Id,
                    ["Snapshot"] = snapshot.Name,
                    ["Overwrite"] = request.Overwrite,
                    ["TargetCreated"] = created,
                    [_ResultField] = JsonSerializer.SerializeToNode(new SnapshotRestoreResult { SnapshotId = snapshot.Id, TargetContainer = target.Name })
                };
                if (named.Count > 0)
                {
                    // In key order, so that the names before the cursor are the ones that were gone through.
                    List<string> keys = new List<string>(named);
                    keys.Sort(RedisKeyComparer.Instance);
                    JsonArray encoded = new JsonArray();
                    foreach (string key in keys) encoded.Add(RedisKeyCodec.ToBase64(key));
                    payload[_KeysField] = encoded;
                }
                else if (!String.IsNullOrEmpty(request.Prefix))
                {
                    payload[_PrefixField] = RedisKeyCodec.ToBase64(request.Prefix);
                }
                JobCreate create = new JobCreate { Kind = JobKinds.SnapshotRestore, ContainerId = target.Id, Unit = "objects", UnitsTotal = named.Count, Payload = payload };
                await _Jobs.PrepareRunAsync(create).ConfigureAwait(false);
                run = StartHeld(await _Db.Jobs!.CreateAsync(create, token).ConfigureAwait(false), _RestoreJobs, use);
            }
            finally
            {
                if (!use.Handed) await use.DisposeAsync().ConfigureAwait(false);
            }

            SnapshotRestoreResult done = RestoreResultOf(await run.ConfigureAwait(false));
            done.DurationMs = Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
            return done;
        }

        // Steps: the objects in batches, then the search indexes of a container the restore made.
        private async Task<JobStepResult> RunRestoreStepAsync(JobStepContext context, CancellationToken token)
        {
            ISnapshotMethods methods = RequireMethods();
            try
            {
                ApplyState<SnapshotRestoreResult> run = context.State as ApplyState<SnapshotRestoreResult>
                    ?? await ReadApplyAsync(context.Job, RestoreResultOf(context.Job), token).ConfigureAwait(false);
                context.State = run;
                ApplyCursor cursor = ApplyCursor.Decode(context.Cursor);
                if (cursor.Phase != ApplyCursor.Finish) return await RestoreBatchAsync(context, methods, run, cursor, token).ConfigureAwait(false);

                await context.CheckpointAsync("snapshot-restored").ConfigureAwait(false);
                // A container the restore made gets the snapshot's indexes; one that existed keeps its own definitions.
                if ((bool?)context.Job.Payload!["TargetCreated"] == true)
                {
                    foreach (string warning in await ImportSearchCatalogAsync(run.Snapshot, run.Target, token).ConfigureAwait(false)) Warn(run.Result.Warnings, warning);
                }
                await RequireContainerStillThereAsync(run.Target).ConfigureAwait(false);
                JobStepResult done = JobStepResult.Done(0);
                done.Payload = run.Payload(context.Job, run.Result);
                _Logging?.Info(_Header + "restored " + context.Job.UnitsDone + " object(s) of snapshot " + run.Snapshot.Id + " into '" + run.Target.Name + "'");
                return done;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not JobLeaseLostException && !IsTransient(ex))
            {
                _Logging?.Warn(_Header + "snapshot restore job " + context.Job.Id + " stopped part way: " + ex.Message);
                return JobStepResult.Fail(ex);
            }
        }

        private async Task<JobStepResult> RestoreBatchAsync(JobStepContext context, ISnapshotMethods methods, ApplyState<SnapshotRestoreResult> run, ApplyCursor cursor, CancellationToken token)
        {
            Container target = run.Target;
            SnapshotRestoreResult result = run.Result;
            int limit = context.BatchSize > 0 ? context.BatchSize : _Settings.CloneCopyBatchSize;
            List<BackupObjectRecord> batch;
            List<string>? keys = null;
            bool last;
            bool changed = false;
            if (run.Keys != null)
            {
                keys = run.KeysAfter(cursor.Key, limit);
                batch = keys.Count == 0 ? new List<BackupObjectRecord>() : await methods.ReadEntriesOfKeysAsync(run.Snapshot.Id, keys, token).ConfigureAwait(false);
                batch.RemoveAll(r => r.State != ExtentStateEnum.Active || r.IsDeleteMarker);
                batch.Sort((a, b) => RedisKeyComparer.Instance.Compare(a.Key, b.Key));
                last = keys.Count < limit;
            }
            else
            {
                batch = await methods.ReadEntriesBatchAsync(run.Snapshot.Id, run.Prefix, cursor.Key, cursor.Sequence, limit, token).ConfigureAwait(false);
                last = batch.Count < limit;
            }
            await RequireStillThereAsync(methods, run.Snapshot, token).ConfigureAwait(false);
            HardLinkRestorer links = new HardLinkRestorer(_Db, _Deletes, target,
                (record, name) => RedisKeyComparer.Instance.Compare(name, record.Key) < 0 && run.Covers(name) && !run.NotLinked.Contains(name));
            foreach (BackupObjectRecord record in batch)
            {
                token.ThrowIfCancellationRequested();
                cursor = cursor.MoveTo(record.Key, record.VersionSequence);
                if (record.State != ExtentStateEnum.Active || record.IsDeleteMarker) continue;
                if (IsExpired(record, context.Job.CreatedUtc))
                {
                    result.ExpiredSkipped++;
                    changed = true;
                    continue;
                }
                try
                {
                    Extent? live = await _Db.Extents.ReadActiveAsync(target.Id, record.Key, token).ConfigureAwait(false);
                    if (live != null && !run.Overwrite)
                    {
                        if (record.Links != null) run.NotLinked.Add(record.Key);
                        result.Skipped++;
                        changed = true;
                        continue;
                    }
                    string? source = await links.SourceOfAsync(record, token).ConfigureAwait(false);
                    // FP4.9: with a source, another name of a file this restore brought back, or that is still there.
                    bool asHeld = source != null
                        ? await links.AreOneObjectAsync(source, record.Key, token).ConfigureAwait(false)
                        : live != null && String.Equals(target.Id, run.Snapshot.ContainerId, StringComparison.Ordinal) && (Same(live, record) || SameContent(live, record))
                            && !await links.HasOtherNamesAsync(live, record, token).ConfigureAwait(false);
                    if (asHeld)
                    {
                        links.Restored(record);
                        result.Skipped++;
                        changed = true;
                        continue;
                    }
                    await using CachingChange? changing = await _Db.ChangingAsync(target.Id, record.Key, token).ConfigureAwait(false);
                    await context.WriteAsync(cursor.Encode(), 1, source != null ? 0 : record.SizeBytes, changed ? run.Payload(context.Job, result) : null,
                        () => source != null ? links.LinkAsync(source, record, token) : RestoreRecordAsync(record, target, links, token), token).ConfigureAwait(false);
                    changed = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not JobLeaseLostException && !IsTransient(ex))
                {
                    result.Failed++;
                    if (record.Links != null) run.NotLinked.Add(record.Key);
                    changed = true;
                    Warn(result.Warnings, "Key '" + RedisKeyCodec.Display(record.Key) + "' could not be restored into '" + target.Name + "': " + ex.Message);
                }
                await context.CheckpointAsync("snapshot-restore-object").ConfigureAwait(false);
            }
            if (keys != null && last)
            {
                // Counted once, at the end, so a takeover inside a batch counts none twice.
                HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
                List<BackupObjectRecord> held = await methods.ReadEntriesOfKeysAsync(run.Snapshot.Id, run.Keys!, token).ConfigureAwait(false);
                await RequireStillThereAsync(methods, run.Snapshot, token).ConfigureAwait(false);
                foreach (BackupObjectRecord record in held)
                {
                    if (record.State == ExtentStateEnum.Active && !record.IsDeleteMarker) found.Add(record.Key);
                }
                result.NotFound = run.Keys!.Count - found.Count;
                changed = true;
            }
            else if (keys != null)
            {
                cursor = cursor.MoveTo(keys[keys.Count - 1], 0);
            }
            JobStepResult more = JobStepResult.More((last ? ApplyCursor.At(ApplyCursor.Finish) : cursor).Encode(), 0);
            if (changed) more.Payload = run.Payload(context.Job, result);
            return more;
        }

        // The counts of objects and bytes are the job's own, which are saved with each object.
        private static SnapshotRestoreResult RestoreResultOf(Job job)
        {
            SnapshotRestoreResult result = JsonSerializer.Deserialize<SnapshotRestoreResult>(job.Payload![_ResultField]!.ToJsonString())!;
            result.KeysRestored = job.UnitsDone;
            result.BytesRestored = job.BytesDone;
            return result;
        }

        #endregion

        #region Private-Methods-Jobs

        /// <summary>
        /// Run a rollback or restore job on this controller until it ends, and let go of the snapshot: in Durable mode at once, since
        /// the open job keeps it from being deleted on every controller, and in Memory mode when the job has ended.
        /// </summary>
        private Task<Job> StartHeld(JobCreateResult created, IJobHandler handler, SnapshotUse use)
        {
            use.Handed = true;
            return Task.Run(async () =>
            {
                try
                {
                    Task<JobRun> run = _Jobs.StartHere(created, handler);
                    if (!_IsMemory) await use.DisposeAsync().ConfigureAwait(false);
                    while (true)
                    {
                        JobRun ended = await run.ConfigureAwait(false);
                        // A step failed on a lost connection and the job is tried again; go on waiting for it.
                        if (ended.Error == null || (ended.Job.State != JobStateEnum.Queued && ended.Job.State != JobStateEnum.Running)) return ended.ThrowUnlessCompleted();
                        run = _Jobs.StartHere(new JobCreateResult { Job = ended.Job, Created = false }, handler);
                    }
                }
                finally
                {
                    await use.DisposeAsync().ConfigureAwait(false);
                }
            });
        }

        // What a rollback or restore job works on, on this controller or on one that took it over.
        private async Task<ApplyState<T>> ReadApplyAsync<T>(Job job, T result, CancellationToken token) where T : class
        {
            JsonObject payload = job.Payload ?? throw new InvalidOperationException("Job " + job.Id + " has no payload.");
            Container target = await _Db.Containers.ReadByIdAsync(job.ContainerId!, token).ConfigureAwait(false) ?? throw new ContainerNotFoundException((string)payload["Container"]!);
            Snapshot? snapshot = await RequireMethods().ReadAsync((string)payload["SnapshotId"]!, token).ConfigureAwait(false);
            if (snapshot == null) throw new PepperXException(ApiErrorEnum.Conflict, 409, "Snapshot '" + (string)payload["Snapshot"]! + "' (" + (string)payload["SnapshotId"]! + ") was deleted while it was being read, so the operation stopped part way.");
            ApplyState<T> run = new ApplyState<T>(target, RequireReady(snapshot), result) { Overwrite = (bool?)payload["Overwrite"] ?? true };
            if (payload[_PrefixField] is JsonNode prefix) run.Prefix = RedisKeyCodec.FromBase64((string)prefix!);
            if (payload[_KeysField] is JsonArray keys)
            {
                run.Keys = new List<string>(keys.Count);
                foreach (JsonNode? key in keys) run.Keys.Add(RedisKeyCodec.FromBase64((string)key!));
            }
            if (payload[_NotLinkedField] is JsonArray notLinked)
            {
                foreach (JsonNode? key in notLinked) run.NotLinked.Add(RedisKeyCodec.FromBase64((string)key!));
            }
            return run;
        }

        #endregion

        #region Private-Classes-Apply

        private const string _ResultField = "Result";
        private const string _KeysField = "KeysBase64";
        private const string _PrefixField = "PrefixBase64";

        /// <summary>
        /// What a rollback or restore job keeps between its steps on one controller.
        /// </summary>
        /// <typeparam name="T">The result it fills.</typeparam>
        private sealed class ApplyState<T> where T : class
        {
            internal Container Target { get; }

            internal Snapshot Snapshot { get; }

            internal T Result { get; }

            internal bool Overwrite { get; set; } = true;

            internal string? Prefix { get; set; } = null;

            // The keys a restore names, in key order, or null.
            internal List<string>? Keys { get; set; } = null;

            // Names of files with several names that the job passed over: they hold something else, so later names are not linked to them.
            internal HashSet<string> NotLinked { get; } = new HashSet<string>(StringComparer.Ordinal);

            internal ApplyState(Container target, Snapshot snapshot, T result)
            {
                Target = target;
                Snapshot = snapshot;
                Result = result;
            }

            internal List<string> KeysAfter(string? after, int limit)
            {
                int from = 0;
                if (after != null)
                {
                    from = Keys!.BinarySearch(after, RedisKeyComparer.Instance);
                    from = from < 0 ? ~from : from + 1;
                }
                return Keys!.GetRange(from, Math.Min(limit, Keys.Count - from));
            }

            internal bool Covers(string name)
            {
                if (Keys != null) return Keys.BinarySearch(name, RedisKeyComparer.Instance) >= 0;
                return Prefix == null || name.StartsWith(Prefix, StringComparison.Ordinal);
            }

            internal JsonObject Payload(Job job, T result)
            {
                JsonObject payload = (JsonObject)job.Payload!.DeepClone();
                payload[_ResultField] = JsonSerializer.SerializeToNode(result);
                if (NotLinked.Count > 0)
                {
                    JsonArray names = new JsonArray();
                    foreach (string name in NotLinked) names.Add(RedisKeyCodec.ToBase64(name));
                    payload[_NotLinkedField] = names;
                }
                return payload;
            }
        }

        /// <summary>
        /// How far a rollback or restore job is: what it does now, and the last key it is past.
        /// </summary>
        private sealed class ApplyCursor
        {
            internal const string Delete = "Delete";
            internal const string Restore = "Restore";
            internal const string Finish = "Finish";

            internal string Phase { get; private init; } = Delete;

            internal string? Key { get; private init; } = null;

            internal long Sequence { get; private init; } = 0;

            internal static ApplyCursor At(string phase)
            {
                return new ApplyCursor { Phase = phase };
            }

            internal ApplyCursor MoveTo(string key, long sequence)
            {
                return new ApplyCursor { Phase = Phase, Key = key, Sequence = sequence };
            }

            internal byte[] Encode()
            {
                JsonObject cursor = new JsonObject { ["Phase"] = Phase };
                if (Key != null) cursor["Key"] = RedisKeyCodec.ToBase64(Key);
                if (Sequence != 0) cursor["Sequence"] = Sequence;
                return Encoding.UTF8.GetBytes(cursor.ToJsonString());
            }

            internal static ApplyCursor Decode(byte[]? bytes)
            {
                if (bytes == null) return new ApplyCursor();
                JsonNode cursor = JsonNode.Parse(bytes)!;
                return new ApplyCursor
                {
                    Phase = (string)cursor["Phase"]!,
                    Key = cursor["Key"] == null ? null : RedisKeyCodec.FromBase64((string)cursor["Key"]!),
                    Sequence = (long?)cursor["Sequence"] ?? 0
                };
            }
        }

        #endregion
    }
}
