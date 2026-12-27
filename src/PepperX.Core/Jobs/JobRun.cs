namespace PepperX.Core.Jobs
{
    using System;
    using System.Runtime.ExceptionServices;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// How a job that a request waited for ended (archive/FILE_PROTOCOLS_PLAN.md F27).
    /// </summary>
    public sealed class JobRun
    {
        #region Public-Members

        /// <summary>
        /// The job as last read.
        /// </summary>
        public Job Job { get; }

        /// <summary>
        /// What the handler threw on this controller, or null (the job succeeded, or ran on another controller).
        /// </summary>
        public Exception? Error { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="job">Job.</param>
        /// <param name="error">What the handler threw, or null.</param>
        public JobRun(Job job, Exception? error)
        {
            Job = job ?? throw new ArgumentNullException(nameof(job));
            Error = error;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Throw what the handler threw, or a conflict naming the job when it failed or was cancelled.
        /// </summary>
        /// <returns>The completed job.</returns>
        public Job ThrowUnlessCompleted()
        {
            if (Error != null) ExceptionDispatchInfo.Capture(Error).Throw();
            if (Job.State == JobStateEnum.Completed) return Job;
            if (Job.State == JobStateEnum.Failed && Enum.TryParse<ApiErrorEnum>(Job.ErrorCode, out ApiErrorEnum code) && code == ApiErrorEnum.Conflict)
                throw new PepperXException(ApiErrorEnum.Conflict, 409, Job.Error ?? "Job '" + Job.Id + "' failed.");
            if (Job.State == JobStateEnum.Cancelled) throw new PepperXException(ApiErrorEnum.Conflict, 409, Job.Kind + " job '" + Job.Id + "' was cancelled.");
            throw new PepperXException(ApiErrorEnum.InternalError, 500, Job.Kind + " job '" + Job.Id + "' is " + Job.State + ": " + Job.Error);
        }

        #endregion
    }
}
