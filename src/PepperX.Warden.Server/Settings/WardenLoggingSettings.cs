namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Logging destinations and level.
    /// </summary>
    public class WardenLoggingSettings
    {
        /// <summary>
        /// Whether to log to the console. Default true.
        /// </summary>
        public bool ConsoleLogging { get; set; } = true;

        /// <summary>
        /// Whether to log to a file. Default true.
        /// </summary>
        public bool FileLogging { get; set; } = true;

        /// <summary>
        /// Directory for log files. Default <c>logs</c>. Never null or empty.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string LogDirectory
        {
            get
            {
                return _LogDirectory;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(LogDirectory));
                _LogDirectory = value;
            }
        }

        /// <summary>
        /// Log file name. Default <c>warden.log</c>. Never null or empty.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string LogFilename
        {
            get
            {
                return _LogFilename;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(LogFilename));
                _LogFilename = value;
            }
        }

        /// <summary>
        /// Minimum severity (Debug, Info, Warn, Error, Alert, Critical, Emergency). Default <c>Info</c>.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string MinimumSeverity
        {
            get
            {
                return _MinimumSeverity;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(MinimumSeverity));
                _MinimumSeverity = value;
            }
        }

        /// <summary>
        /// Syslog servers as <c>host:port</c>. Default empty. Never null.
        /// </summary>
        public List<string> SyslogServers
        {
            get
            {
                return _SyslogServers;
            }
            set
            {
                _SyslogServers = value ?? new List<string>();
            }
        }

        private string _LogDirectory = "logs";
        private string _LogFilename = "warden.log";
        private string _MinimumSeverity = "Info";
        private List<string> _SyslogServers = new List<string>();
    }
}
