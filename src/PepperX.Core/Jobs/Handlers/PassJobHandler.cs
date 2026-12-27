namespace PepperX.Core.Jobs.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// A recurring pass (archive/FILE_PROTOCOLS_PLAN.md FP27.4): one schedule enqueues one job, and the job is one step that does everything
    /// that is due. Each pass can be repeated, so a controller that takes one over starts it again and finds less to do.
    /// </summary>
    public sealed class PassJobHandler : IJobHandler
    {
        #region Public-Members

        /// <inheritdoc />
        public string Kind { get; }

        #endregion

        #region Private-Members

        private readonly string _Schedule;
        private readonly string _Description;
        private readonly string _Unit;
        private readonly Func<PepperXSettings, int> _IntervalSeconds;
        private readonly Func<PepperXSettings, bool> _Enabled;
        private readonly Func<JobStepContext, CancellationToken, Task<JobStepResult>> _Run;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="schedule">Name of the schedule.</param>
        /// <param name="description">What a pass does.</param>
        /// <param name="unit">What it counts.</param>
        /// <param name="intervalSeconds">Seconds between passes, from the settings.</param>
        /// <param name="enabled">Whether the schedule runs, from the settings.</param>
        /// <param name="run">The pass.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public PassJobHandler(string kind, string schedule, string description, string unit, Func<PepperXSettings, int> intervalSeconds, Func<PepperXSettings, bool> enabled, Func<JobStepContext, CancellationToken, Task<JobStepResult>> run)
        {
            Kind = kind ?? throw new ArgumentNullException(nameof(kind));
            _Schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
            _Description = description ?? throw new ArgumentNullException(nameof(description));
            _Unit = unit ?? throw new ArgumentNullException(nameof(unit));
            _IntervalSeconds = intervalSeconds ?? throw new ArgumentNullException(nameof(intervalSeconds));
            _Enabled = enabled ?? throw new ArgumentNullException(nameof(enabled));
            _Run = run ?? throw new ArgumentNullException(nameof(run));
        }

        /// <summary>
        /// Instantiate a pass that only counts what it did.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="schedule">Name of the schedule.</param>
        /// <param name="description">What a pass does.</param>
        /// <param name="unit">What it counts.</param>
        /// <param name="intervalSeconds">Seconds between passes, from the settings.</param>
        /// <param name="enabled">Whether the schedule runs, from the settings.</param>
        /// <param name="run">The pass; returns how many units it handled.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public PassJobHandler(string kind, string schedule, string description, string unit, Func<PepperXSettings, int> intervalSeconds, Func<PepperXSettings, bool> enabled, Func<CancellationToken, Task<long>> run)
            : this(kind, schedule, description, unit, intervalSeconds, enabled, async (context, token) => JobStepResult.Done(await run(token).ConfigureAwait(false)))
        {
            ArgumentNullException.ThrowIfNull(run);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public JobKindInfo Describe(PepperXSettings settings)
        {
            return new JobKindInfo { Kind = Kind, Description = _Description, Unit = _Unit, Cancellable = true, Retryable = true, Concurrency = 1 };
        }

        /// <inheritdoc />
        public IReadOnlyList<JobScheduleDefinition> Schedules(PepperXSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return new JobScheduleDefinition[]
            {
                new JobScheduleDefinition { Name = _Schedule, Kind = Kind, Description = _Description, IntervalSeconds = Math.Max(1, _IntervalSeconds(settings)), Enabled = _Enabled(settings) }
            };
        }

        /// <inheritdoc />
        public async Task<JobStepResult> RunStepAsync(JobStepContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            await context.CheckpointAsync("pass-started").ConfigureAwait(false);
            JobStepResult result = await _Run(context, token).ConfigureAwait(false);
            await context.CheckpointAsync("pass-done").ConfigureAwait(false);
            return result;
        }

        #endregion
    }
}
