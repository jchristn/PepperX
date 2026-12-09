namespace PepperX.Warden.Core.Database.Mysql.Queries
{
    using System;

    /// <summary>
    /// MySQL SQL for <c>authzversion</c>, the monotonic authorization counters (W5.8).
    /// </summary>
    public static class MysqlAuthzVersionQueries
    {
        /// <summary>
        /// Read one counter.
        /// </summary>
        public const string Select = "SELECT version FROM authzversion WHERE scope = @scope";

        /// <summary>
        /// Increment one counter, creating it at 1.
        /// </summary>
        public const string Increment = "INSERT INTO authzversion (scope, version, createdutc, lastupdateutc) VALUES (@scope, 1, @now, @now) AS incoming ON DUPLICATE KEY UPDATE version = authzversion.version + 1, lastupdateutc = incoming.lastupdateutc";

        /// <summary>
        /// Build the increment statement for a scope.
        /// </summary>
        /// <param name="scope">A tenant ID, or <c>_global</c>.</param>
        /// <returns>The statement.</returns>
        public static SqlStatement IncrementStatement(string scope)
        {
            return new SqlStatement(Increment).With("scope", scope).With("now", DateTime.UtcNow);
        }
    }
}
