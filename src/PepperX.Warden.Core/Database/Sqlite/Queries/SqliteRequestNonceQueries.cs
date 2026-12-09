namespace PepperX.Warden.Core.Database.Sqlite.Queries
{
    /// <summary>
    /// SQLite SQL for <c>requestnonces</c>.
    /// </summary>
    public static class SqliteRequestNonceQueries
    {
        /// <summary>
        /// Insert a nonce; the unique index refuses a replay.
        /// </summary>
        public const string Insert = "INSERT INTO requestnonces (tenantguid, accesskey, nonce, expiresutc, createdutc) VALUES (@tenantguid, @accesskey, @nonce, @expiresutc, @createdutc)";

        /// <summary>
        /// Count one nonce.
        /// </summary>
        public const string Count = "SELECT COUNT(*) AS c FROM requestnonces WHERE tenantguid = @tenantguid AND accesskey = @accesskey AND nonce = @nonce";

        /// <summary>
        /// Delete expired nonces.
        /// </summary>
        public const string Prune = "DELETE FROM requestnonces WHERE expiresutc < @before";
    }
}
