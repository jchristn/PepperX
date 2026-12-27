namespace PepperX.Core.Jobs
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// The code that does one kind of job (archive/FILE_PROTOCOLS_PLAN.md F27). The host claims a job of the kind, calls
    /// <see cref="RunStepAsync"/> until it reports Done (or Wait, or Lost), and saves the cursor and progress each step returns,
    /// renewing the lease. A step must be idempotent: a controller that takes over a job whose owner died repeats the step that
    /// was in hand, from the last saved cursor.
    /// </summary>
    public interface IJobHandler
    {
        /// <summary>
        /// The kind, as stored and listed.
        /// </summary>
        string Kind { get; }

        /// <summary>
        /// The kind's registry entry: description, unit, whether it can be cancelled, and its concurrency under the settings.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>The entry.</returns>
        JobKindInfo Describe(PepperXSettings settings);

        /// <summary>
        /// The schedules the kind owns (recurring runs), with their defaults under the settings.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>Schedules; empty when the kind runs only on demand.</returns>
        IReadOnlyList<JobScheduleDefinition> Schedules(PepperXSettings settings);

        /// <summary>
        /// Run one step (one idempotent batch) of a job this controller holds.
        /// </summary>
        /// <param name="context">The job, as of its last save, and the controller's lease.</param>
        /// <param name="token">Cancellation token, cancelled when the controller stops or loses the lease.</param>
        /// <returns>The outcome.</returns>
        Task<JobStepResult> RunStepAsync(JobStepContext context, CancellationToken token);

        /// <summary>
        /// Whether ending a job of the kind without finishing it (a cancel, a final failure) has work of its own, done by
        /// <see cref="EndAsync"/>. A cancel of a queued or failed job then waits for a worker instead of ending it in place.
        /// </summary>
        bool EndsWithWork
        {
            get
            {
                return false;
            }
        }

        /// <summary>
        /// Tidy up before a job this controller holds is recorded as Cancelled or Failed (for example mark a backup failed and let
        /// go of its extents). Must be idempotent: a controller that dies here leaves the job open, and the next one calls it again.
        /// </summary>
        /// <param name="context">The job and the lease.</param>
        /// <param name="state">Cancelled or Failed.</param>
        /// <param name="error">Why it failed, or null for a cancel.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task EndAsync(JobStepContext context, JobStateEnum state, string? error, CancellationToken token)
        {
            return Task.CompletedTask;
        }
    }
}
