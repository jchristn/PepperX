namespace PepperX.Core.Jobs.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;

    /// <summary>
    /// The <c>DeferredDelete</c> kind (archive/FILE_PROTOCOLS_PLAN.md F26, F27): one job for each object whose last name went while a file
    /// client held it open. The database creates the job when it unlinks the object (scoped to its container and object ID, with
    /// its last name and size in the payload: <c>KeyBase64</c>, <c>SizeBytes</c>) and completes it when the object is freed by
    /// whatever frees it (the last close, this job, or its container's delete). Each step frees the object if no live handle
    /// holds it (handles of a controller whose lease lapsed no longer count); otherwise the job waits
    /// <c>Files.DeferredDeleteIntervalSeconds</c> and looks again. It cannot be cancelled: the content would then stay until a
    /// close.
    /// </summary>
    public sealed class DeferredDeleteJobHandler : IJobHandler
    {
        #region Private-Members

        private readonly FsHandleService _Handles;
        private readonly PepperXSettings _Settings;

        #endregion

        #region Public-Members

        /// <inheritdoc />
        public string Kind
        {
            get
            {
                return JobKinds.DeferredDelete;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="handles">The controller's handle service (frees an unlinked object no live handle holds).</param>
        /// <param name="settings">Settings.</param>
        public DeferredDeleteJobHandler(FsHandleService handles, PepperXSettings settings)
        {
            _Handles = handles ?? throw new ArgumentNullException(nameof(handles));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public JobKindInfo Describe(PepperXSettings settings)
        {
            return new JobKindInfo
            {
                Kind = JobKinds.DeferredDelete,
                Description = "Frees an object unlinked while a file client held it open, once no live handle holds it (F26).",
                Unit = "objects",
                Cancellable = false,
                Retryable = true,
                Concurrency = _Handles.Enabled ? settings.Files.DeferredDeleteWorkers : 0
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
            if (String.IsNullOrEmpty(context.Job.ContainerId) || !context.Job.ObjectId.HasValue) return JobStepResult.Done(0);
            if (await _Handles.ReapObjectAsync(context.Job.ContainerId, context.Job.ObjectId.Value, token).ConfigureAwait(false)) return JobStepResult.Done(1);
            return JobStepResult.Wait(TimeSpan.FromSeconds(_Settings.Files.DeferredDeleteIntervalSeconds));
        }

        #endregion
    }
}
