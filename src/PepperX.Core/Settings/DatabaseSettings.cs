namespace PepperX.Core.Settings
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Metadata database configuration.
    /// </summary>
    public class DatabaseSettings
    {
        #region Public-Members

        /// <summary>
        /// Database provider. Default <see cref="DatabaseTypeEnum.Postgresql"/>.
        /// </summary>
        public DatabaseTypeEnum Type { get; set; } = DatabaseTypeEnum.Postgresql;

        /// <summary>
        /// Database host name. Default "localhost".
        /// </summary>
        public string Hostname
        {
            get
            {
                return _Hostname;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Hostname));
                _Hostname = value;
            }
        }

        /// <summary>
        /// Database port. Clamped to the range 1 to 65535. Default 5432.
        /// </summary>
        public int Port
        {
            get
            {
                return _Port;
            }
            set
            {
                _Port = Math.Clamp(value, 1, 65535);
            }
        }

        /// <summary>
        /// Database name. Default "pepperx".
        /// </summary>
        public string DatabaseName
        {
            get
            {
                return _DatabaseName;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(DatabaseName));
                _DatabaseName = value;
            }
        }

        /// <summary>
        /// Database user name. Default "pepperx".
        /// </summary>
        public string Username
        {
            get
            {
                return _Username;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Username));
                _Username = value;
            }
        }

        /// <summary>
        /// Database password. May be empty. Default "pepperx".
        /// </summary>
        public string Password
        {
            get
            {
                return _Password;
            }
            set
            {
                _Password = value ?? String.Empty;
            }
        }

        /// <summary>
        /// Maximum connection pool size. Clamped to the range 1 to 1000. Default 100.
        /// </summary>
        public int MaxPoolSize
        {
            get
            {
                return _MaxPoolSize;
            }
            set
            {
                _MaxPoolSize = Math.Clamp(value, 1, 1000);
            }
        }

        /// <summary>
        /// Statements that each PostgreSQL connection keeps prepared, the ones used most, so that PostgreSQL parses and plans
        /// them once instead of for every use. Clamped to the range 0 to 1000; 0 prepares nothing, which a connection pooler
        /// such as PgBouncer in transaction mode before version 1.21 needs. Default 256.
        /// </summary>
        public int MaxAutoPrepare
        {
            get
            {
                return _MaxAutoPrepare;
            }
            set
            {
                _MaxAutoPrepare = Math.Clamp(value, 0, 1000);
            }
        }

        #endregion

        #region Private-Members

        private string _Hostname = "localhost";
        private int _Port = 5432;
        private string _DatabaseName = "pepperx";
        private string _Username = "pepperx";
        private string _Password = "pepperx";
        private int _MaxPoolSize = 100;
        private int _MaxAutoPrepare = 256;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate database settings.
        /// </summary>
        public DatabaseSettings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build a PostgreSQL connection string from these settings. GSS (Kerberos) encryption is off: the driver would
        /// otherwise try it on every new connection, and on Alpine the Kerberos library crashes the process when several
        /// connections open at once. Password authentication and TLS are unaffected. Statements used at least twice on a
        /// connection are prepared there, up to <see cref="MaxAutoPrepare"/>.
        /// </summary>
        /// <returns>Connection string.</returns>
        public string BuildConnectionString()
        {
            string prepare = _MaxAutoPrepare > 0 ? "Max Auto Prepare=" + _MaxAutoPrepare + ";Auto Prepare Min Usages=2;" : String.Empty;
            return
                "Host=" + _Hostname + ";" +
                "Port=" + _Port + ";" +
                "Database=" + _DatabaseName + ";" +
                "Username=" + _Username + ";" +
                "Password=" + _Password + ";" +
                "Maximum Pool Size=" + _MaxPoolSize + ";" +
                prepare +
                "GSS Encryption Mode=Disable;";
        }

        #endregion
    }
}
