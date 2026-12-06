namespace PepperX.Core.Enums
{
    /// <summary>
    /// The deployment mode, derived from <c>Storage.Driver</c> and <c>Database.Type</c>.
    /// </summary>
    public enum ServerModeEnum
    {
        /// <summary>
        /// PostgreSQL metadata and extent files on disk: persistent, any number of nodes.
        /// </summary>
        Durable,

        /// <summary>
        /// Everything in process memory: single node, data is lost when the process stops.
        /// </summary>
        Memory
    }
}
