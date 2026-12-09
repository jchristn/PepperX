namespace PepperX.Warden.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// PostgreSQL SQL for <c>leases</c>.
    /// </summary>
    public static class PostgresqlLeaseQueries
    {
        /// <summary>
        /// Take or renew a lease when it is free, ours, or expired. The database re-checks the condition under the row
        /// lock, so two replicas cannot both take an expired lease.
        /// </summary>
        public const string Claim = "UPDATE leases SET holder = @holder, expiresutc = @expiresutc, lastupdateutc = @now WHERE name = @name AND (holder = @holder OR expiresutc < @now)";

        /// <summary>
        /// Create a lease; the unique index on the name refuses a second.
        /// </summary>
        public const string Insert = "INSERT INTO leases (name, holder, expiresutc, createdutc, lastupdateutc) VALUES (@name, @holder, @expiresutc, @now, @now)";

        /// <summary>
        /// Read a lease.
        /// </summary>
        public const string Read = "SELECT name, holder, expiresutc, createdutc, lastupdateutc FROM leases WHERE name = @name";

        /// <summary>
        /// List leases by name prefix (the parameter ends with <c>%</c>).
        /// </summary>
        public const string List = "SELECT name, holder, expiresutc, createdutc, lastupdateutc FROM leases WHERE name LIKE @prefix ORDER BY name";

        /// <summary>
        /// Release a lease held by a holder.
        /// </summary>
        public const string Release = "DELETE FROM leases WHERE name = @name AND holder = @holder";
    }
}
