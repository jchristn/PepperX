namespace PepperX.Warden.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Data.Common;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.Postgresql.Queries;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// PostgreSQL implementation of <see cref="ILeaseMethods"/>. Thread-safe.
    /// </summary>
    public class PostgresqlLeaseMethods : ILeaseMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlLeaseMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<bool> TryAcquireAsync(string name, string holder, DateTime nowUtc, DateTime expiresUtc, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            ArgumentException.ThrowIfNullOrEmpty(holder);
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlLeaseQueries.Claim).With("name", name).With("holder", holder).With("expiresutc", expiresUtc).With("now", nowUtc), false, token).ConfigureAwait(false);
            Lease? current = await ReadAsync(name, token).ConfigureAwait(false);
            if (current == null)
            {
                try
                {
                    await _Database.ExecuteAsync(new SqlStatement(PostgresqlLeaseQueries.Insert).With("name", name).With("holder", holder).With("expiresutc", expiresUtc).With("now", nowUtc), false, token).ConfigureAwait(false);
                }
                catch (DbException)
                {
                }

                current = await ReadAsync(name, token).ConfigureAwait(false);
            }

            return current != null && String.Equals(current.Holder, holder, StringComparison.Ordinal);
        }

        /// <inheritdoc />
        public async Task ReleaseAsync(string name, string holder, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            ArgumentException.ThrowIfNullOrEmpty(holder);
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlLeaseQueries.Release).With("name", name).With("holder", holder), false, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Lease?> ReadAsync(string name, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(PostgresqlLeaseQueries.Read).With("name", name), false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            return FromRow(table.Rows[0]);
        }

        /// <inheritdoc />
        public async Task<List<Lease>> ListAsync(string prefix, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(prefix);
            if (prefix.IndexOfAny(new char[] { '%', '_', '[', '\\' }) >= 0) throw new ArgumentException("A lease name prefix may not contain a pattern character.", nameof(prefix));
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(PostgresqlLeaseQueries.List).With("prefix", prefix + "%"), false, token).ConfigureAwait(false);
            List<Lease> leases = new List<Lease>(table.Rows.Count);
            foreach (DataRow row in table.Rows) leases.Add(FromRow(row));
            return leases;
        }

        private static Lease FromRow(DataRow row)
        {
            Lease lease = new Lease();
            lease.Name = RowReader.GetRequiredString(row, "name");
            lease.Holder = RowReader.GetRequiredString(row, "holder");
            lease.ExpiresUtc = RowReader.GetDateTime(row, "expiresutc");
            lease.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            lease.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            return lease;
        }
    }
}
