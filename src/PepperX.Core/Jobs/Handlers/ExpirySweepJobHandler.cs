namespace PepperX.Core.Jobs.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;

    /// <summary>
    /// The <c>ExpirySweep</c> kind (archive/FILE_PROTOCOLS_PLAN.md F27), run by the <c>expiry-sweep</c> schedule every
    /// <c>Expiry.SweepIntervalSeconds</c> (enabled while <c>Expiry.SweeperEnabled</c>), once for the cluster: one pass of the expiry
    /// sweep (expired objects, then expired hash fields, set members, and time series samples outside retention), each batch of
    /// which claims its rows, so a pass that a crash interrupts is safe to run again. Its payload reports the objects the pass
    /// reclaimed (<c>Expired</c>). A pass can be cancelled; the next run picks up what is left.
    /// </summary>
    public sealed class ExpirySweepJobHandler : IJobHandler
    {
        #region Public-Members

        /// <summary>
        /// The schedule's name.
        /// </summary>
        public const string ScheduleName = "expiry-sweep";

        /// <inheritdoc />
        public string Kind
        {
            get
            {
                return JobKinds.ExpirySweep;
            }
        }

        #endregion

        #region Private-Members

        private readonly ExpirySweeperService _Sweeper;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="sweeper">The sweep.</param>
        public ExpirySweepJobHandler(ExpirySweeperService sweeper)
        {
            _Sweeper = sweeper ?? throw new ArgumentNullException(nameof(sweeper));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public JobKindInfo Describe(PepperXSettings settings)
        {
            return new JobKindInfo
            {
                Kind = JobKinds.ExpirySweep,
                Description = "One pass of the expiry sweep: expired objects, hash fields, set members, and time series samples outside retention.",
                Unit = "objects",
                Cancellable = true,
                Retryable = true,
                Concurrency = 1
            };
        }

        /// <inheritdoc />
        public IReadOnlyList<JobScheduleDefinition> Schedules(PepperXSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            return new List<JobScheduleDefinition>
            {
                new JobScheduleDefinition
                {
                    Name = ScheduleName,
                    Kind = JobKinds.ExpirySweep,
                    Description = "Runs a pass of the expiry sweep every Expiry.SweepIntervalSeconds, once for the cluster.",
                    IntervalSeconds = settings.Expiry.SweepIntervalSeconds,
                    Enabled = settings.Expiry.SweeperEnabled
                }
            };
        }

        /// <inheritdoc />
        public async Task<JobStepResult> RunStepAsync(JobStepContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            int expired = await _Sweeper.RunOnceAsync(token).ConfigureAwait(false);
            JobStepResult result = JobStepResult.Done(expired);
            result.Payload = new JsonObject { ["Expired"] = expired };
            return result;
        }

        #endregion
    }
}
