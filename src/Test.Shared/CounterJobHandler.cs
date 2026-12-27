namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;

    /// <summary>
    /// A job kind for tests of the job framework (archive/FILE_PROTOCOLS_PLAN.md F27): a job counts from its cursor to the
    /// <c>Steps</c> in its payload, one unit a step, recording every step it runs with the controller and lease epoch that ran it.
    /// It can be told to fail its next steps, to wait, to be slow, and to be cancellable or not.
    /// </summary>
    public sealed class CounterJobHandler : IJobHandler
    {
        #region Public-Members

        /// <summary>
        /// Payload property: the steps a job takes.
        /// </summary>
        public const string StepsProperty = "Steps";

        /// <summary>
        /// The kind, unique to a test so that tests sharing a database do not take each other's jobs.
        /// </summary>
        public string Kind { get; }

        /// <summary>
        /// Whether jobs of the kind can be cancelled.
        /// </summary>
        public bool Cancellable { get; set; } = true;

        /// <summary>
        /// Workers on each controller.
        /// </summary>
        public int Concurrency { get; set; } = 1;

        /// <summary>
        /// Time each step takes.
        /// </summary>
        public TimeSpan StepDelay { get; set; } = TimeSpan.Zero;

        /// <summary>
        /// Steps that throw before the next one succeeds (counted down by every step).
        /// </summary>
        public int FailNext
        {
            get
            {
                return Volatile.Read(ref _FailNext);
            }
            set
            {
                Volatile.Write(ref _FailNext, value);
            }
        }

        /// <summary>
        /// Jobs whose next step waits this long instead of running (once each).
        /// </summary>
        public ConcurrentDictionary<string, TimeSpan> WaitOnce { get; } = new ConcurrentDictionary<string, TimeSpan>(StringComparer.Ordinal);

        /// <summary>
        /// Every step run: job, step, controller, epoch.
        /// </summary>
        public ConcurrentQueue<CounterJobStep> Ran { get; } = new ConcurrentQueue<CounterJobStep>();

        /// <summary>
        /// Schedules of the kind.
        /// </summary>
        public List<JobScheduleDefinition> ScheduleDefinitions { get; } = new List<JobScheduleDefinition>();

        #endregion

        #region Private-Members

        private const int _CursorBytes = 4;
        private int _FailNext;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="kind">Kind.</param>
        public CounterJobHandler(string kind)
        {
            if (String.IsNullOrEmpty(kind)) throw new ArgumentNullException(nameof(kind));
            Kind = kind;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A new kind name for a test.
        /// </summary>
        /// <param name="label">What the test is.</param>
        /// <returns>Kind.</returns>
        public static string NewKind(string label)
        {
            return "Test" + label + Guid.NewGuid().ToString("N").Substring(0, 12);
        }

        /// <summary>
        /// A job of the kind.
        /// </summary>
        /// <param name="steps">Steps it takes.</param>
        /// <param name="purposeKey">Purpose key, or null.</param>
        /// <returns>The job to create.</returns>
        public JobCreate Job(int steps, string? purposeKey = null)
        {
            return new JobCreate
            {
                Kind = Kind,
                PurposeKey = purposeKey,
                Unit = "steps",
                UnitsTotal = steps,
                Payload = new System.Text.Json.Nodes.JsonObject { [StepsProperty] = steps }
            };
        }

        /// <inheritdoc />
        public JobKindInfo Describe(PepperXSettings settings)
        {
            return new JobKindInfo { Kind = Kind, Description = "A counting job for tests.", Unit = "steps", Cancellable = Cancellable, Retryable = true, Concurrency = Concurrency };
        }

        /// <inheritdoc />
        public IReadOnlyList<JobScheduleDefinition> Schedules(PepperXSettings settings)
        {
            return ScheduleDefinitions;
        }

        /// <inheritdoc />
        public async Task<JobStepResult> RunStepAsync(JobStepContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (WaitOnce.TryRemove(context.Job.Id, out TimeSpan wait)) return JobStepResult.Wait(wait);
            int step = context.Cursor == null || context.Cursor.Length < _CursorBytes ? 0 : BitConverter.ToInt32(context.Cursor, 0);
            int remaining = Interlocked.Decrement(ref _FailNext);
            if (remaining >= 0) throw new InvalidOperationException("injected failure at step " + step);
            Interlocked.CompareExchange(ref _FailNext, 0, remaining);
            if (StepDelay > TimeSpan.Zero) await Task.Delay(StepDelay, token).ConfigureAwait(false);
            Ran.Enqueue(new CounterJobStep(context.Job.Id, step, context.NodeId, context.LeaseEpoch));
            int steps = context.Job.Payload?[StepsProperty]?.GetValue<int>() ?? 1;
            if (step + 1 >= steps) return JobStepResult.Done(1);
            return JobStepResult.More(BitConverter.GetBytes(step + 1), 1);
        }

        #endregion
    }
}
