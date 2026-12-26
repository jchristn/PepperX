namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;

    /// <summary>
    /// Deleting files, links, and folders with everything in them (FP28): one request, one job (F27) that goes through the names in
    /// small transactions, so a folder of any size holds up nothing else, and that another controller finishes when this one stops.
    /// </summary>
    public sealed partial class FileSystemApiService
    {
        #region Public-Members

        /// <summary>
        /// Most entries one request names.
        /// </summary>
        public const int MaxBatchEntries = 1000;

        #endregion

        #region Private-Members

        private const int _DeleteStepNames = 500;
        private const int _DeleteChunk = 64;
        private const int _DeleteAtOnce = 8;
        private const int _DeleteTries = 5;
        private const int _DeleteRetryMs = 20;
        private static readonly TimeSpan _DeleteStepTime = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan _DeleteWait = TimeSpan.FromSeconds(2);
        private JobService? _Jobs = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run deletes on a controller's job host, and register their kind with it. Call before the host starts.
        /// </summary>
        /// <param name="jobs">Jobs.</param>
        public void UseJobs(JobService jobs)
        {
            _Jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
            jobs.Host.RegisterOnce(new ServiceJobHandler(
                new JobKindInfo { Kind = JobKinds.FileDelete, Description = "Deletes files and folders of a container with everything in them.", Unit = "names", Cancellable = true },
                _ => 1, DeleteStepAsync));
        }

        /// <summary>
        /// Delete files, links, and folders with everything in them. The delete is a job that starts here at once; this waits a
        /// moment for it, so a small one is over when it returns, and a large one goes on by itself.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="request">What to delete. An entry that is not there, or is not of the kind the caller expects, is reported
        /// in the answer and the others go.</param>
        /// <param name="token">Cancellation token. The delete goes on when the caller goes away.</param>
        /// <param name="shareClient">Share mode header of the request (F12): null or empty checks as a client with nothing open.</param>
        /// <returns>How far it is.</returns>
        /// <exception cref="ArgumentException">An entry is malformed or is the root folder; nothing was deleted.</exception>
        public async Task<FileDeleteStatus> DeleteAsync(string containerName, FileDeleteRequest request, CancellationToken token = default, string? shareClient = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            JobService jobs = Jobs;
            if (!String.IsNullOrEmpty(ShareModeScope.ClientOf(shareClient))) RequireClientId(shareClient!);
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            List<FileDeleteFailure> failures = new List<FileDeleteFailure>();
            List<FsEntry> entries = await EntriesOfRequestAsync(container, request.Entries, false, failures, token).ConfigureAwait(false);
            JobCreate create = new JobCreate
            {
                Kind = JobKinds.FileDelete,
                ContainerId = container.Id,
                Unit = "names",
                Payload = FileDeleteProgress.PayloadFor(entries, shareClient, failures)
            };
            await jobs.Host.PrepareRunAsync(create).ConfigureAwait(false);
            JobCreateResult created = await jobs.Host.CreateAsync(create, token).ConfigureAwait(false);
            Task<JobRun> run = jobs.Host.StartHere(created);
            await Task.WhenAny(run, Task.Delay(_DeleteWait, token)).ConfigureAwait(false);
            return StatusOf(await jobs.ReadAsync(created.Job.Id, CancellationToken.None).ConfigureAwait(false));
        }

        /// <summary>
        /// Whether a delete goes on.
        /// </summary>
        /// <param name="status">Status.</param>
        /// <returns>True while it is queued or running.</returns>
        public static bool IsRunning(FileDeleteStatus status)
        {
            ArgumentNullException.ThrowIfNull(status);
            return status.State == JobStateEnum.Queued || status.State == JobStateEnum.Running;
        }

        /// <summary>
        /// How far a delete is.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="jobId">Job ID from <see cref="DeleteAsync"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status.</returns>
        /// <exception cref="JobNotFoundException">The container has no such delete.</exception>
        public async Task<FileDeleteStatus> ReadDeleteAsync(string containerName, string jobId, CancellationToken token = default)
        {
            return StatusOf(await DeleteJobAsync(containerName, jobId, token).ConfigureAwait(false));
        }

        /// <summary>
        /// Stop a delete. What it has deleted stays deleted, and the rest stays. Stopping one that has ended changes nothing.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="jobId">Job ID from <see cref="DeleteAsync"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status: <see cref="FileDeleteStatus.CancelRequested"/> until the step at work has ended.</returns>
        /// <exception cref="JobNotFoundException">The container has no such delete.</exception>
        public async Task<FileDeleteStatus> CancelDeleteAsync(string containerName, string jobId, CancellationToken token = default)
        {
            Job job = await DeleteJobAsync(containerName, jobId, token).ConfigureAwait(false);
            if (Ended(job)) return StatusOf(job);
            try
            {
                return StatusOf(await Jobs.CancelAsync(job.Id, token).ConfigureAwait(false));
            }
            catch (PepperXException ex) when (ex.StatusCode == 409)
            {
                // It ended meanwhile.
                return StatusOf(await Jobs.ReadAsync(job.Id, token).ConfigureAwait(false));
            }
        }

        #endregion

        #region Private-Methods

        private JobService Jobs
        {
            get
            {
                return _Jobs ?? throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "This controller runs no jobs, so it deletes no folders.");
            }
        }

        private async Task<Job> DeleteJobAsync(string containerName, string jobId, CancellationToken token)
        {
            Container container = await ContainerAsync(containerName, token).ConfigureAwait(false);
            Job job = await Jobs.ReadAsync(jobId, token).ConfigureAwait(false);
            if (!String.Equals(job.Kind, JobKinds.FileDelete, StringComparison.Ordinal) || !String.Equals(job.ContainerId, container.Id, StringComparison.Ordinal))
                throw new JobNotFoundException(jobId);
            return job;
        }

        private static bool Ended(Job job)
        {
            return job.State != JobStateEnum.Queued && job.State != JobStateEnum.Running;
        }

        private static FileDeleteStatus StatusOf(Job job)
        {
            List<FileDeleteFailure> failures = FileDeleteProgress.FailuresOf(job.Payload, out long failed);
            return new FileDeleteStatus
            {
                JobId = job.Id,
                State = job.State,
                CancelRequested = job.CancelRequested && !Ended(job),
                Deleted = job.UnitsDone,
                Failed = failed,
                Failures = failures,
                Error = job.Error,
                CreatedUtc = job.CreatedUtc,
                CompletedUtc = job.CompletedUtc
            };
        }

        // The live entries a request names, by path, without those inside a folder that is also named. A malformed one refuses the
        // request; one that is not there, or is not what the caller expects, goes to "failures".
        private async Task<List<FsEntry>> EntriesOfRequestAsync(Container container, List<FileEntryReference>? references, bool allowRoot, List<FileDeleteFailure> failures, CancellationToken token)
        {
            if (references == null || references.Count == 0) throw new ArgumentException("Entries is required and must name at least one file or folder.");
            if (references.Count > MaxBatchEntries)
                throw new ArgumentException("Entries can name at most " + MaxBatchEntries.ToString(CultureInfo.InvariantCulture) + " files and folders; got " + references.Count.ToString(CultureInfo.InvariantCulture) + ".");
            foreach (FileEntryReference? reference in references) CheckReference(reference, allowRoot);

            FsEntry?[] found = new FsEntry?[references.Count];
            FileDeleteFailure?[] problems = new FileDeleteFailure?[references.Count];
            ParallelOptions parallel = new ParallelOptions { MaxDegreeOfParallelism = _DeleteAtOnce, CancellationToken = token };
            await Parallel.ForAsync(0, references.Count, parallel, async (i, ct) =>
            {
                FileEntryReference reference = references[i];
                string path = ShownPathOf(reference);
                try
                {
                    path = await PathOfReferenceAsync(container, reference, ct).ConfigureAwait(false);
                    FsEntry entry = await LookupAsync(container, path, ct).ConfigureAwait(false) ?? await WalkAsync(container, path, false, ct).ConfigureAwait(false);
                    if (entry.Kind == FsEntryKindEnum.Directory && reference.ExpectKind.HasValue && reference.ExpectKind.Value != FileKindEnum.Directory) throw IsADirectory(container, path);
                    if (entry.Kind != FsEntryKindEnum.Directory && reference.ExpectKind == FileKindEnum.Directory) throw NotADirectory(container, path, null);
                    found[i] = entry;
                }
                catch (FileSystemException ex)
                {
                    problems[i] = FileDeleteProgress.Failure(path, ex.ErrorType, ex.Message);
                }
            }).ConfigureAwait(false);

            foreach (FileDeleteFailure? problem in problems)
            {
                if (problem != null) failures.Add(problem);
            }
            Dictionary<string, FsEntry> byPath = new Dictionary<string, FsEntry>(StringComparer.Ordinal);
            foreach (FsEntry? entry in found)
            {
                if (entry != null) byPath[entry.Path] = entry;
            }
            List<FsEntry> entries = new List<FsEntry>();
            foreach (FsEntry? entry in found)
            {
                if (entry == null || !byPath.Remove(entry.Path)) continue;
                entries.Add(entry);
            }
            HashSet<string> folders = new HashSet<string>(StringComparer.Ordinal);
            foreach (FsEntry entry in entries)
            {
                if (entry.Kind == FsEntryKindEnum.Directory) folders.Add(entry.Path);
            }
            entries.RemoveAll(entry =>
            {
                string path = entry.Path;
                while (path.Length > 0)
                {
                    path = ParentOf(path);
                    if (folders.Contains(path)) return true;
                }
                return false;
            });
            return entries;
        }

        private void CheckReference(FileEntryReference? reference, bool allowRoot)
        {
            if (reference == null) throw new ArgumentException("Entries cannot hold null.");
            string? name = RequestKeys.Resolve(reference.Name, reference.NameBase64, "Name");
            string? path = RequestKeys.Resolve(reference.Path, reference.PathBase64, "Path");
            if (reference.ExpectKind.HasValue && reference.ExpectKind.Value != FileKindEnum.File && reference.ExpectKind.Value != FileKindEnum.Directory)
                throw new ArgumentException("ExpectKind must be File or Directory; got " + reference.ExpectKind.Value + ".");
            if (path != null)
            {
                if (name != null || reference.ParentId.HasValue) throw new ArgumentException("Give an entry's Path, or its ParentId with its Name, not both.");
                path = TrimSlashes(path);
                if (path.Length > 0) ValidateKey(path, false);
                else if (!allowRoot) throw new ArgumentException("The root folder cannot be deleted; delete the container, or name what is in it.");
                return;
            }
            if (reference.ParentId < 0) throw new ArgumentException("ParentId must be a folder's object ID, or 0 for the root folder.");
            ValidateKey(RequireName(name, "Name"), false);
        }

        private static string ShownPathOf(FileEntryReference reference)
        {
            return TrimSlashes(RequestKeys.Resolve(reference.Path, reference.PathBase64, "Path") ?? RequestKeys.Resolve(reference.Name, reference.NameBase64, "Name") ?? String.Empty);
        }

        private async Task<string> PathOfReferenceAsync(Container container, FileEntryReference reference, CancellationToken token)
        {
            string? path = RequestKeys.Resolve(reference.Path, reference.PathBase64, "Path");
            if (path == null)
            {
                FsEntry parent = await LocateAsync(container, reference.ParentId ?? 0, token).ConfigureAwait(false);
                if (parent.Kind != FsEntryKindEnum.Directory) throw NotADirectory(container, parent.Path, null);
                path = Join(parent.Path, RequestKeys.Resolve(reference.Name, reference.NameBase64, "Name")!);
            }
            return await SpellAsync(container, TrimSlashes(path), token).ConfigureAwait(false);
        }

        // One step: some hundred names or about a second, then the cursor is saved. A step that is repeated finds names gone.
        private async Task<JobStepResult> DeleteStepAsync(JobStepContext context, CancellationToken token)
        {
            Container? container = await _Db.Containers.ReadByIdAsync(context.Job.ContainerId!, token).ConfigureAwait(false);
            if (container == null) return JobStepResult.Done(0);
            FileDeleteProgress progress = context.State as FileDeleteProgress ?? new FileDeleteProgress(context.Job, context.Cursor);
            // Kept only from one step that ended well to the next: after an error the cursor says where to go on.
            context.State = null;
            long started = Stopwatch.GetTimestamp();
            int most = context.BatchSize > 0 ? context.BatchSize : _DeleteStepNames;
            while (progress.Index < progress.Entries.Count && progress.Handled < most && Stopwatch.GetElapsedTime(started) < _DeleteStepTime)
            {
                int room = Math.Min(_DeleteChunk, (int)(most - progress.Handled));
                if (progress.Folders.Count > 0) await DeleteInFolderAsync(container, progress, room, token).ConfigureAwait(false);
                else await DeleteRequestedAsync(container, progress, room, token).ConfigureAwait(false);
                await context.CheckpointAsync("files-chunk").ConfigureAwait(false);
            }
            await context.CheckpointAsync("files-deleted").ConfigureAwait(false);
            context.State = progress;
            return progress.Save();
        }

        // The next entries of the request: files and links together, or one folder to go into.
        private async Task DeleteRequestedAsync(Container container, FileDeleteProgress progress, int room, CancellationToken token)
        {
            List<FsEntry> files = new List<FsEntry>();
            for (int i = progress.Index; i < progress.Entries.Count && files.Count < room && progress.Entries[i].Kind != FsEntryKindEnum.Directory; i++) files.Add(progress.Entries[i]);
            if (files.Count > 0)
            {
                await DeleteFilesAsync(container, progress, files, true, token).ConfigureAwait(false);
                progress.Index += files.Count;
                return;
            }
            FsEntry folder = progress.Entries[progress.Index];
            if (await StillThereAsync(container, progress, folder, token).ConfigureAwait(false)) progress.Folders.Add(new FileDeleteFrame(folder.Path, null, false));
            else progress.Index++;
        }

        // The next names of the folder being gone through: files and links together, or one folder to go into, or none, and the
        // folder itself goes.
        private async Task DeleteInFolderAsync(Container container, FileDeleteProgress progress, int room, CancellationToken token)
        {
            FileDeleteFrame folder = progress.Folders[progress.Folders.Count - 1];
            if (folder.Names == null || (folder.Next >= folder.Names.Count && folder.More))
            {
                // The folder asked for may have been renamed, and another may have its name now, whose content nobody asked to delete.
                if (!await StillThereAsync(container, progress, progress.Entries[progress.Index], token).ConfigureAwait(false))
                {
                    progress.Folders.Clear();
                    progress.Index++;
                    return;
                }
                folder.Names = await Names.ReadNamesAsync(container.Id, folder.Path, folder.After, null, 0, _DirectoryPage, token).ConfigureAwait(false);
                folder.Next = 0;
                folder.More = folder.Names.Count == _DirectoryPage;
            }
            if (folder.Next >= folder.Names.Count)
            {
                await DeleteFolderAsync(container, progress, folder, token).ConfigureAwait(false);
                return;
            }
            FsEntry next = folder.Names[folder.Next];
            if (next.Kind == FsEntryKindEnum.Directory)
            {
                folder.Next++;
                folder.After = next.Name;
                progress.Folders.Add(new FileDeleteFrame(next.Path, null, false));
                return;
            }
            List<FsEntry> files = new List<FsEntry>();
            for (int i = folder.Next; i < folder.Names.Count && files.Count < room && folder.Names[i].Kind != FsEntryKindEnum.Directory; i++) files.Add(folder.Names[i]);
            await DeleteFilesAsync(container, progress, files, false, token).ConfigureAwait(false);
            folder.Next += files.Count;
            folder.After = files[files.Count - 1].Name;
        }

        // A folder whose names are gone. One with names after all got them meanwhile, and is gone through once more; one that still
        // has some because they could not be deleted is not a failure of its own.
        private async Task DeleteFolderAsync(Container container, FileDeleteProgress progress, FileDeleteFrame folder, CancellationToken token)
        {
            FsEntry requested = progress.Entries[progress.Index];
            bool outermost = String.Equals(folder.Path, requested.Path, StringComparison.Ordinal);
            progress.Handled++;
            if (!outermost || await StillThereAsync(container, progress, requested, token).ConfigureAwait(false))
            {
                try
                {
                    await RetryAsync(async () =>
                    {
                        await _Namespace.RemoveDirectoryAsync(container.Name, folder.Path, token).ConfigureAwait(false);
                        return true;
                    }, token).ConfigureAwait(false);
                    progress.Deleted++;
                }
                catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.NotFound)
                {
                    // Somebody else removed it.
                }
                catch (PepperXException ex) when (ex.ErrorType == ApiErrorEnum.NotEmpty)
                {
                    if (!progress.LeftSomethingIn(folder.Path))
                    {
                        if (!folder.Again)
                        {
                            progress.Folders[progress.Folders.Count - 1] = new FileDeleteFrame(folder.Path, null, true);
                            return;
                        }
                        progress.Fail(folder.Path, ex);
                    }
                }
                catch (PepperXException ex) when (IsAboutTheName(ex))
                {
                    progress.Fail(folder.Path, ex);
                }
            }
            progress.Folders.RemoveAt(progress.Folders.Count - 1);
            if (outermost) progress.Index++;
            else if (progress.Folders.Count == 0) progress.Folders.Add(new FileDeleteFrame(ParentOf(folder.Path), NameOf(folder.Path), false));
        }

        private async Task DeleteFilesAsync(Container container, FileDeleteProgress progress, List<FsEntry> files, bool requested, CancellationToken token)
        {
            string? shareClient = ShareModeScope.ClientOf(progress.ShareClient);
            bool[] deleted = new bool[files.Count];
            PepperXException?[] problems = new PepperXException?[files.Count];
            ParallelOptions parallel = new ParallelOptions { MaxDegreeOfParallelism = _DeleteAtOnce, CancellationToken = token };
            await Parallel.ForAsync(0, files.Count, parallel, async (i, ct) =>
            {
                try
                {
                    if (requested)
                    {
                        problems[i] = await MovedAsync(container, files[i], ct).ConfigureAwait(false);
                        if (problems[i] != null) return;
                    }
                    await RequireShareAsync(container, files[i], FileShareAccessEnum.Delete, shareClient, ct).ConfigureAwait(false);
                    deleted[i] = await RetryAsync(() => _Namespace.RemoveListedAsync(container, files[i], ct), ct).ConfigureAwait(false);
                }
                catch (PepperXException ex) when (IsAboutTheName(ex))
                {
                    problems[i] = ex;
                }
            }).ConfigureAwait(false);

            // Also when a step is repeated and the names are gone: the one before may have stopped short of this.
            HashSet<string> folders = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < files.Count; i++)
            {
                if (problems[i] == null) folders.Add(ParentOf(files[i].Path));
                else progress.Fail(files[i].Path, problems[i]!);
                if (deleted[i]) progress.Deleted++;
            }
            progress.Handled += files.Count;
            if (folders.Count > 0) await _Namespace.LeaveFoldersAsync(container, folders, token).ConfigureAwait(false);
        }

        // Whether an entry of the request is still what was asked for. False when it is gone, or has moved, which is recorded.
        private async Task<bool> StillThereAsync(Container container, FileDeleteProgress progress, FsEntry requested, CancellationToken token)
        {
            FileSystemException? moved = await MovedAsync(container, requested, token).ConfigureAwait(false);
            if (moved != null)
            {
                progress.Fail(requested.Path, moved);
                return false;
            }
            return await LookupAsync(container, requested.Path, token).ConfigureAwait(false) != null;
        }

        // The object a request named has another name now, or another object has its name: neither is what was asked for.
        private async Task<FileSystemException?> MovedAsync(Container container, FsEntry requested, CancellationToken token)
        {
            FsEntry? now = await LookupAsync(container, requested.Path, token).ConfigureAwait(false);
            if (now != null && now.ObjectId == requested.ObjectId && (now.Kind == FsEntryKindEnum.Directory) == (requested.Kind == FsEntryKindEnum.Directory)) return null;
            string? path = requested.ObjectId > 0 ? await Names.PathOfAsync(container.Id, requested.ObjectId, token).ConfigureAwait(false) : null;
            if (path == null && now == null) return null;
            string message = path != null
                ? "'" + Display(requested.Path) + "' was moved to '" + Display(path) + "' while the delete ran, so it was left there."
                : "'" + Display(requested.Path) + "' was replaced while the delete ran, so what has its name now was left.";
            return new FileSystemException(ApiErrorEnum.StaleObject, 409, message, Context("ObjectId", requested.ObjectId));
        }

        private static async Task<bool> RetryAsync(Func<Task<bool>> work, CancellationToken token)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return await work().ConfigureAwait(false);
                }
                catch (ConcurrentModificationException) when (attempt < _DeleteTries)
                {
                    await Task.Delay(_DeleteRetryMs * attempt, token).ConfigureAwait(false);
                }
            }
        }

        // A refusal that concerns one name leaves that name; anything else ends the step, and the job tries again.
        private static bool IsAboutTheName(PepperXException ex)
        {
            return ex.StatusCode < 500 && ex is not ContainerNotFoundException;
        }

        #endregion
    }
}
