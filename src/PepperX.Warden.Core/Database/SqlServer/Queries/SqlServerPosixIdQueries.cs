namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>posixidcounters</c> and the POSIX columns of <c>users</c> and <c>credentials</c> (archive/FILE_PROTOCOLS_PLAN.md FP9). Parameters are named after columns.
    /// </summary>
    public static class SqlServerPosixIdQueries
    {
        /// <summary>
        /// Take the tenant's next counter value (read back with <see cref="Current"/> in the same transaction).
        /// </summary>
        public const string Next = "MERGE posixidcounters WITH (HOLDLOCK) AS t USING (SELECT @tenantguid AS tenantguid) AS s ON t.tenantguid = s.tenantguid WHEN MATCHED THEN UPDATE SET nextid = t.nextid + 1, lastupdateutc = @now WHEN NOT MATCHED THEN INSERT (tenantguid, nextid, createdutc, lastupdateutc) VALUES (@tenantguid, 1, @now, @now);";

        /// <summary>
        /// The tenant's counter.
        /// </summary>
        public const string Current = "SELECT nextid FROM posixidcounters WHERE tenantguid = @tenantguid";

        /// <summary>
        /// Users and credentials of a tenant with a uid.
        /// </summary>
        public const string UidHolders = "SELECT guid FROM users WHERE tenantguid = @tenantguid AND posixuid = @uid UNION ALL SELECT guid FROM credentials WHERE tenantguid = @tenantguid AND posixuid = @uid";

        /// <summary>
        /// Set a user's ids.
        /// </summary>
        public const string SetUser = "UPDATE users SET posixuid = @posixuid, posixgid = @posixgid WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Set a credential's ids.
        /// </summary>
        public const string SetCredential = "UPDATE credentials SET posixuid = @posixuid, posixgid = @posixgid WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Set a user's ids only when it has none yet.
        /// </summary>
        public const string ClaimUser = "UPDATE users SET posixuid = @posixuid, posixgid = @posixgid WHERE tenantguid = @tenantguid AND guid = @guid AND posixuid IS NULL";

        /// <summary>
        /// Set a credential's ids only when it has none yet.
        /// </summary>
        public const string ClaimCredential = "UPDATE credentials SET posixuid = @posixuid, posixgid = @posixgid WHERE tenantguid = @tenantguid AND guid = @guid AND posixuid IS NULL";
    }
}
