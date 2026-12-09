namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Data.Common;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Readiness and liveness check that passes when Warden's database answers <c>SELECT 1</c>. Thread-safe.
    /// </summary>
    public class DatabaseHealthCheck : IReadinessCheck
    {
        /// <summary>
        /// Name reported in the readiness response: <c>database</c>.
        /// </summary>
        public string Name
        {
            get
            {
                return "database";
            }
        }

        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate the check.
        /// </summary>
        /// <param name="database">The database driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public DatabaseHealthCheck(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <summary>
        /// Run the check.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result. Never null.</returns>
        public async Task<ReadinessCheckResult> CheckAsync(CancellationToken token)
        {
            try
            {
                await _Database.ExecuteQueryAsync("SELECT 1", false, token).ConfigureAwait(false);
                return new ReadinessCheckResult(Name, true, _Database.DatabaseType + ", schema version " + _Database.SchemaVersion);
            }
            catch (DbException ex)
            {
                return new ReadinessCheckResult(Name, false, _Database.DatabaseType + " unreachable: " + ex.Message);
            }
            catch (ObjectDisposedException)
            {
                return new ReadinessCheckResult(Name, false, "database closed");
            }
        }
    }
}
