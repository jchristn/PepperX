namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// What an NFSv3 client is still to be told: the server that held its locks lost them.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileNfsClientNotification
    {
        #region Public-Members

        /// <summary>
        /// The client.
        /// </summary>
        public FileNfsMonitoredClient Client { get; set; } = new FileNfsMonitoredClient();

        /// <summary>
        /// The server's new state number.
        /// </summary>
        public int State { get; set; } = 1;

        /// <summary>
        /// How long ago the server lost the locks, in milliseconds: the clocks of the nodes and of Warden may differ.
        /// </summary>
        public long AgeMs { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileNfsClientNotification()
        {
        }

        #endregion
    }
}
