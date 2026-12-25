namespace PepperX.Core.Exceptions
{
    using System;

    /// <summary>
    /// A job's worker no longer holds the job's lease (another controller took it over, or the job ended), so the transaction it
    /// was in is rolled back. An <see cref="OperationCanceledException"/>, so that code which records an object's failure and goes
    /// on does not mistake it for one.
    /// </summary>
    public class JobLeaseLostException : OperationCanceledException
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="jobId">Job.</param>
        public JobLeaseLostException(string jobId)
            : base("Job '" + jobId + "' is no longer held by this controller; its work goes on elsewhere.")
        {
        }

        #endregion
    }
}
