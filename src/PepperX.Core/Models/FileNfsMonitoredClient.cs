namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// An NFSv3 client that is told when the server that holds its locks loses them.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileNfsMonitoredClient
    {
        #region Public-Members

        /// <summary>
        /// The server. An instance names only itself when it records or removes a client.
        /// </summary>
        public string InstanceId { get; set; } = String.Empty;

        /// <summary>
        /// The name the client gives itself in its lock requests.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The address the client called from.
        /// </summary>
        public string Address { get; set; } = String.Empty;

        /// <summary>
        /// The address of the server the client used, or null when it is not known.
        /// </summary>
        public string? ServerAddress { get; set; } = null;

        /// <summary>
        /// The client's own state number, which changes when it restarts.
        /// </summary>
        public int State { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileNfsMonitoredClient()
        {
        }

        #endregion
    }
}
