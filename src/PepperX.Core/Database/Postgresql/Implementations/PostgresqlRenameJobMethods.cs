namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// <see cref="IRenameJobMethods"/> over the functions of migration 27 (FILE_PROTOCOLS_PLAN.md F25, F27). Thread-safe.
    /// </summary>
    internal sealed class PostgresqlRenameJobMethods : IRenameJobMethods
    {
        #region Private-Members

        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        internal PostgresqlRenameJobMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<RenameJobBatchResult> RunBatchAsync(string jobId, string nodeId, long leaseEpoch, int batchKeys, int leaseSeconds, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(jobId)) throw new ArgumentNullException(nameof(jobId));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            RenameJobBatchResult result = new RenameJobBatchResult { Status = RenameJobBatchStatusEnum.Lost };
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT status, visited, rewritten FROM pepperx_rename_job_batch(@id, @node, @epoch, @batch, @lease);"))
            {
                cmd.Parameters.AddWithValue("id", jobId);
                cmd.Parameters.AddWithValue("node", nodeId);
                cmd.Parameters.AddWithValue("epoch", leaseEpoch);
                cmd.Parameters.AddWithValue("batch", batchKeys);
                cmd.Parameters.AddWithValue("lease", leaseSeconds);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return result;
                    result.Status = Enum.Parse<RenameJobBatchStatusEnum>(reader.GetString(0));
                    result.Visited = reader.GetInt64(1);
                    result.Rewritten = reader.GetInt64(2);
                }
            }
            if (result.Status == RenameJobBatchStatusEnum.Done) await SweepPrefixesAsync(token).ConfigureAwait(false);
            return result;
        }

        /// <inheritdoc />
        public async Task<int> SweepPrefixesAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pepperx_rename_prefixes_sweep();"))
            {
                return Convert.ToInt32(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
            }
        }

        /// <inheritdoc />
        public async Task<bool> IsMovingAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pepperx_renaming(@cid);"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        #endregion
    }
}
