namespace PepperX.StorageNode.Core.Settings
{
    /// <summary>
    /// Logging of a storage node.
    /// </summary>
    public class StorageNodeLoggingSettings
    {
        /// <summary>
        /// Whether to log to the console.
        /// </summary>
        public bool ConsoleLogging { get; set; } = true;

        /// <summary>
        /// Whether to log to a file.
        /// </summary>
        public bool FileLogging { get; set; } = false;

        /// <summary>
        /// Directory of the log file.
        /// </summary>
        public string LogDirectory { get; set; } = "logs";

        /// <summary>
        /// Name of the log file.
        /// </summary>
        public string LogFilename { get; set; } = "pepperx-storage.log";

        /// <summary>
        /// Lowest severity that is logged: Debug, Info, Warn, Error, Alert, Critical, or Emergency.
        /// </summary>
        public string MinimumSeverity { get; set; } = "Info";
    }
}
