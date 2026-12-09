namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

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
        /// Syslog servers as <c>host:port</c> (port 1 to 65535). Default empty. Never null.
        /// </summary>
        /// <exception cref="ArgumentException">An entry is not <c>host:port</c>.</exception>
        public List<string> SyslogServers
        {
            get
            {
                return _SyslogServers;
            }
            set
            {
                List<string> servers = value ?? new List<string>();
                foreach (string entry in servers)
                {
                    string host;
                    int port;
                    if (!TryParseSyslogServer(entry, out host, out port)) throw new ArgumentException("Logging.SyslogServers entry '" + entry + "' is not host:port.", nameof(SyslogServers));
                }

                _SyslogServers = servers;
            }
        }

        /// <summary>
        /// Parse a <c>host:port</c> syslog entry without resolving the host.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="host">Host, or empty when the entry is not valid.</param>
        /// <param name="port">Port, or 0 when the entry is not valid.</param>
        /// <returns>True when the entry is valid.</returns>
        public static bool TryParseSyslogServer(string? entry, out string host, out int port)
        {
            host = String.Empty;
            port = 0;
            if (String.IsNullOrWhiteSpace(entry)) return false;
            int colon = entry.LastIndexOf(':');
            if (colon <= 0 || colon == entry.Length - 1) return false;
            string h = entry.Substring(0, colon).Trim();
            int p;
            if (h.Length == 0 || !Int32.TryParse(entry.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out p)) return false;
            if (p < 1 || p > 65535) return false;
            host = h;
            port = p;
            return true;
        }

        private string _LogDirectory = "logs";
        private string _LogFilename = "warden.log";
        private string _MinimumSeverity = "Info";
        private List<string> _SyslogServers = new List<string>();
    }
}
