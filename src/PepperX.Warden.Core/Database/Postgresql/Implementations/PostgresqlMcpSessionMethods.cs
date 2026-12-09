namespace PepperX.Warden.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Data;
    using System.Data.Common;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.Postgresql.Queries;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// PostgreSQL implementation of <see cref="IMcpSessionMethods"/>. Thread-safe.
    /// </summary>
    public class PostgresqlMcpSessionMethods : IMcpSessionMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlMcpSessionMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<McpSession> CreateAsync(McpSession session, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(session);
            ArgumentException.ThrowIfNullOrEmpty(session.McpSessionId);
            ArgumentException.ThrowIfNullOrEmpty(session.TenantId);
            ArgumentException.ThrowIfNullOrEmpty(session.PrincipalId);
            if (String.IsNullOrEmpty(session.Id)) session.Id = IdGenerator.Generate("mcs_");
            DateTime now = DateTime.UtcNow;
            session.CreatedUtc = now;
            session.LastUpdateUtc = now;
            SqlStatement insert = new SqlStatement(PostgresqlMcpSessionQueries.Insert)
                .With("guid", session.Id)
                .With("mcpsessionid", session.McpSessionId)
                .With("tenantguid", session.TenantId)
                .With("principaltype", session.PrincipalType)
                .With("principalguid", session.PrincipalId)
                .With("sessionguid", session.SessionId)
                .With("expiresutc", session.ExpiresUtc)
                .With("active", true)
                .With("createdutc", now)
                .With("lastupdateutc", now);
            try
            {
                await _Database.ExecuteAsync(insert, false, token).ConfigureAwait(false);
                return session;
            }
            catch (DbException)
            {
                McpSession? existing = await ReadAsync(session.McpSessionId, token).ConfigureAwait(false);
                if (existing != null) return existing;
                throw;
            }
        }

        /// <inheritdoc />
        public async Task<McpSession?> ReadAsync(string mcpSessionId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(mcpSessionId);
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(PostgresqlMcpSessionQueries.Select).With("mcpsessionid", mcpSessionId), false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            return FromRow(table.Rows[0]);
        }

        /// <inheritdoc />
        public async Task RenewAsync(string mcpSessionId, DateTime expiresUtc, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(mcpSessionId);
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlMcpSessionQueries.Renew).With("mcpsessionid", mcpSessionId).With("expiresutc", expiresUtc).With("lastupdateutc", DateTime.UtcNow), false, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task DeleteAsync(string mcpSessionId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(mcpSessionId);
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlMcpSessionQueries.Delete).With("mcpsessionid", mcpSessionId), false, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task PruneAsync(DateTime beforeUtc, CancellationToken token = default)
        {
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlMcpSessionQueries.Prune).With("before", beforeUtc), false, token).ConfigureAwait(false);
        }

        private static McpSession FromRow(DataRow row)
        {
            McpSession session = new McpSession();
            session.Id = RowReader.GetRequiredString(row, "guid");
            session.McpSessionId = RowReader.GetRequiredString(row, "mcpsessionid");
            session.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            session.PrincipalType = Enum.Parse<PrincipalTypeEnum>(RowReader.GetRequiredString(row, "principaltype"), true);
            session.PrincipalId = RowReader.GetRequiredString(row, "principalguid");
            session.SessionId = RowReader.GetString(row, "sessionguid");
            session.ExpiresUtc = RowReader.GetDateTime(row, "expiresutc");
            session.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            session.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            return session;
        }
    }
}
