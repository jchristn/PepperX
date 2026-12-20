namespace PepperX.StorageNode.Core.Models
{
    /// <summary>
    /// Answer to an acknowledgement.
    /// </summary>
    public class AcknowledgeFindingsResponse
    {
        /// <summary>
        /// Number of findings dropped.
        /// </summary>
        public int Acknowledged { get; set; } = 0;
    }
}
