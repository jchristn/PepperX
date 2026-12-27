namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;

    /// <summary>
    /// <see cref="IJobMethods"/> in process memory (archive/FILE_PROTOCOLS_PLAN.md F27): the same jobs, leases, fencing, purpose keys,
    /// backoff, and schedules as the Durable table, gone when the process ends (as is everything else in Memory mode). When built
    /// over a memory store, an object unlinked while open is a <c>DeferredDelete</c> job until it is freed, as in Durable mode.
    /// Thread-safe: one lock guards everything.
    /// </summary>
    public sealed class MemoryJobMethods : IJobMethods
    {
        #region Private-Members

        private const string _UnitObjects = "objects";
        private const int _MaxBackoffDoublings = 30;
        private const int _DeferredDeletePriority = 100;
        private const int _MaxErrorCodeLength = 32;

        private readonly object _Lock = new object();
        private readonly Dictionary<string, Job> _Jobs = new Dictionary<string, Job>(StringComparer.Ordinal);
        private readonly Dictionary<string, byte[]?> _Cursors = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        private readonly Dictionary<string, JobSchedule> _Schedules = new Dictionary<string, JobSchedule>(StringComparer.Ordinal);
        private readonly Dictionary<string, JobScheduleDefinition> _Defaults = new Dictionary<string, JobScheduleDefinition>(StringComparer.Ordinal);
        private readonly HashSet<string> _Reruns = new HashSet<string>(StringComparer.Ordinal);
        private readonly TimeProvider _Clock;
        private readonly MemoryStore? _Store;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Memory store whose unlinked objects become deferred-delete jobs, or null.</param>
        /// <param name="clock">Clock, or null for the system clock.</param>
        public MemoryJobMethods(MemoryStore? store = null, TimeProvider? clock = null)
        {
            _Clock = clock ?? TimeProvider.System;
            _Store = store;
            if (_Store != null)
            {
                _Store.Unlinked.Unlinked += OnUnlinked;
                _Store.Unlinked.Taken += OnTaken;
            }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task<JobCreateResult> CreateAsync(JobCreate create, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(create);
            lock (_Lock)
            {
                return Task.FromResult(CreateLocked(create));
            }
        }

        /// <inheritdoc />
        public Task<Job?> ClaimAsync(string kind, string nodeId, int leaseSeconds, string? jobId = null, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(kind)) throw new ArgumentNullException(nameof(kind));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            DateTime now = Now();
            lock (_Lock)
            {
                Job? pick = null;
                foreach (Job job in _Jobs.Values)
                {
                    if (!String.Equals(job.Kind, kind, StringComparison.Ordinal)) continue;
                    if (jobId != null && !String.Equals(job.Id, jobId, StringComparison.Ordinal)) continue;
                    if (job.NextAttemptUtc > now) continue;
                    bool claimable = job.State == JobStateEnum.Queued
                        || (job.State == JobStateEnum.Running && (!job.LeaseExpiresUtc.HasValue || job.LeaseExpiresUtc.Value < now));
                    if (!claimable) continue;
                    if (pick == null || Before(job, pick)) pick = job;
                }
                if (pick == null) return Task.FromResult<Job?>(null);
                pick.State = JobStateEnum.Running;
                pick.OwnerNodeId = nodeId;
                pick.LeaseExpiresUtc = now.AddSeconds(leaseSeconds);
                pick.LeaseEpoch++;
                pick.StartedUtc ??= now;
                pick.LastUpdateUtc = now;
                return Task.FromResult<Job?>(Copy(pick));
            }
        }

        /// <inheritdoc />
        public Task<bool> RenewAsync(string jobId, string nodeId, long leaseEpoch, int leaseSeconds, CancellationToken token = default)
        {
            lock (_Lock)
            {
                Job? job = Fenced(jobId, nodeId, leaseEpoch);
                if (job == null) return Task.FromResult(false);
                job.LeaseExpiresUtc = Now().AddSeconds(leaseSeconds);
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<JobSaveResult> SaveStepAsync(JobStepSave save, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(save);
            lock (_Lock)
            {
                Job? job = Fenced(save.JobId, save.NodeId, save.LeaseEpoch);
                if (job == null) return Task.FromResult(new JobSaveResult { Saved = false });
                Apply(job, save);
                job.LeaseExpiresUtc = Now().AddSeconds(save.LeaseSeconds);
                return Task.FromResult(new JobSaveResult { Saved = true, CancelRequested = job.CancelRequested });
            }
        }

        /// <inheritdoc />
        public Task<bool> CompleteAsync(JobStepSave save, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(save);
            lock (_Lock)
            {
                Job? job = Fenced(save.JobId, save.NodeId, save.LeaseEpoch);
                if (job == null) return Task.FromResult(false);
                Apply(job, save);
                Finish(job, JobStateEnum.Completed);
                job.Error = null;
                job.ErrorCode = null;
                job.Attempts = 0;
                if (_Reruns.Remove(job.Id))
                {
                    job.State = JobStateEnum.Queued;
                    job.CompletedUtc = null;
                    job.NextAttemptUtc = Now();
                }
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<JobStateEnum?> FailAsync(string jobId, string nodeId, long leaseEpoch, string error, string? errorCode, int maxAttempts, int backoffBaseSeconds, int backoffMaxSeconds, CancellationToken token = default)
        {
            lock (_Lock)
            {
                Job? job = Fenced(jobId, nodeId, leaseEpoch);
                if (job == null) return Task.FromResult<JobStateEnum?>(null);
                DateTime now = Now();
                int doublings = Math.Min(job.Attempts, _MaxBackoffDoublings);
                double delay = Math.Min(Math.Max(1, backoffMaxSeconds), Math.Max(1, backoffBaseSeconds) * Math.Pow(2, doublings));
                job.Attempts++;
                job.Error = error ?? String.Empty;
                job.ErrorCode = errorCode != null && errorCode.Length > _MaxErrorCodeLength ? errorCode.Substring(0, _MaxErrorCodeLength) : errorCode;
                job.OwnerNodeId = null;
                job.LeaseExpiresUtc = null;
                job.State = job.Attempts >= Math.Max(1, maxAttempts) ? JobStateEnum.Failed : JobStateEnum.Queued;
                job.NextAttemptUtc = now.AddSeconds(delay);
                job.LastUpdateUtc = now;
                return Task.FromResult<JobStateEnum?>(job.State);
            }
        }

        /// <inheritdoc />
        public Task<bool> DeferAsync(string jobId, string nodeId, long leaseEpoch, TimeSpan delay, CancellationToken token = default)
        {
            lock (_Lock)
            {
                Job? job = Fenced(jobId, nodeId, leaseEpoch);
                if (job == null) return Task.FromResult(false);
                DateTime now = Now();
                job.State = JobStateEnum.Queued;
                job.OwnerNodeId = null;
                job.LeaseExpiresUtc = null;
                job.NextAttemptUtc = now + (delay < TimeSpan.Zero ? TimeSpan.Zero : delay);
                job.LastUpdateUtc = now;
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<bool> EndCancelledAsync(string jobId, string nodeId, long leaseEpoch, CancellationToken token = default)
        {
            lock (_Lock)
            {
                Job? job = Fenced(jobId, nodeId, leaseEpoch);
                if (job == null) return Task.FromResult(false);
                Finish(job, JobStateEnum.Cancelled);
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<int> ReleaseAsync(string? jobId, string nodeId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            int released = 0;
            lock (_Lock)
            {
                DateTime now = Now();
                foreach (Job job in _Jobs.Values)
                {
                    if (job.State != JobStateEnum.Running || !String.Equals(job.OwnerNodeId, nodeId, StringComparison.Ordinal)) continue;
                    if (jobId != null && !String.Equals(job.Id, jobId, StringComparison.Ordinal)) continue;
                    job.State = JobStateEnum.Queued;
                    job.OwnerNodeId = null;
                    job.LeaseExpiresUtc = null;
                    job.LastUpdateUtc = now;
                    released++;
                }
            }
            return Task.FromResult(released);
        }

        /// <inheritdoc />
        public Task<Job?> ReadAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            lock (_Lock)
            {
                Job? job;
                return Task.FromResult(_Jobs.TryGetValue(id, out job) ? Copy(job) : null);
            }
        }

        /// <inheritdoc />
        public Task<EnumerationResult<Job>> EnumerateAsync(JobQuery query, string? containerId, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            DateTime started = DateTime.UtcNow;
            bool ascending = query.Ordering == EnumerationOrderEnum.CreatedAscending;
            List<Job> matches;
            lock (_Lock)
            {
                matches = _Jobs.Values.Where(j => Matches(j, query, containerId)).Select(Copy).ToList();
            }
            matches.Sort((a, b) =>
            {
                int c = a.CreatedUtc.CompareTo(b.CreatedUtc);
                if (c == 0) c = String.CompareOrdinal(a.Id, b.Id);
                return ascending ? c : -c;
            });
            int start = query.Skip;
            if (!String.IsNullOrEmpty(query.ContinuationToken))
            {
                int at = matches.FindIndex(j => String.Equals(j.Id, query.ContinuationToken, StringComparison.Ordinal));
                if (at < 0) throw new ArgumentException("ContinuationToken is not one that this list returned, or what it names is gone. Start again without it.");
                start = at + 1;
            }
            List<Job> page = matches.Skip(start).Take(query.MaxResults).ToList();
            long remaining = Math.Max(0, matches.Count - start - page.Count);
            return Task.FromResult(new EnumerationResult<Job>
            {
                StartUtc = started,
                EndUtc = DateTime.UtcNow,
                MaxResults = query.MaxResults,
                TotalRecords = matches.Count,
                RecordsRemaining = remaining,
                EndOfResults = remaining == 0,
                ContinuationToken = remaining == 0 || page.Count == 0 ? null : page[page.Count - 1].Id,
                Objects = page
            });
        }

        /// <inheritdoc />
        public Task<Job?> CancelAsync(string id, bool onWorker = false, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            lock (_Lock)
            {
                Job? job;
                if (!_Jobs.TryGetValue(id, out job)) return Task.FromResult<Job?>(null);
                if (IsOpen(job.State))
                {
                    job.CancelRequested = true;
                    job.LastUpdateUtc = Now();
                    if (job.State != JobStateEnum.Running && onWorker)
                    {
                        job.State = JobStateEnum.Queued;
                        job.NextAttemptUtc = Now();
                    }
                    else if (job.State != JobStateEnum.Running)
                    {
                        Finish(job, JobStateEnum.Cancelled);
                    }
                }
                return Task.FromResult<Job?>(Copy(job));
            }
        }

        /// <inheritdoc />
        public Task<Job?> ReadOpenAsync(string kind, string purposeKey, CancellationToken token = default)
        {
            lock (_Lock)
            {
                Job? open = _Jobs.Values.FirstOrDefault(j => IsOpen(j.State) && String.Equals(j.Kind, kind, StringComparison.Ordinal) && String.Equals(j.PurposeKey, purposeKey, StringComparison.Ordinal));
                return Task.FromResult(open == null ? null : Copy(open));
            }
        }

        /// <inheritdoc />
        public Task<Job?> ReadLastCompletedAsync(string kind, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(kind)) throw new ArgumentNullException(nameof(kind));
            lock (_Lock)
            {
                Job? last = _Jobs.Values.Where(j => j.State == JobStateEnum.Completed && String.Equals(j.Kind, kind, StringComparison.Ordinal)).MaxBy(j => j.CompletedUtc);
                return Task.FromResult(last == null ? null : Copy(last));
            }
        }

        /// <inheritdoc />
        public Task<bool> ExpediteAsync(string jobId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(jobId)) throw new ArgumentNullException(nameof(jobId));
            lock (_Lock)
            {
                if (!_Jobs.TryGetValue(jobId, out Job? job) || job.State != JobStateEnum.Queued) return Task.FromResult(false);
                job.NextAttemptUtc = Now();
                job.LastUpdateUtc = Now();
                return Task.FromResult(true);
            }
        }

        /// <inheritdoc />
        public Task<Dictionary<string, int>> CountClaimableAsync(CancellationToken token = default)
        {
            DateTime now = Now();
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
            lock (_Lock)
            {
                foreach (Job job in _Jobs.Values)
                {
                    if (job.NextAttemptUtc > now) continue;
                    if (job.State != JobStateEnum.Queued && !(job.State == JobStateEnum.Running && (!job.LeaseExpiresUtc.HasValue || job.LeaseExpiresUtc.Value < now))) continue;
                    counts[job.Kind] = counts.GetValueOrDefault(job.Kind) + 1;
                }
            }
            return Task.FromResult(counts);
        }

        /// <inheritdoc />
        public Task<Job?> RetryAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            lock (_Lock)
            {
                Job? job;
                if (!_Jobs.TryGetValue(id, out job)) return Task.FromResult<Job?>(null);
                if (job.State == JobStateEnum.Failed)
                {
                    DateTime now = Now();
                    job.State = JobStateEnum.Queued;
                    job.Attempts = 0;
                    job.Error = null;
                    job.ErrorCode = null;
                    job.NextAttemptUtc = now;
                    job.CompletedUtc = null;
                    job.LastUpdateUtc = now;
                }
                return Task.FromResult<Job?>(Copy(job));
            }
        }

        /// <inheritdoc />
        public Task<List<JobKindSummary>> SummaryAsync(CancellationToken token = default)
        {
            DateTime now = Now();
            Dictionary<string, JobKindSummary> byKind = new Dictionary<string, JobKindSummary>(StringComparer.Ordinal);
            Dictionary<string, DateTime> oldest = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            lock (_Lock)
            {
                foreach (Job job in _Jobs.Values)
                {
                    if (job.ParentJobId != null || !IsOpen(job.State)) continue;
                    JobKindSummary? summary;
                    if (!byKind.TryGetValue(job.Kind, out summary))
                    {
                        summary = new JobKindSummary { Kind = job.Kind };
                        byKind[job.Kind] = summary;
                        oldest[job.Kind] = job.CreatedUtc;
                    }
                    if (job.State == JobStateEnum.Queued) summary.Queued++;
                    else if (job.State == JobStateEnum.Running) summary.Running++;
                    else summary.Failed++;
                    if (job.CreatedUtc < oldest[job.Kind]) oldest[job.Kind] = job.CreatedUtc;
                }
            }
            List<JobKindSummary> list = new List<JobKindSummary>();
            foreach (KeyValuePair<string, JobKindSummary> pair in byKind.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                pair.Value.LagSeconds = Math.Max(0, (now - oldest[pair.Key]).TotalSeconds);
                list.Add(pair.Value);
            }
            return Task.FromResult(list);
        }

        /// <inheritdoc />
        public Task<int> SweepAsync(IReadOnlyCollection<string> kinds, int retentionHours, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(kinds);
            HashSet<string> set = new HashSet<string>(kinds, StringComparer.Ordinal);
            DateTime cutoff = Now().AddHours(-retentionHours);
            DateTime idle = Now().AddMinutes(-JobKinds.IdleRunRetentionMinutes);
            int removed = 0;
            lock (_Lock)
            {
                List<string> doomed = _Jobs.Values
                    .Where(j => set.Contains(j.Kind) && (j.State == JobStateEnum.Completed || j.State == JobStateEnum.Cancelled) && j.CompletedUtc.HasValue
                        && (j.CompletedUtc.Value < cutoff || (j.ScheduleId != null && j.UnitsDone == 0 && j.CompletedUtc.Value < idle)))
                    .Select(j => j.Id).ToList();
                foreach (string id in doomed)
                {
                    _Jobs.Remove(id);
                    _Cursors.Remove(id);
                    removed++;
                }
            }
            return Task.FromResult(removed);
        }

        /// <inheritdoc />
        public Task<JobSchedule> EnsureScheduleAsync(JobScheduleDefinition definition, DateTime firstRunUtc, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(definition);
            if (String.IsNullOrEmpty(definition.Name)) throw new ArgumentException("A schedule needs a name.");
            lock (_Lock)
            {
                DateTime now = Now();
                JobSchedule? schedule = _Schedules.Values.FirstOrDefault(s => String.Equals(s.Name, definition.Name, StringComparison.Ordinal));
                _Defaults[definition.Name] = definition;
                if (schedule == null)
                {
                    schedule = new JobSchedule
                    {
                        Id = IdGenerator.GenerateJobScheduleId(),
                        Name = definition.Name,
                        CreatedUtc = now,
                        NextRunUtc = firstRunUtc
                    };
                    _Schedules[schedule.Id] = schedule;
                }
                else if (!schedule.Overridden && firstRunUtc < schedule.NextRunUtc)
                {
                    schedule.NextRunUtc = firstRunUtc;
                }
                schedule.Kind = definition.Kind;
                schedule.Description = definition.Description ?? String.Empty;
                schedule.Payload = definition.Payload == null ? null : (JsonObject)definition.Payload.DeepClone();
                if (!schedule.Overridden)
                {
                    schedule.Enabled = definition.Enabled;
                    schedule.IntervalSeconds = definition.IntervalSeconds;
                    schedule.Cron = definition.Cron;
                }
                schedule.LastUpdateUtc = now;
                return Task.FromResult(CopySchedule(schedule));
            }
        }

        /// <inheritdoc />
        public Task<List<JobSchedule>> ListSchedulesAsync(CancellationToken token = default)
        {
            lock (_Lock)
            {
                return Task.FromResult(_Schedules.Values.OrderBy(s => s.Name, StringComparer.Ordinal).Select(CopySchedule).ToList());
            }
        }

        /// <inheritdoc />
        public Task<JobSchedule?> ReadScheduleAsync(string idOrName, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(idOrName)) throw new ArgumentNullException(nameof(idOrName));
            lock (_Lock)
            {
                JobSchedule? schedule = Find(idOrName);
                return Task.FromResult(schedule == null ? null : CopySchedule(schedule));
            }
        }

        /// <inheritdoc />
        public Task<JobSchedule?> UpdateScheduleAsync(string id, JobScheduleUpdateRequest update, DateTime nextRunUtc, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            ArgumentNullException.ThrowIfNull(update);
            lock (_Lock)
            {
                JobSchedule? schedule;
                if (!_Schedules.TryGetValue(id, out schedule)) return Task.FromResult<JobSchedule?>(null);
                if (update.Reset)
                {
                    JobScheduleDefinition? definition;
                    schedule.Overridden = false;
                    if (_Defaults.TryGetValue(schedule.Name, out definition))
                    {
                        schedule.Enabled = definition.Enabled;
                        schedule.IntervalSeconds = definition.IntervalSeconds;
                        schedule.Cron = definition.Cron;
                    }
                }
                else if (update.Enabled.HasValue || update.IntervalSeconds.HasValue || update.Cron != null)
                {
                    if (update.Enabled.HasValue) schedule.Enabled = update.Enabled.Value;
                    if (update.IntervalSeconds.HasValue)
                    {
                        schedule.IntervalSeconds = update.IntervalSeconds.Value;
                        schedule.Cron = null;
                    }
                    else if (update.Cron != null)
                    {
                        schedule.Cron = update.Cron.Trim();
                        schedule.IntervalSeconds = null;
                    }
                    schedule.Overridden = true;
                }
                schedule.NextRunUtc = nextRunUtc;
                schedule.LastUpdateUtc = Now();
                return Task.FromResult<JobSchedule?>(CopySchedule(schedule));
            }
        }

        /// <inheritdoc />
        public Task<JobCreateResult?> FireScheduleAsync(string id, DateTime observedNextRunUtc, DateTime nextRunUtc, JobCreate run, bool force, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            ArgumentNullException.ThrowIfNull(run);
            lock (_Lock)
            {
                JobSchedule? schedule;
                if (!_Schedules.TryGetValue(id, out schedule)) return Task.FromResult<JobCreateResult?>(null);
                DateTime now = Now();
                if (!force && (schedule.NextRunUtc != observedNextRunUtc || schedule.NextRunUtc > now || !schedule.Enabled)) return Task.FromResult<JobCreateResult?>(null);
                if (!force) schedule.NextRunUtc = nextRunUtc;
                schedule.LastRunUtc = now;
                schedule.LastUpdateUtc = now;
                JobCreateResult result = CreateLocked(run);
                if (result.Created)
                {
                    schedule.Runs++;
                    schedule.LastJobId = result.Job.Id;
                }
                else
                {
                    schedule.Skipped++;
                }
                return Task.FromResult<JobCreateResult?>(result);
            }
        }

        /// <inheritdoc />
        public Task RecordScheduleResultAsync(string scheduleId, string jobId, JobStateEnum result, string? error, CancellationToken token = default)
        {
            lock (_Lock)
            {
                JobSchedule? schedule;
                if (!_Schedules.TryGetValue(scheduleId, out schedule)) return Task.CompletedTask;
                schedule.LastResult = result;
                if (result == JobStateEnum.Failed)
                {
                    schedule.LastError = error;
                    schedule.Failures++;
                }
                schedule.LastCompletedUtc = Now();
                schedule.LastUpdateUtc = schedule.LastCompletedUtc.Value;
            }
            return Task.CompletedTask;
        }

        #endregion

        #region Private-Methods

        private DateTime Now()
        {
            return _Clock.GetUtcNow().UtcDateTime;
        }

        private JobCreateResult CreateLocked(JobCreate create)
        {
            if (String.IsNullOrEmpty(create.Kind)) throw new ArgumentException("A job needs a kind.");
            if (create.PurposeKey != null)
            {
                foreach (Job open in _Jobs.Values)
                {
                    if (IsOpen(open.State) && String.Equals(open.Kind, create.Kind, StringComparison.Ordinal)
                        && String.Equals(open.PurposeKey, create.PurposeKey, StringComparison.Ordinal))
                    {
                        if (create.Rerun) RerunLocked(open);
                        return new JobCreateResult { Job = Copy(open), Created = false };
                    }
                }
            }
            DateTime now = Now();
            Job job = new Job
            {
                Id = IdGenerator.GenerateJobId(),
                Kind = create.Kind,
                State = JobStateEnum.Queued,
                Priority = create.Priority,
                ParentJobId = create.ParentJobId,
                ScheduleId = create.ScheduleId,
                PurposeKey = create.PurposeKey,
                TenantId = create.TenantId,
                ContainerId = create.ContainerId,
                ObjectId = create.ObjectId,
                NodeId = create.NodeId,
                Payload = create.Payload == null ? null : (JsonObject)create.Payload.DeepClone(),
                Unit = create.Unit,
                UnitsTotal = create.UnitsTotal,
                BytesTotal = create.BytesTotal,
                NextAttemptUtc = create.NotBeforeUtc.HasValue ? DateTime.SpecifyKind(create.NotBeforeUtc.Value, DateTimeKind.Utc) : now,
                CreatedUtc = now,
                LastUpdateUtc = now
            };
            if (create.ClaimNodeId != null)
            {
                job.State = JobStateEnum.Running;
                job.OwnerNodeId = create.ClaimNodeId;
                job.LeaseEpoch = 1;
                job.LeaseExpiresUtc = now.AddSeconds(create.ClaimLeaseSeconds);
                job.StartedUtc = now;
            }
            if (job.ContainerId != null && _Store != null) job.ContainerName = _Store.GetContainer(job.ContainerId)?.GetName();
            _Jobs[job.Id] = job;
            _Cursors[job.Id] = null;
            return new JobCreateResult { Job = Copy(job), Created = true };
        }

        private void RerunLocked(Job open)
        {
            if (open.State == JobStateEnum.Running)
            {
                _Reruns.Add(open.Id);
                return;
            }
            bool failed = open.State == JobStateEnum.Failed;
            if (failed || open.Attempts == 0) open.NextAttemptUtc = Now();
            if (failed) open.Attempts = 0;
            open.State = JobStateEnum.Queued;
        }

        private Job? Fenced(string jobId, string nodeId, long leaseEpoch)
        {
            if (String.IsNullOrEmpty(jobId)) throw new ArgumentNullException(nameof(jobId));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            Job? job;
            if (!_Jobs.TryGetValue(jobId, out job)) return null;
            if (job.State != JobStateEnum.Running || job.LeaseEpoch != leaseEpoch || !String.Equals(job.OwnerNodeId, nodeId, StringComparison.Ordinal)) return null;
            return job;
        }

        private void Apply(Job job, JobStepSave save)
        {
            if (save.SetCursor) _Cursors[job.Id] = save.Cursor == null ? null : (byte[])save.Cursor.Clone();
            job.UnitsDone += save.UnitsDone;
            if (save.UnitsTotal.HasValue) job.UnitsTotal = save.UnitsTotal.Value;
            job.BytesDone += save.BytesDone;
            if (save.BytesTotal.HasValue) job.BytesTotal = save.BytesTotal.Value;
            if (save.Payload != null) job.Payload = (JsonObject)save.Payload.DeepClone();
            job.LastUpdateUtc = Now();
        }

        private void Finish(Job job, JobStateEnum state)
        {
            DateTime now = Now();
            job.State = state;
            job.CompletedUtc = now;
            job.LastUpdateUtc = now;
            job.OwnerNodeId = null;
            job.LeaseExpiresUtc = null;
        }

        private JobSchedule? Find(string idOrName)
        {
            JobSchedule? schedule;
            if (_Schedules.TryGetValue(idOrName, out schedule)) return schedule;
            return _Schedules.Values.FirstOrDefault(s => String.Equals(s.Name, idOrName, StringComparison.Ordinal));
        }

        private void OnUnlinked(MemoryUnlinkedObject item)
        {
            JsonObject payload = new JsonObject
            {
                ["KeyBase64"] = RedisKeyCodec.ToBase64(item.Key),
                ["SizeBytes"] = item.Row.SizeBytes
            };
            lock (_Lock)
            {
                CreateLocked(new JobCreate
                {
                    Kind = JobKinds.DeferredDelete,
                    PurposeKey = item.Row.ObjectId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Priority = _DeferredDeletePriority,
                    ContainerId = item.Row.ContainerId,
                    ObjectId = item.Row.ObjectId,
                    Unit = _UnitObjects,
                    UnitsTotal = 1,
                    BytesTotal = item.Row.SizeBytes,
                    Payload = payload
                });
            }
        }

        private void OnTaken(Extent row)
        {
            string purpose = row.ObjectId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            lock (_Lock)
            {
                foreach (Job job in _Jobs.Values)
                {
                    if (!IsOpen(job.State) || !String.Equals(job.Kind, JobKinds.DeferredDelete, StringComparison.Ordinal)
                        || !String.Equals(job.PurposeKey, purpose, StringComparison.Ordinal)) continue;
                    job.UnitsDone = 1;
                    job.BytesDone = job.BytesTotal;
                    job.Error = null;
                    job.ErrorCode = null;
                    Finish(job, JobStateEnum.Completed);
                }
            }
        }

        private Job Copy(Job job)
        {
            byte[]? cursor;
            _Cursors.TryGetValue(job.Id, out cursor);
            Job copy = (Job)job.CloneShallow();
            copy.Payload = job.Payload == null ? null : (JsonObject)job.Payload.DeepClone();
            copy.Cursor = cursor == null ? null : Convert.ToBase64String(cursor);
            if (copy.UnitsTotal > 0) copy.Progress = Math.Min(1.0, (double)copy.UnitsDone / copy.UnitsTotal);
            else if (copy.BytesTotal > 0) copy.Progress = Math.Min(1.0, (double)copy.BytesDone / copy.BytesTotal);
            else copy.Progress = 0;
            if (copy.State == JobStateEnum.Completed) copy.Progress = 1.0;
            return copy;
        }

        private static JobSchedule CopySchedule(JobSchedule schedule)
        {
            JobSchedule copy = (JobSchedule)schedule.CloneShallow();
            copy.Payload = schedule.Payload == null ? null : (JsonObject)schedule.Payload.DeepClone();
            return copy;
        }

        private static bool IsOpen(JobStateEnum state)
        {
            return state == JobStateEnum.Queued || state == JobStateEnum.Running || state == JobStateEnum.Failed;
        }

        private static bool Before(Job a, Job b)
        {
            if (a.Priority != b.Priority) return a.Priority < b.Priority;
            if (a.CreatedUtc != b.CreatedUtc) return a.CreatedUtc < b.CreatedUtc;
            return String.CompareOrdinal(a.Id, b.Id) < 0;
        }

        private static bool Matches(Job job, JobQuery query, string? containerId)
        {
            if (query.ParentJobId == null ? job.ParentJobId != null : !String.Equals(job.ParentJobId, query.ParentJobId, StringComparison.Ordinal)) return false;
            if (query.Kind != null && !String.Equals(job.Kind, query.Kind, StringComparison.Ordinal)) return false;
            if (query.State.HasValue && job.State != query.State.Value) return false;
            if (query.Container != null && !String.Equals(job.ContainerId, containerId ?? String.Empty, StringComparison.Ordinal)) return false;
            if (query.TenantId != null && !String.Equals(job.TenantId, query.TenantId, StringComparison.Ordinal)) return false;
            if (query.ScheduleId != null && !String.Equals(job.ScheduleId, query.ScheduleId, StringComparison.Ordinal)) return false;
            if (query.CreatedAfterUtc.HasValue && job.CreatedUtc <= query.CreatedAfterUtc.Value) return false;
            if (query.CreatedBeforeUtc.HasValue && job.CreatedUtc >= query.CreatedBeforeUtc.Value) return false;
            return true;
        }

        #endregion
    }
}
