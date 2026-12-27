namespace PepperX.Core.Jobs
{
    using System;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// What a handler's step knows (archive/FILE_PROTOCOLS_PLAN.md F27): the job as of its last save, the controller that holds it, and
    /// the epoch of its claim (a handler that writes the job itself, in the transaction of its batch, fences that write with it).
    /// </summary>
    public sealed class JobStepContext
    {
        #region Public-Members

        /// <summary>
        /// The job as of its last save (cursor, progress, payload).
        /// </summary>
        public Job Job { get; }

        /// <summary>
        /// The saved cursor, decoded, or null at the start.
        /// </summary>
        public byte[]? Cursor { get; }

        /// <summary>
        /// The controller that holds the job.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// Epoch of the claim.
        /// </summary>
        public long LeaseEpoch { get; }

        /// <summary>
        /// Seconds a renewal of the lease lasts.
        /// </summary>
        public int LeaseSeconds { get; }

        /// <summary>
        /// A batch size that overrides the kind's setting for this step (tests and tools), or 0.
        /// </summary>
        public int BatchSize { get; }

        /// <summary>
        /// Steps this controller has run of the job since it claimed it.
        /// </summary>
        public int Step { get; }

        /// <summary>
        /// What the handler keeps between the steps of one claim (a parsed export, a map), or null at the first step. Only a cache:
        /// a controller that takes the job over starts without it. Disposed with the claim when it can be.
        /// </summary>
        public object? State
        {
            get
            {
                return _Claim.State;
            }
            set
            {
                _Claim.State = value;
            }
        }

        #endregion

        #region Private-Members

        private readonly JobClaim _Claim;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="job">Job.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="leaseEpoch">Epoch of the claim.</param>
        /// <param name="leaseSeconds">Lease length.</param>
        /// <param name="batchSize">Batch size override, or 0.</param>
        /// <param name="step">Steps run since the claim.</param>
        public JobStepContext(Job job, string nodeId, long leaseEpoch, int leaseSeconds, int batchSize, int step)
            : this(job, nodeId, leaseEpoch, leaseSeconds, batchSize, step, new JobClaim(null, null, null))
        {
        }

        internal JobStepContext(Job job, string nodeId, long leaseEpoch, int leaseSeconds, int batchSize, int step, JobClaim claim)
        {
            Job = job ?? throw new ArgumentNullException(nameof(job));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            NodeId = nodeId;
            LeaseEpoch = leaseEpoch;
            LeaseSeconds = leaseSeconds;
            BatchSize = batchSize;
            Step = step;
            _Claim = claim ?? throw new ArgumentNullException(nameof(claim));
            Cursor = String.IsNullOrEmpty(job.Cursor) ? null : Convert.FromBase64String(job.Cursor);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Report progress inside a long step, fenced by the lease. The cursor is not moved: a takeover still repeats the step.
        /// </summary>
        /// <param name="unitsDone">Units done since the last report.</param>
        /// <param name="unitsTotal">Units in all, or null to keep it.</param>
        /// <param name="bytesDone">Bytes done since the last report.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="Exceptions.JobLeaseLostException">The job is no longer held, or its cancel was asked for.</exception>
        public Task ReportAsync(long unitsDone, long? unitsTotal, long bytesDone, CancellationToken token)
        {
            return _Claim.Report == null ? Task.CompletedTask : _Claim.Report(unitsDone, unitsTotal, bytesDone, token);
        }

        /// <summary>
        /// Write one record together with the progress up to and with it: the record's own transaction saves the progress
        /// (<see cref="JobFence.CommitAsync"/>), so after a crash the next holder goes on exactly after the last record written, and
        /// writes none twice. When the write had no transaction (Memory mode), the progress is saved right after it.
        /// </summary>
        /// <param name="cursor">The cursor after this record.</param>
        /// <param name="units">Units done since the last save, with this record.</param>
        /// <param name="bytes">Bytes done since the last save, with this record.</param>
        /// <param name="payload">The new payload, or null to keep it.</param>
        /// <param name="write">Writes the record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task. When it throws, nothing was saved.</returns>
        public async Task WriteAsync(byte[] cursor, long units, long bytes, JsonObject? payload, Func<Task> write, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(write);
            JobStepSave save = new JobStepSave
            {
                JobId = Job.Id,
                NodeId = NodeId,
                LeaseEpoch = LeaseEpoch,
                LeaseSeconds = LeaseSeconds,
                SetCursor = true,
                Cursor = cursor,
                UnitsDone = units,
                BytesDone = bytes,
                Payload = payload
            };
            JobFence? fence = JobFence.Current;
            bool saved = false;
            if (fence == null)
            {
                await write().ConfigureAwait(false);
            }
            else
            {
                fence.Pending = save;
                fence.PendingSaved = false;
                try
                {
                    await write().ConfigureAwait(false);
                    saved = fence.PendingSaved;
                }
                finally
                {
                    fence.Pending = null;
                }
            }
            if (!saved && _Claim.Save != null) await _Claim.Save(save, token).ConfigureAwait(false);
            Job.Cursor = Convert.ToBase64String(cursor);
            Job.UnitsDone += units;
            Job.BytesDone += bytes;
            if (payload != null) Job.Payload = payload;
        }

        /// <summary>
        /// Name a point in the step where a crash leaves a distinct state behind. Does nothing in service; the kill tests stop the
        /// controller here.
        /// </summary>
        /// <param name="point">Point.</param>
        /// <returns>Task.</returns>
        public Task CheckpointAsync(string point)
        {
            return _Claim.Checkpoint == null ? Task.CompletedTask : _Claim.Checkpoint(this, point);
        }

        #endregion
    }
}
