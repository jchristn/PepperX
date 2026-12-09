namespace PepperX.Warden.Core.Database.Sqlite.Queries
{
    /// <summary>
    /// SQLite SQL for <c>requesthistory</c> and <c>requesthistoryheaders</c>. Parameters are named after columns.
    /// </summary>
    public static class SqliteRequestHistoryQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, tenantguid, userguid, principalname, protocol, method, path, url, statuscode, durationms, sourceip, requestbody, requestbodybytes, requestbodytruncated, responsebody, responsebodybytes, responsebodytruncated, completedutc, active, createdutc, lastupdateutc";

        /// <summary>
        /// Columns for enumeration: everything except the bodies.
        /// </summary>
        public const string ListColumns = "guid, tenantguid, userguid, principalname, protocol, method, path, url, statuscode, durationms, sourceip, requestbodybytes, requestbodytruncated, responsebodybytes, responsebodytruncated, completedutc, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert an entry.
        /// </summary>
        public const string Insert = "INSERT INTO requesthistory (guid, tenantguid, userguid, principalname, protocol, method, path, url, statuscode, durationms, sourceip, requestbody, requestbodybytes, requestbodytruncated, responsebody, responsebodybytes, responsebodytruncated, completedutc, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @userguid, @principalname, @protocol, @method, @path, @url, @statuscode, @durationms, @sourceip, @requestbody, @requestbodybytes, @requestbodytruncated, @responsebody, @responsebodybytes, @responsebodytruncated, @completedutc, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Insert a header row.
        /// </summary>
        public const string InsertHeader = "INSERT INTO requesthistoryheaders (requestguid, tenantguid, direction, name, value, createdutc) VALUES (@requestguid, @tenantguid, @direction, @name, @value, @createdutc)";

        /// <summary>
        /// Select one entry within a tenant.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, userguid, principalname, protocol, method, path, url, statuscode, durationms, sourceip, requestbody, requestbodybytes, requestbodytruncated, responsebody, responsebodybytes, responsebodytruncated, completedutc, active, createdutc, lastupdateutc FROM requesthistory WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Select one entry in any tenant.
        /// </summary>
        public const string SelectById = "SELECT guid, tenantguid, userguid, principalname, protocol, method, path, url, statuscode, durationms, sourceip, requestbody, requestbodybytes, requestbodytruncated, responsebody, responsebodybytes, responsebodytruncated, completedutc, active, createdutc, lastupdateutc FROM requesthistory WHERE guid = @guid";

        /// <summary>
        /// Select an entry's header rows.
        /// </summary>
        public const string SelectHeaders = "SELECT direction, name, value FROM requesthistoryheaders WHERE requestguid = @guid ORDER BY id";

        /// <summary>
        /// Delete one entry within a tenant.
        /// </summary>
        public const string Delete = "DELETE FROM requesthistory WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete one entry in any tenant.
        /// </summary>
        public const string DeleteById = "DELETE FROM requesthistory WHERE guid = @guid";

        /// <summary>
        /// Delete an entry's header rows.
        /// </summary>
        public const string DeleteHeaders = "DELETE FROM requesthistoryheaders WHERE requestguid = @guid";

        /// <summary>
        /// Count prefix; a filter predicate follows.
        /// </summary>
        public const string CountWhere = "SELECT COUNT(*) AS c FROM requesthistory";

        /// <summary>
        /// Delete prefix; a filter predicate follows.
        /// </summary>
        public const string DeleteWhere = "DELETE FROM requesthistory";

        /// <summary>
        /// Header delete prefix; a filter predicate over <c>requesthistory</c> and a closing parenthesis follow.
        /// </summary>
        public const string DeleteHeadersWhere = "DELETE FROM requesthistoryheaders WHERE requestguid IN (SELECT guid FROM requesthistory";

        /// <summary>
        /// Count entries created before @cutoff.
        /// </summary>
        public const string CountOlderThan = "SELECT COUNT(*) AS c FROM requesthistory WHERE createdutc < @cutoff";

        /// <summary>
        /// Delete entries created before @cutoff.
        /// </summary>
        public const string DeleteOlderThan = "DELETE FROM requesthistory WHERE createdutc < @cutoff";

        /// <summary>
        /// Delete header rows created before @cutoff (a header row has its entry's creation time).
        /// </summary>
        public const string DeleteHeadersOlderThan = "DELETE FROM requesthistoryheaders WHERE createdutc < @cutoff";

        /// <summary>
        /// Bucket index of a row: whole widths of @bucketms milliseconds between @f_from and <c>createdutc</c>.
        /// </summary>
        public const string BucketIndex = "CAST(ROUND((julianday(createdutc) - julianday(@f_from)) * 86400000.0) AS INTEGER) / @bucketms";

        /// <summary>
        /// Summary prefix; a filter predicate (which bounds the range) and <see cref="SummaryGroup"/> follow.
        /// </summary>
        public const string SummarySelect = "SELECT b, COUNT(*) AS c, SUM(CASE WHEN statuscode < 400 THEN 1 ELSE 0 END) AS s, SUM(durationms) AS d FROM (SELECT CAST(ROUND((julianday(createdutc) - julianday(@f_from)) * 86400000.0) AS INTEGER) / @bucketms AS b, statuscode, durationms FROM requesthistory";

        /// <summary>
        /// Summary suffix.
        /// </summary>
        public const string SummaryGroup = ") t GROUP BY b";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "LIMIT @take OFFSET @skip";
    }
}
