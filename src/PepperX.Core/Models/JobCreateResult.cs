namespace PepperX.Core.Models
{
    /// <summary>
    /// The outcome of a job create: the job, and whether it is new or an open job with the same purpose.
    /// </summary>
    public class JobCreateResult
    {
        /// <summary>
        /// The job.
        /// </summary>
        public Job Job { get; set; } = new Job();

        /// <summary>
        /// False when an open job of the kind already had the purpose key.
        /// </summary>
        public bool Created { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JobCreateResult()
        {
        }
    }
}
