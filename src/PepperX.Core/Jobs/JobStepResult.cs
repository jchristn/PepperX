namespace PepperX.Core.Jobs
{
    using System;
    using System.Text.Json.Nodes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The outcome of one step of a job handler (archive/FILE_PROTOCOLS_PLAN.md F27).
    /// </summary>
    public sealed class JobStepResult
    {
        #region Public-Members

        /// <summary>
        /// Outcome.
        /// </summary>
        public JobStepStatusEnum Status { get; private set; } = JobStepStatusEnum.More;

        /// <summary>
        /// Whether the step replaced the cursor (with <see cref="Cursor"/>, null to clear it).
        /// </summary>
        public bool SetCursor { get; private set; } = false;

        /// <summary>
        /// The new cursor.
        /// </summary>
        public byte[]? Cursor { get; private set; } = null;

        /// <summary>
        /// Units done in the step.
        /// </summary>
        public long UnitsDone { get; set; } = 0;

        /// <summary>
        /// Units in all, when the step learned it.
        /// </summary>
        public long? UnitsTotal { get; set; } = null;

        /// <summary>
        /// Bytes done in the step.
        /// </summary>
        public long BytesDone { get; set; } = 0;

        /// <summary>
        /// Bytes in all, when the step learned it.
        /// </summary>
        public long? BytesTotal { get; set; } = null;

        /// <summary>
        /// A new payload, or null to keep it.
        /// </summary>
        public JsonObject? Payload { get; set; } = null;

        /// <summary>
        /// For Wait and Busy, how long before the job runs again.
        /// </summary>
        public TimeSpan Delay { get; private set; } = TimeSpan.Zero;

        /// <summary>
        /// The handler already saved the step's cursor and progress (and, for Done, completed the job) in the transaction of its
        /// batch, fenced by the lease epoch: the host saves nothing but still renews the lease.
        /// </summary>
        public bool Saved { get; set; } = false;

        /// <summary>
        /// For Failed, what went wrong.
        /// </summary>
        public Exception? Error { get; private set; } = null;

        #endregion

        #region Constructors-and-Factories

        private JobStepResult()
        {
        }

        /// <summary>
        /// A batch committed and more is left.
        /// </summary>
        /// <param name="cursor">Where the next step starts.</param>
        /// <param name="units">Units done.</param>
        /// <returns>Result.</returns>
        public static JobStepResult More(byte[]? cursor, long units)
        {
            return new JobStepResult { Status = JobStepStatusEnum.More, SetCursor = true, Cursor = cursor, UnitsDone = units };
        }

        /// <summary>
        /// The job is done.
        /// </summary>
        /// <param name="units">Units done in the last step.</param>
        /// <returns>Result.</returns>
        public static JobStepResult Done(long units)
        {
            return new JobStepResult { Status = JobStepStatusEnum.Done, SetCursor = true, Cursor = null, UnitsDone = units };
        }

        /// <summary>
        /// Nothing can be done until a delay passes; the job goes back to the queue without counting an attempt.
        /// </summary>
        /// <param name="delay">Delay.</param>
        /// <returns>Result.</returns>
        public static JobStepResult Wait(TimeSpan delay)
        {
            return new JobStepResult { Status = JobStepStatusEnum.Wait, Delay = delay };
        }

        /// <summary>
        /// Something the step needs is held for a moment; try again after a delay, keeping the lease.
        /// </summary>
        /// <param name="delay">Delay.</param>
        /// <returns>Result.</returns>
        public static JobStepResult Busy(TimeSpan delay)
        {
            return new JobStepResult { Status = JobStepStatusEnum.Busy, Delay = delay };
        }

        /// <summary>
        /// The job failed for good (an input it can never get past, or work that must not be repeated unasked): it goes to Failed at
        /// once, whatever attempts are left, and waits for a retry.
        /// </summary>
        /// <param name="error">What went wrong.</param>
        /// <returns>Result.</returns>
        public static JobStepResult Fail(Exception error)
        {
            return new JobStepResult { Status = JobStepStatusEnum.Failed, Error = error ?? throw new ArgumentNullException(nameof(error)) };
        }

        /// <summary>
        /// This controller no longer holds the job.
        /// </summary>
        /// <returns>Result.</returns>
        public static JobStepResult Lost()
        {
            return new JobStepResult { Status = JobStepStatusEnum.Lost };
        }

        #endregion
    }
}
