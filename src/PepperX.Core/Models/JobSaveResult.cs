namespace PepperX.Core.Models
{
    /// <summary>
    /// The outcome of saving a step: whether the controller still held the job, and whether a cancel was asked for.
    /// </summary>
    public class JobSaveResult
    {
        /// <summary>
        /// False when the controller no longer holds the job (another took it over, or it ended).
        /// </summary>
        public bool Saved { get; set; } = false;

        /// <summary>
        /// A cancel was asked for.
        /// </summary>
        public bool CancelRequested { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JobSaveResult()
        {
        }
    }
}
