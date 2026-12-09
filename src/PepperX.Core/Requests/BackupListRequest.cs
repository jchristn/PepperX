namespace PepperX.Core.Requests
{
    using System.Collections.Generic;

    /// <summary>
    /// Parameters for listing backups over WebSockets, MCP, and <c>POST /v1.0/backups/enumerate</c> (D37);
    /// <c>GET /v1.0/backups</c> takes the same as query parameters.
    /// </summary>
    public class BackupListRequest
    {
        #region Public-Members

        /// <summary>
        /// Page size, 1 to 1000. Default 100.
        /// </summary>
        public int MaxResults { get; set; } = 100;

        /// <summary>
        /// Token from the previous page, or null for the first.
        /// </summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// Only backups of this container, or null for all.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Only backups of these containers (any of them), or null or empty for all. At most 1000 names. Combined
        /// with <see cref="Container"/>, both apply.
        /// </summary>
        public List<string>? Containers { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a request.
        /// </summary>
        public BackupListRequest()
        {
        }

        #endregion
    }
}
