namespace PepperX.Core.Jobs.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// The handler of a kind whose steps are methods of the service that owns the feature (archive/FILE_PROTOCOLS_PLAN.md F27).
    /// </summary>
    public sealed class ServiceJobHandler : IJobHandler
    {
        #region Public-Members

        /// <inheritdoc />
        public string Kind
        {
            get
            {
                return _Info.Kind;
            }
        }

        /// <inheritdoc />
        public bool EndsWithWork
        {
            get
            {
                return _End != null;
            }
        }

        #endregion

        #region Private-Members

        private readonly JobKindInfo _Info;
        private readonly Func<PepperXSettings, int> _Concurrency;
        private readonly Func<JobStepContext, CancellationToken, Task<JobStepResult>> _Step;
        private readonly Func<JobStepContext, JobStateEnum, string?, CancellationToken, Task>? _End;
        private readonly Func<PepperXSettings, IReadOnlyList<JobScheduleDefinition>>? _Schedules;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="info">The registry entry; its Concurrency is ignored.</param>
        /// <param name="concurrency">Workers of the kind on one controller, from the settings.</param>
        /// <param name="step">Runs a step.</param>
        /// <param name="end">Tidies up before a job is recorded as Cancelled or Failed, or null when nothing is left behind.</param>
        /// <param name="schedules">The kind's schedules, or null for none.</param>
        public ServiceJobHandler(
            JobKindInfo info,
            Func<PepperXSettings, int> concurrency,
            Func<JobStepContext, CancellationToken, Task<JobStepResult>> step,
            Func<JobStepContext, JobStateEnum, string?, CancellationToken, Task>? end = null,
            Func<PepperXSettings, IReadOnlyList<JobScheduleDefinition>>? schedules = null)
        {
            _Info = info ?? throw new ArgumentNullException(nameof(info));
            _Concurrency = concurrency ?? throw new ArgumentNullException(nameof(concurrency));
            _Step = step ?? throw new ArgumentNullException(nameof(step));
            _End = end;
            _Schedules = schedules;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public JobKindInfo Describe(PepperXSettings settings)
        {
            return new JobKindInfo
            {
                Kind = _Info.Kind,
                Description = _Info.Description,
                Unit = _Info.Unit,
                Cancellable = _Info.Cancellable,
                Retryable = _Info.Retryable,
                Concurrency = _Concurrency(settings)
            };
        }

        /// <inheritdoc />
        public IReadOnlyList<JobScheduleDefinition> Schedules(PepperXSettings settings)
        {
            return _Schedules == null ? Array.Empty<JobScheduleDefinition>() : _Schedules(settings);
        }

        /// <inheritdoc />
        public Task<JobStepResult> RunStepAsync(JobStepContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            return _Step(context, token);
        }

        /// <inheritdoc />
        public Task EndAsync(JobStepContext context, JobStateEnum state, string? error, CancellationToken token)
        {
            return _End == null ? Task.CompletedTask : _End(context, state, error, token);
        }

        #endregion
    }
}
