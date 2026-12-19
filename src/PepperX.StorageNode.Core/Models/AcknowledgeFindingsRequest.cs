namespace PepperX.StorageNode.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// Findings that a controller has recorded, 1000 at most.
    /// </summary>
    public class AcknowledgeFindingsRequest
    {
        /// <summary>
        /// Findings.
        /// </summary>
        public List<string> FindingIds { get; set; } = new List<string>();
    }
}
