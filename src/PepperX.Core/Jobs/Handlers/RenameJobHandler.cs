namespace PepperX.Core.Jobs.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// The <c>Rename</c> kind (archive/FILE_PROTOCOLS_PLAN.md F25, F27): rewrites the stored keys under a renamed folder, in byte order of
    /// the key relative to the folder, <c>Files.RenameBatchKeys</c> names at a time. A rename of a folder with names under it
    /// creates the job in the rename's transaction (the database does); each step is one batch, which rewrites the keys,
    /// advances the cursor, and counts its progress in one transaction fenced by the lease epoch. Its payload has the old and
    /// new prefixes (<c>OldPrefixBase64</c>, <c>NewPrefixBase64</c>), how many times the folder moved while the job was open
    /// (<c>Moves</c>), and the rows rewritten and batches run (<c>Rewritten</c>, <c>Batches</c>). A rename job cannot be
    /// cancelled: until it completes, readers of stored keys pay for its catch-up.
    /// </summary>
    public sealed class RenameJobHandler : IJobHandler
    {
        #region Private-Members

        private readonly IMetadataDatabaseDriver _Db;
        private readonly PepperXSettings _Settings;

        #endregion

        #region Public-Members

        /// <inheritdoc />
        public string Kind
        {
            get
            {
                return JobKinds.Rename;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="settings">Settings.</param>
        public RenameJobHandler(IMetadataDatabaseDriver db, PepperXSettings settings)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public JobKindInfo Describe(PepperXSettings settings)
        {
            return new JobKindInfo
            {
                Kind = JobKinds.Rename,
                Description = "Rewrites the stored keys under a renamed folder, so that readers of stored keys need no catch-up (F25).",
                Unit = "keys",
                Cancellable = false,
                Retryable = true,
                Concurrency = settings.Files.RenameWorkers
            };
        }

        /// <inheritdoc />
        public IReadOnlyList<JobScheduleDefinition> Schedules(PepperXSettings settings)
        {
            return Array.Empty<JobScheduleDefinition>();
        }

        /// <inheritdoc />
        public async Task<JobStepResult> RunStepAsync(JobStepContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (_Db.RenameJobs == null) return JobStepResult.Lost();
            int batch = context.BatchSize > 0 ? context.BatchSize : _Settings.Files.RenameBatchKeys;
            RenameJobBatchResult result = await _Db.RenameJobs.RunBatchAsync(context.Job.Id, context.NodeId, context.LeaseEpoch, batch, context.LeaseSeconds, token).ConfigureAwait(false);
            JobStepResult step;
            switch (result.Status)
            {
                case RenameJobBatchStatusEnum.Done:
                    step = JobStepResult.Done(result.Visited);
                    break;
                case RenameJobBatchStatusEnum.More:
                    step = JobStepResult.More(null, result.Visited);
                    break;
                case RenameJobBatchStatusEnum.Busy:
                    return JobStepResult.Busy(TimeSpan.FromMilliseconds(FilesSettings.RenameBusyBackoffMs));
                default:
                    // Completed by a reader's catch-up, or taken over: release the old prefixes if nothing is open any more.
                    await _Db.RenameJobs.SweepPrefixesAsync(token).ConfigureAwait(false);
                    return JobStepResult.Lost();
            }
            step.Saved = true;
            return step;
        }

        #endregion
    }
}
