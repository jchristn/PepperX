namespace PepperX.Core.Requests
{
    /// <summary>
    /// Parameters for listing backups over WebSockets and MCP (D37); REST takes the same as query parameters.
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
