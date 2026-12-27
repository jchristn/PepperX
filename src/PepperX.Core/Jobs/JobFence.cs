namespace PepperX.Core.Jobs
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// The lease of the job step that is running, carried with its execution context (archive/FILE_PROTOCOLS_PLAN.md F27). A transaction
    /// that writes user data checks it before it commits: the job row is locked for share, so a takeover waits for the commit, and
    /// a controller that lost the job (paused past its lease) rolls back instead of writing after its successor. Outside a job
    /// there is no fence and the check costs nothing.
    /// </summary>
    public sealed class JobFence
    {
        #region Public-Members

        /// <summary>
        /// The fence of the step this code runs in, or null.
        /// </summary>
        public static JobFence? Current
        {
            get
            {
                return _Current.Value;
            }
            internal set
            {
                _Current.Value = value;
            }
        }

        /// <summary>
        /// Job.
        /// </summary>
        public string JobId { get; }

        /// <summary>
        /// The controller that claimed it.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// Epoch of the claim.
        /// </summary>
        public long LeaseEpoch { get; }

        /// <summary>
        /// Progress the next record's own transaction saves with it (<see cref="CommitAsync"/>), so that a takeover starts exactly
        /// after the last record that was written, or null.
        /// </summary>
        internal JobStepSave? Pending { get; set; } = null;

        /// <summary>
        /// Whether a transaction saved <see cref="Pending"/>.
        /// </summary>
        internal bool PendingSaved { get; set; } = false;

        #endregion

        #region Private-Members

        private const string _Check = "SELECT 1 FROM storage_jobs WHERE id = @id AND node_id = @node AND lease_epoch = @epoch AND state = 'Running' FOR SHARE;";
        private static readonly AsyncLocal<JobFence?> _Current = new AsyncLocal<JobFence?>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="jobId">Job.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="leaseEpoch">Epoch of the claim.</param>
        public JobFence(string jobId, string nodeId, long leaseEpoch)
        {
            if (String.IsNullOrEmpty(jobId)) throw new ArgumentNullException(nameof(jobId));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            JobId = jobId;
            NodeId = nodeId;
            LeaseEpoch = leaseEpoch;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// In a transaction of the running step, check that this controller still holds the job, and keep it from being taken over
        /// until the transaction ends. Does nothing outside a job. For READ COMMITTED transactions.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="JobLeaseLostException">The job is no longer held.</exception>
        public static Task CheckAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken token = default)
        {
            JobFence? fence = _Current.Value;
            return fence == null ? Task.CompletedTask : fence.VerifyAsync(connection, transaction, token);
        }

        /// <summary>
        /// Just before a record's transaction commits: save the step's pending progress in it, or, when there is none, check the
        /// lease as <see cref="CheckAsync"/> does. Does nothing outside a job.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="JobLeaseLostException">The job is no longer held.</exception>
        public static Task CommitAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken token = default)
        {
            JobFence? fence = _Current.Value;
            if (fence == null) return Task.CompletedTask;
            return fence.Pending == null || fence.PendingSaved ? fence.VerifyAsync(connection, transaction, token) : fence.SaveAsync(connection, transaction, fence.Pending, token);
        }

        /// <summary>
        /// Do work that comes before a record's own write, in transactions of its own: they check the lease, but must not save the
        /// record's progress, or a crash before the record is written would leave it out.
        /// </summary>
        /// <param name="work">Work.</param>
        /// <returns>Task.</returns>
        internal static async Task BeforeRecordAsync(Func<Task> work)
        {
            JobFence? fence = _Current.Value;
            JobStepSave? pending = fence == null || fence.PendingSaved ? null : fence.Pending;
            if (pending == null)
            {
                await work().ConfigureAwait(false);
                return;
            }
            fence!.Pending = null;
            try
            {
                await work().ConfigureAwait(false);
            }
            finally
            {
                fence.Pending = pending;
            }
        }

        /// <summary>
        /// Add the check that <see cref="CheckAsync"/> makes to a batch, as its last command, which saves a round trip. Outside a job,
        /// and when a step's progress is still to be saved with the record, the batch stays as it is and <see cref="CommitAsync"/>
        /// has the work to do.
        /// </summary>
        /// <param name="batch">Batch of a transaction.</param>
        /// <returns>The fence whose check was added, for <see cref="RequireHeldAsync"/>, or null.</returns>
        internal static JobFence? AddCheck(NpgsqlBatch batch)
        {
            JobFence? fence = _Current.Value;
            if (fence == null || (fence.Pending != null && !fence.PendingSaved)) return null;
            NpgsqlBatchCommand check = new NpgsqlBatchCommand(_Check);
            fence.Bind(check.Parameters);
            batch.BatchCommands.Add(check);
            return fence;
        }

        /// <summary>
        /// Read the answer of the check that <see cref="AddCheck"/> added, from a reader at the result before it.
        /// </summary>
        /// <param name="reader">Reader of the batch.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="JobLeaseLostException">The job is no longer held.</exception>
        internal async Task RequireHeldAsync(NpgsqlDataReader reader, CancellationToken token)
        {
            if (!await reader.NextResultAsync(token).ConfigureAwait(false) || !await reader.ReadAsync(token).ConfigureAwait(false)) throw new JobLeaseLostException(JobId);
        }

        #endregion

        #region Private-Methods

        private void Bind(NpgsqlParameterCollection parameters)
        {
            parameters.AddWithValue("id", JobId);
            parameters.AddWithValue("node", NodeId);
            parameters.AddWithValue("epoch", LeaseEpoch);
        }

        private async Task SaveAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, JobStepSave save, CancellationToken token)
        {
            if (!await PostgresqlJobMethods.SaveProgressAsync(connection, transaction, save, token).ConfigureAwait(false)) throw new JobLeaseLostException(JobId);
            PendingSaved = true;
        }

        private async Task VerifyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(_Check, connection, transaction))
            {
                Bind(cmd.Parameters);
                object? held = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (held == null || held is DBNull) throw new JobLeaseLostException(JobId);
            }
        }

        #endregion
    }
}
