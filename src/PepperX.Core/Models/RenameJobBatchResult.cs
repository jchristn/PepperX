namespace PepperX.Core.Models
{
    using PepperX.Core.Enums;

    /// <summary>
    /// What one batch of a rename job did.
    /// </summary>
    public class RenameJobBatchResult
    {
        /// <summary>
        /// Outcome.
        /// </summary>
        public RenameJobBatchStatusEnum Status { get; set; } = RenameJobBatchStatusEnum.More;

        /// <summary>
        /// Names walked.
        /// </summary>
        public long Visited { get; set; } = 0;

        /// <summary>
        /// Stored keys rewritten.
        /// </summary>
        public long Rewritten { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RenameJobBatchResult()
        {
        }
    }
}
