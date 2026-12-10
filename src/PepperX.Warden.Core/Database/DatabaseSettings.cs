namespace PepperX.Warden.Core.Database
{
    using System;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Warden's own database (identity, mappings, audit, request history). Separate from PepperX's database.
    /// </summary>
    public class DatabaseSettings
    {
        /// <summary>
        /// Provider. Default <see cref="DatabaseTypeEnum.Sqlite"/>.
        /// </summary>
        public DatabaseTypeEnum Type { get; set; } = DatabaseTypeEnum.Sqlite;

        /// <summary>
        /// SQLite file. Default <c>data/warden.db</c>. Never null or empty.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string Filename
        {
            get
            {
                return _Filename;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Filename));
                _Filename = value;
            }
        }

        /// <summary>
        /// Server hostname for MySQL, PostgreSQL, and SQL Server. Default <c>127.0.0.1</c>. Never null or empty.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string Hostname
        {
            get
            {
                return _Hostname;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Hostname));
                _Hostname = value.Trim();
            }
        }

        /// <summary>
        /// Server port. 0 (the default) means the provider's default port (3306, 5432, 1433). Maximum 65535.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 65535.</exception>
        public int Port
        {
            get
            {
                return _Port;
            }
            set
            {
                if (value < 0 || value > 65535) throw new ArgumentOutOfRangeException(nameof(Port), "Port must be between 0 and 65535.");
                _Port = value;
            }
        }

        /// <summary>
        /// Database name. Default <c>warden</c>. Never null or empty.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string DatabaseName
        {
            get
            {
                return _DatabaseName;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(DatabaseName));
                _DatabaseName = value.Trim();
            }
        }

        /// <summary>
        /// Seconds a command may run. Default 30, minimum 1, maximum 3600.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 3600.</exception>
        public int CommandTimeoutSeconds
        {
            get
            {
                return _CommandTimeoutSeconds;
            }
            set
            {
                if (value < 1 || value > 3600) throw new ArgumentOutOfRangeException(nameof(CommandTimeoutSeconds), "CommandTimeoutSeconds must be between 1 and 3600.");
                _CommandTimeoutSeconds = value;
            }
        }

        /// <summary>
        /// Most connections this process keeps open to the database server (MySQL, PostgreSQL, SQL Server): the
        /// connection pool's maximum size. Default 100, the providers' own default; minimum 1, maximum 1000. Size the
        /// server's connection limit for every process that shares it, replicas included.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 1000.</exception>
        public int MaxPoolSize
        {
            get
            {
                return _MaxPoolSize;
            }
            set
            {
                if (value < 1 || value > 1000) throw new ArgumentOutOfRangeException(nameof(MaxPoolSize), "MaxPoolSize must be between 1 and 1000.");
                _MaxPoolSize = value;
            }
        }

        /// <summary>
        /// Whether to require TLS to the database server (MySQL, PostgreSQL, SQL Server). Default false.
        /// </summary>
        public bool RequireTls { get; set; } = false;

        /// <summary>
        /// Username. Null for SQLite.
        /// </summary>
        public string? Username { get; set; } = null;

        /// <summary>
        /// Password. Null for SQLite. Never logged or returned by the settings API.
        /// </summary>
        public string? Password { get; set; } = null;

        private string _Filename = "data/warden.db";
        private string _Hostname = "127.0.0.1";
        private int _Port = 0;
        private int _CommandTimeoutSeconds = 30;
        private int _MaxPoolSize = 100;
        private string _DatabaseName = "warden";
    }
}
