namespace PepperX.Warden.Core.Responses
{
    /// <summary>
    /// Result of a bulk delete or prune.
    /// </summary>
    public class DeleteCountResponse
    {
        /// <summary>
        /// Records deleted.
        /// </summary>
        public long DeletedCount { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public DeleteCountResponse()
        {
        }

        /// <summary>
        /// Instantiate with a count.
        /// </summary>
        /// <param name="deletedCount">Records deleted.</param>
        public DeleteCountResponse(long deletedCount)
        {
            DeletedCount = deletedCount;
        }
    }
}
