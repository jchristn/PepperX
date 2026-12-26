namespace PepperX.Warden.Core.Database.Postgresql.Queries
{
    /// <summary>
    /// PostgreSQL SQL for <c>fileinstances</c>.
    /// </summary>
    public static class PostgresqlFileInstanceQueries
    {
        /// <summary>
        /// Add an instance.
        /// </summary>
        public const string Insert = "INSERT INTO fileinstances (guid, hostkey, secretencrypted, createdutc, lastupdateutc) VALUES (@guid, @hostkey, @secretencrypted, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Change an instance's host key and last use.
        /// </summary>
        public const string Update = "UPDATE fileinstances SET hostkey = @hostkey, lastupdateutc = @lastupdateutc WHERE guid = @guid";

        /// <summary>
        /// Every instance, oldest first.
        /// </summary>
        public const string List = "SELECT guid, hostkey, secretencrypted, createdutc, lastupdateutc FROM fileinstances ORDER BY id";

        /// <summary>
        /// Delete an instance.
        /// </summary>
        public const string Delete = "DELETE FROM fileinstances WHERE guid = @guid";
    }
}
