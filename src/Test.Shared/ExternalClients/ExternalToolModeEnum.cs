namespace Test.Shared.ExternalClients
{
    /// <summary>
    /// How a resolved tool runs.
    /// </summary>
    public enum ExternalToolModeEnum
    {
        /// <summary>
        /// An executable on this machine (from the override or the PATH).
        /// </summary>
        Local,

        /// <summary>
        /// The pinned Docker image from <c>tests/clients.env</c>.
        /// </summary>
        Docker,

        /// <summary>
        /// Not available; cases that need it are skipped with <see cref="ExternalTool.SkipReason"/>.
        /// </summary>
        Unavailable
    }
}
