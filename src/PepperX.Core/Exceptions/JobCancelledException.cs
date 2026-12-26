namespace PepperX.Core.Exceptions
{
    using System;

    /// <summary>
    /// Someone asked to cancel the job whose step is running, and the step noticed between two parts of its work.
    /// </summary>
    public class JobCancelledException : OperationCanceledException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="jobId">Job.</param>
        public JobCancelledException(string jobId)
            : base("The cancel of job '" + jobId + "' was asked for.")
        {
        }

        #endregion
    }
}
