namespace PepperX.Core.FileState
{
    /// <summary>
    /// Which opens and locks a state store lists.
    /// </summary>
    public sealed class FileHoldFilter
    {
        #region Public-Members

        /// <summary>
        /// Only this client's; null for every client's.
        /// </summary>
        public string? ClientKey { get; set; } = null;

        /// <summary>
        /// Only those of files in these containers, by ID; null for every container.
        /// </summary>
        public string[]? ContainerIds { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileHoldFilter()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a client's state on a file is wanted.
        /// </summary>
        /// <param name="clientKey">Client.</param>
        /// <param name="containerId">Container of the file, or null when it is not known.</param>
        /// <returns>True when it is.</returns>
        public bool Takes(string clientKey, string? containerId)
        {
            if (ClientKey != null && !System.String.Equals(ClientKey, clientKey, System.StringComparison.Ordinal)) return false;
            return ContainerIds == null || (containerId != null && System.Array.IndexOf(ContainerIds, containerId) >= 0);
        }

        #endregion
    }
}
