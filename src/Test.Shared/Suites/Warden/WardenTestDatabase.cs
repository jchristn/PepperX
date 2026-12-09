namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Data.SqlClient;
    using MySqlConnector;
    using Npgsql;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Selects the database provider Warden's database suites run against and creates a fresh, uniquely named
    /// database per test. SQLite runs by default; <c>Test.Automated --provider mysql|postgresql|sqlserver</c> (or the
    /// <c>PEPPERX_WARDEN_TEST_PROVIDER</c> variable) selects a server provider instead, with no SQLite fallback
    /// (<c>BACKEND_TEST_ARCHITECTURE.md</c>). Server defaults match <c>docker/compose.test.yaml</c>.
    /// </summary>
    public static class WardenTestDatabase
    {
        /// <summary>
        /// Environment variable that selects the provider.
        /// </summary>
        public const string ProviderVariable = "PEPPERX_WARDEN_TEST_PROVIDER";

        /// <summary>
        /// The provider under test. Set by the console runner's <c>--provider</c> option.
        /// </summary>
        public static DatabaseTypeEnum Provider
        {
            get
            {
                if (_Provider != null) return _Provider.Value;
                string? value = Environment.GetEnvironmentVariable(ProviderVariable);
                DatabaseTypeEnum parsed;
                if (!String.IsNullOrWhiteSpace(value) && Enum.TryParse(value, true, out parsed)) return parsed;
                return DatabaseTypeEnum.Sqlite;
            }
            set
            {
                _Provider = value;
            }
        }

        private static DatabaseTypeEnum? _Provider = null;

        /// <summary>
        /// Settings for a new database on the selected provider.
        /// </summary>
        /// <returns>Settings with a unique database name (or file).</returns>
        public static DatabaseSettings NewSettings()
        {
            string name = "wt_" + DateTime.UtcNow.ToString("HHmmss", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N").Substring(0, 10);
            DatabaseSettings settings = new DatabaseSettings();
            settings.Type = Provider;
            switch (Provider)
            {
                case DatabaseTypeEnum.Sqlite:
                    settings.Filename = Path.Combine(Path.GetTempPath(), "warden-test", name + ".db");
                    break;
                case DatabaseTypeEnum.Postgresql:
                    settings.Hostname = Env("PEPPERX_TEST_DB_HOST", "127.0.0.1");
                    settings.Port = Int32.Parse(Env("PEPPERX_TEST_DB_PORT", "5433"), CultureInfo.InvariantCulture);
                    settings.Username = Env("PEPPERX_TEST_DB_USER", "pepperx_test");
                    settings.Password = Env("PEPPERX_TEST_DB_PASSWORD", "pepperx_test");
                    settings.DatabaseName = name;
                    break;
                case DatabaseTypeEnum.Mysql:
                    settings.Hostname = Env("PEPPERX_WARDEN_TEST_MYSQL_HOST", "127.0.0.1");
                    settings.Port = Int32.Parse(Env("PEPPERX_WARDEN_TEST_MYSQL_PORT", "3307"), CultureInfo.InvariantCulture);
                    settings.Username = Env("PEPPERX_WARDEN_TEST_MYSQL_USER", "root");
                    settings.Password = Env("PEPPERX_WARDEN_TEST_MYSQL_PASSWORD", "Test_Passw0rd");
                    settings.DatabaseName = name;
                    break;
                case DatabaseTypeEnum.SqlServer:
                    settings.Hostname = Env("PEPPERX_WARDEN_TEST_SQLSERVER_HOST", "127.0.0.1");
                    settings.Port = Int32.Parse(Env("PEPPERX_WARDEN_TEST_SQLSERVER_PORT", "14333"), CultureInfo.InvariantCulture);
                    settings.Username = Env("PEPPERX_WARDEN_TEST_SQLSERVER_USER", "sa");
                    settings.Password = Env("PEPPERX_WARDEN_TEST_SQLSERVER_PASSWORD", "Test_Passw0rd");
                    settings.DatabaseName = name;
                    break;
            }

            return settings;
        }

        /// <summary>
        /// Drop a test database (or delete its file). Errors are ignored.
        /// </summary>
        /// <param name="settings">Settings from <see cref="NewSettings"/>.</param>
        /// <returns>A task.</returns>
        public static async Task DropAsync(DatabaseSettings settings)
        {
            try
            {
                switch (settings.Type)
                {
                    case DatabaseTypeEnum.Sqlite:
                        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                        foreach (string suffix in new string[] { "", "-wal", "-shm" })
                        {
                            if (File.Exists(settings.Filename + suffix)) File.Delete(settings.Filename + suffix);
                        }

                        break;
                    case DatabaseTypeEnum.Postgresql:
                        NpgsqlConnection.ClearAllPools();
                        using (NpgsqlConnection c = new NpgsqlConnection("Host=" + settings.Hostname + ";Port=" + settings.Port + ";Database=postgres;Username=" + settings.Username + ";Password=" + settings.Password))
                        {
                            await c.OpenAsync().ConfigureAwait(false);
                            using (NpgsqlCommand cmd = new NpgsqlCommand("DROP DATABASE IF EXISTS \"" + settings.DatabaseName + "\" WITH (FORCE)", c))
                            {
                                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                            }
                        }

                        break;
                    case DatabaseTypeEnum.Mysql:
                        MySqlConnection.ClearAllPools();
                        using (MySqlConnection c = new MySqlConnection("Server=" + settings.Hostname + ";Port=" + settings.Port + ";User ID=" + settings.Username + ";Password=" + settings.Password + ";AllowPublicKeyRetrieval=True"))
                        {
                            await c.OpenAsync().ConfigureAwait(false);
                            using (MySqlCommand cmd = new MySqlCommand("DROP DATABASE IF EXISTS `" + settings.DatabaseName + "`", c))
                            {
                                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                            }
                        }

                        break;
                    case DatabaseTypeEnum.SqlServer:
                        SqlConnection.ClearAllPools();
                        using (SqlConnection c = new SqlConnection("Server=" + settings.Hostname + "," + settings.Port + ";Database=master;User ID=" + settings.Username + ";Password=" + settings.Password + ";TrustServerCertificate=True;Encrypt=Optional"))
                        {
                            await c.OpenAsync().ConfigureAwait(false);
                            using (SqlCommand cmd = new SqlCommand("IF DB_ID(N'" + settings.DatabaseName + "') IS NOT NULL BEGIN ALTER DATABASE [" + settings.DatabaseName + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + settings.DatabaseName + "]; END", c))
                            {
                                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                            }
                        }

                        break;
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Create and initialize a driver on a fresh database.
        /// </summary>
        /// <param name="settings">Settings from <see cref="NewSettings"/>.</param>
        /// <returns>The initialized driver.</returns>
        public static Task<DatabaseDriverBase> OpenAsync(DatabaseSettings settings)
        {
            return DatabaseDriverFactory.CreateAndInitializeAsync(settings, null, CancellationToken.None);
        }

        private static string Env(string name, string fallback)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            return String.IsNullOrWhiteSpace(value) ? fallback : value;
        }
    }
}
