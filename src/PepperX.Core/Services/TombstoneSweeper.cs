namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// Destroys many deleted extents in batches. They are in state Deleting since the commit that deleted them: no reader finds them,
    /// and no write brings them back. So this can go on after the caller has its reply. A flushed container is swept by a
    /// <c>TombstoneSweep</c> job, one per container at a time, which another controller finishes when this one stops. The few rows a
    /// script deleted are destroyed directly; what a stopped controller leaves of those, the recurring sweep finds. Thread-safe.
    /// </summary>
    internal sealed class TombstoneSweeper : IDisposable
    {
        #region Private-Members

        private const int _BatchSize = 256;
        // Deleting a row deletes all members of its value with it, in the same transaction.
        private const long _MaxMembers = 100000;
        // Deleted rows that may wait to be followed to their last reader. The janitor destroys those beyond it that are being read.
        private const int _MostFollowed = 10000;
        private readonly string _Header = "[TombstoneSweeper] ";
        private readonly IBackupMethods? _Backups;
        private readonly ExtentReclaimer _Reclaimer;
        private readonly ClusterSettings _Cluster;
        private readonly LocalLockRegistry _LocalLocks;
        private readonly LoggingModule? _Logging;
        private readonly CancellationTokenSource _Stopping = new CancellationTokenSource();
        // Containers to sweep, and those of them that were flushed: a job does those.
        private readonly List<string> _Waiting = new List<string>();
        private readonly HashSet<string> _Flushed = new HashSet<string>(StringComparer.Ordinal);
        // Rows to destroy when their last reader is done, if a sweep leaves them out, by container. Guarded by _Waiting.
        private readonly Dictionary<string, List<Extent>> _Followed = new Dictionary<string, List<Extent>>(StringComparer.Ordinal);
        private readonly Action<Extent>? _FinishLater;
        private readonly Func<JobHostService> _Jobs;
        private readonly Func<CancellationToken, Task<long>> _FinishRead;
        private const string _ScheduleName = "tombstone-sweep";
        private readonly Func<IReadOnlyCollection<string>, CancellationToken, Task<HashSet<string>>> _Existing;
        private int _FollowedCount = 0;
        private bool _Running = false;
        private Task _Work = Task.CompletedTask;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="backups">Backup methods, or null without PostgreSQL. Then there is nothing to do.</param>
        /// <param name="reclaimer">Reclaimer.</param>
        /// <param name="cluster">Cluster settings.</param>
        /// <param name="localLocks">Local lock registry (used only in Local coordination mode).</param>
        /// <param name="existing">Of the given extents, those that have a row still.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="finishLater">Destroys a deleted extent in the background once its last reader is done. Without it the
        /// recurring sweep does.</param>
        /// <param name="jobs">The job host that sweeps run on.</param>
        /// <param name="finishRead">Waits for the last readers of rows that a sweep of all containers left out, and destroys them.</param>
        internal TombstoneSweeper(IBackupMethods? backups, ExtentReclaimer reclaimer, ClusterSettings cluster, LocalLockRegistry localLocks, Func<IReadOnlyCollection<string>, CancellationToken, Task<HashSet<string>>> existing, LoggingModule? logging, Action<Extent>? finishLater, Func<JobHostService> jobs, Func<CancellationToken, Task<long>> finishRead)
        {
            _FinishLater = finishLater;
            _Backups = backups;
            _Reclaimer = reclaimer ?? throw new ArgumentNullException(nameof(reclaimer));
            _Cluster = cluster ?? throw new ArgumentNullException(nameof(cluster));
            _LocalLocks = localLocks ?? throw new ArgumentNullException(nameof(localLocks));
            _Existing = existing ?? throw new ArgumentNullException(nameof(existing));
            _Logging = logging;
            _Jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
            _FinishRead = finishRead ?? throw new ArgumentNullException(nameof(finishRead));
            Handler = new ServiceJobHandler(
                new JobKindInfo { Kind = JobKinds.TombstoneSweep, Description = "Destroys deleted extents in batches: after FLUSHDB and FLUSHALL, and what a stopped controller left.", Unit = "extents" },
                _ => 1, (context, token) => RunStepAsync(context, null, token), null, settings => new JobScheduleDefinition[]
                {
                    new JobScheduleDefinition { Name = _ScheduleName, Kind = JobKinds.TombstoneSweep, Description = "Destroys the deleted extents that a stopped controller left, in every container.", IntervalSeconds = settings.Cluster.JanitorIntervalSeconds }
                });
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// The handler of <c>TombstoneSweep</c> jobs. The job's container is the one to sweep; without one, all are.
        /// </summary>
        internal ServiceJobHandler Handler { get; }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop the work in the background. What is left waits for its job, or for the recurring sweep.
        /// </summary>
        public void Dispose()
        {
            _Stopping.Cancel();
            _Work.Wait(TimeSpan.FromSeconds(5));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Destroy the deleted extents of a container in the background.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        internal void Start(string containerId)
        {
            Start(containerId, true);
        }

        private void Start(string containerId, bool flushed)
        {
            if (_Backups == null || _Stopping.IsCancellationRequested) return;
            lock (_Waiting)
            {
                if (flushed) _Flushed.Add(containerId);
                if (!_Waiting.Contains(containerId)) _Waiting.Add(containerId);
                if (_Running) return;
                _Running = true;
                using (ExecutionContext.SuppressFlow())
                {
                    _Work = Task.Run(RunAsync);
                }
            }
        }

        /// <summary>
        /// Destroy the deleted extents of a container in the background, and those given even if somebody still reads them: each
        /// as soon as its last reader is done. No job: a script may ask for this many times a second.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="deleted">Extents of the container whose deletion is committed.</param>
        internal void Start(string containerId, IReadOnlyList<Extent> deleted)
        {
            if (_Backups == null || _Stopping.IsCancellationRequested) return;
            lock (_Waiting)
            {
                if (!_Followed.TryGetValue(containerId, out List<Extent>? followed))
                {
                    followed = new List<Extent>();
                    _Followed[containerId] = followed;
                }
                for (int i = 0; i < deleted.Count && _FollowedCount < _MostFollowed; i++)
                {
                    followed.Add(deleted[i]);
                    _FollowedCount++;
                }
                Start(containerId, false);
            }
        }

        /// <summary>
        /// Destroy deleted extents. Those that somebody reads, or that another session is about to destroy, are left out.
        /// </summary>
        /// <param name="containerId">Container identifier, or null for all.</param>
        /// <param name="longest">When to stop before the end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when it stopped before the end.</returns>
        internal Task<bool> SweepAsync(string? containerId, TimeSpan longest, CancellationToken token)
        {
            return SweepAsync(containerId, longest, null, null, token);
        }

        #endregion

        #region Private-Methods

        private async Task<bool> SweepAsync(string? containerId, TimeSpan longest, HashSet<string>? taken, Func<int, Task>? progress, CancellationToken token)
        {
            if (_Backups == null) return true;
            long start = Stopwatch.GetTimestamp();
            IReadOnlyList<string> containers = containerId == null ? await _Backups.ListTombstoneContainersAsync(token).ConfigureAwait(false) : new string[] { containerId };
            foreach (string container in containers)
            {
                Extent? last = null;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (Stopwatch.GetElapsedTime(start) > longest) return false;
                    IReadOnlyList<Extent> page = await _Backups.ListTombstonesAsync(container, last, _BatchSize, _Cluster.DeleteCoordinationMode == DeleteCoordinationModeEnum.Local, token).ConfigureAwait(false);
                    if (page.Count == 0) break;

                    List<Extent> batch = new List<Extent>(page.Count);
                    long members = 0;
                    foreach (Extent row in page)
                    {
                        members += row.MemberCount;
                        if (batch.Count > 0 && members > _MaxMembers) break;
                        batch.Add(row);
                    }
                    last = batch[batch.Count - 1];
                    if (_Cluster.DeleteCoordinationMode == DeleteCoordinationModeEnum.Local) await SweepLockedAsync(batch, taken, token).ConfigureAwait(false);
                    else
                    {
                        if (taken != null) foreach (Extent row in batch) taken.Add(row.Id);
                        await _Reclaimer.ReclaimBatchAsync(_Backups, batch, token).ConfigureAwait(false);
                    }
                    if (progress != null) await progress(batch.Count).ConfigureAwait(false);
                }
            }
            return true;
        }

        // One pass over the rows; a row that is read, or in another session's hands, is left out. After a takeover the rows that were
        // destroyed are gone, so the pass simply starts again.
        private async Task<JobStepResult> RunStepAsync(JobStepContext context, HashSet<string>? taken, CancellationToken token)
        {
            await context.CheckpointAsync("sweep-started").ConfigureAwait(false);
            await SweepAsync(context.Job.ContainerId, TimeSpan.MaxValue, taken, async count =>
            {
                await context.ReportAsync(count, null, 0, token).ConfigureAwait(false);
                await context.CheckpointAsync("sweep-batch").ConfigureAwait(false);
            }, token).ConfigureAwait(false);
            return JobStepResult.Done(context.Job.ContainerId == null ? await _FinishRead(token).ConfigureAwait(false) : 0);
        }

        // The job a flush asks for runs here. When another controller has it, that one runs it again for what this flush deleted.
        private async Task SweepAsJobAsync(string container, HashSet<string>? taken)
        {
            JobHostService jobs = _Jobs();
            JobCreate create = new JobCreate { Kind = JobKinds.TombstoneSweep, PurposeKey = container, ContainerId = container, Unit = "extents", Rerun = true };
            await jobs.PrepareRunAsync(create).ConfigureAwait(false);
            JobCreateResult created = await jobs.CreateAsync(create, _Stopping.Token).ConfigureAwait(false);
            if (!created.Created) return;
            ServiceJobHandler handler = new ServiceJobHandler(Handler.Describe(new PepperXSettings()), _ => 1, (context, token) => RunStepAsync(context, taken, token));
            await jobs.StartHere(created, handler).WaitAsync(_Stopping.Token).ConfigureAwait(false);
        }

        private async Task RunAsync()
        {
            while (true)
            {
                string container;
                bool flushed;
                List<Extent>? followed = null;
                lock (_Waiting)
                {
                    if (_Waiting.Count == 0 || _Stopping.IsCancellationRequested)
                    {
                        _Running = false;
                        return;
                    }
                    container = _Waiting[0];
                    _Waiting.RemoveAt(0);
                    flushed = _Flushed.Remove(container);
                    if (_Followed.Remove(container, out followed)) _FollowedCount -= followed.Count;
                }
                try
                {
                    // What was not taken is gone already, or somebody reads it.
                    HashSet<string>? taken = followed == null ? null : new HashSet<string>(StringComparer.Ordinal);
                    if (flushed) await SweepAsJobAsync(container, taken).ConfigureAwait(false);
                    else await SweepAsync(container, TimeSpan.MaxValue, taken, null, _Stopping.Token).ConfigureAwait(false);
                    if (followed == null || _FinishLater == null) continue;
                    followed.RemoveAll(row => taken!.Contains(row.Id));
                    if (followed.Count == 0) continue;
                    HashSet<string> left = await _Existing(followed.ConvertAll(row => row.Id), _Stopping.Token).ConfigureAwait(false);
                    foreach (Extent row in followed)
                    {
                        if (left.Contains(row.Id)) _FinishLater(row);
                    }
                }
                catch (Exception ex)
                {
                    _Logging?.Debug(_Header + "stopped, the recurring sweep does the rest: " + ex.Message);
                }
            }
        }

        private async Task SweepLockedAsync(List<Extent> rows, HashSet<string>? taken, CancellationToken token)
        {
            HashSet<string> held = new HashSet<string>(StringComparer.Ordinal);
            List<Extent> free = new List<Extent>(rows.Count);
            try
            {
                foreach (Extent row in rows)
                {
                    string key = ObjectDeleteService.LockKey(row.ContainerId, row.Key);
                    if (!held.Contains(key))
                    {
                        if (!_LocalLocks.TryEnterWrite(key)) continue;
                        held.Add(key);
                    }
                    free.Add(row);
                    taken?.Add(row.Id);
                }
                if (free.Count > 0) await _Reclaimer.ReclaimBatchAsync(_Backups!, free, token).ConfigureAwait(false);
            }
            finally
            {
                foreach (string key in held) _LocalLocks.ExitWrite(key);
            }
        }

        #endregion
    }
}
