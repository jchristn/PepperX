namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>snapshotownership</c> and <c>backupownership</c>. Parameters are named after columns; the
    /// resource column (<c>snapshotid</c>, <c>backupid</c>) is <c>@resourceid</c>.
    /// </summary>
    public static class SqlServerOwnershipQueries
    {
        /// <summary>
        /// Insert a snapshot record unless the snapshot has one.
        /// </summary>
        public const string InsertSnapshot = "IF NOT EXISTS (SELECT 1 FROM snapshotownership WHERE snapshotid = @resourceid) INSERT INTO snapshotownership (guid, snapshotid, tenantguid, containerguid, containername, backendname, active, createdutc, lastupdateutc) VALUES (@guid, @resourceid, @tenantguid, @containerguid, @containername, @backendname, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Insert a backup record unless the backup has one.
        /// </summary>
        public const string InsertBackup = "IF NOT EXISTS (SELECT 1 FROM backupownership WHERE backupid = @resourceid) INSERT INTO backupownership (guid, backupid, tenantguid, containerguid, containername, backendname, active, createdutc, lastupdateutc) VALUES (@guid, @resourceid, @tenantguid, @containerguid, @containername, @backendname, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// The record of a snapshot.
        /// </summary>
        public const string ReadSnapshot = "SELECT guid, snapshotid AS resourceid, tenantguid, containerguid, containername, backendname, active, createdutc, lastupdateutc FROM snapshotownership WHERE snapshotid = @resourceid";

        /// <summary>
        /// The record of a backup.
        /// </summary>
        public const string ReadBackup = "SELECT guid, backupid AS resourceid, tenantguid, containerguid, containername, backendname, active, createdutc, lastupdateutc FROM backupownership WHERE backupid = @resourceid";

        /// <summary>
        /// Delete the record of a snapshot.
        /// </summary>
        public const string DeleteSnapshot = "DELETE FROM snapshotownership WHERE snapshotid = @resourceid";

        /// <summary>
        /// Delete the record of a backup.
        /// </summary>
        public const string DeleteBackup = "DELETE FROM backupownership WHERE backupid = @resourceid";

        /// <summary>
        /// The containers a tenant's snapshot records name.
        /// </summary>
        public const string SnapshotContainers = "SELECT containerguid, containername, backendname, MAX(createdutc) AS createdutc FROM snapshotownership WHERE tenantguid = @tenantguid AND containerguid IS NOT NULL AND containername IS NOT NULL AND backendname IS NOT NULL GROUP BY containerguid, containername, backendname";

        /// <summary>
        /// The containers a tenant's backup records name.
        /// </summary>
        public const string BackupContainers = "SELECT containerguid, containername, backendname, MAX(createdutc) AS createdutc FROM backupownership WHERE tenantguid = @tenantguid AND containerguid IS NOT NULL AND containername IS NOT NULL AND backendname IS NOT NULL GROUP BY containerguid, containername, backendname";
    }
}
