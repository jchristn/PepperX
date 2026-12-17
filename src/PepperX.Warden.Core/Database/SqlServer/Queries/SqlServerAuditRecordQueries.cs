namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>auditrecords</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerAuditRecordQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, eventtype, requestid, correlationid, traceid, protocol, authscheme, principaltype, principalguid, sessionguid, tenantguid, resourceguid, userguid, credentialguid, requesttype, httpmethod, urlpath, sourceip, authenticationresult, authorizationresult, denialreason, bypassreason, requiredpermission, resourcetype, statuscode, statusdescription, details, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO auditrecords (guid, eventtype, requestid, correlationid, traceid, protocol, authscheme, principaltype, principalguid, sessionguid, tenantguid, resourceguid, userguid, credentialguid, requesttype, httpmethod, urlpath, sourceip, authenticationresult, authorizationresult, denialreason, bypassreason, requiredpermission, resourcetype, statuscode, statusdescription, details, active, createdutc, lastupdateutc) VALUES (@guid, @eventtype, @requestid, @correlationid, @traceid, @protocol, @authscheme, @principaltype, @principalguid, @sessionguid, @tenantguid, @resourceguid, @userguid, @credentialguid, @requesttype, @httpmethod, @urlpath, @sourceip, @authenticationresult, @authorizationresult, @denialreason, @bypassreason, @requiredpermission, @resourcetype, @statuscode, @statusdescription, @details, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Select one record within a tenant.
        /// </summary>
        public const string Select = "SELECT guid, eventtype, requestid, correlationid, traceid, protocol, authscheme, principaltype, principalguid, sessionguid, tenantguid, resourceguid, userguid, credentialguid, requesttype, httpmethod, urlpath, sourceip, authenticationresult, authorizationresult, denialreason, bypassreason, requiredpermission, resourcetype, statuscode, statusdescription, details, active, createdutc, lastupdateutc FROM auditrecords WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Select one record in any tenant.
        /// </summary>
        public const string SelectById = "SELECT guid, eventtype, requestid, correlationid, traceid, protocol, authscheme, principaltype, principalguid, sessionguid, tenantguid, resourceguid, userguid, credentialguid, requesttype, httpmethod, urlpath, sourceip, authenticationresult, authorizationresult, denialreason, bypassreason, requiredpermission, resourcetype, statuscode, statusdescription, details, active, createdutc, lastupdateutc FROM auditrecords WHERE guid = @guid";

        /// <summary>
        /// Delete one record within a tenant.
        /// </summary>
        public const string Delete = "DELETE FROM auditrecords WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete one record in any tenant.
        /// </summary>
        public const string DeleteById = "DELETE FROM auditrecords WHERE guid = @guid";

        /// <summary>
        /// Count prefix; a filter predicate follows.
        /// </summary>
        public const string CountWhere = "SELECT COUNT(*) AS c FROM auditrecords";

        /// <summary>
        /// Delete prefix; a filter predicate follows.
        /// </summary>
        public const string DeleteWhere = "DELETE FROM auditrecords";

        /// <summary>
        /// Count records created before @cutoff.
        /// </summary>
        public const string CountOlderThan = "SELECT COUNT(*) AS c FROM auditrecords WHERE createdutc < @cutoff";

        /// <summary>
        /// Delete records created before @cutoff.
        /// </summary>
        public const string DeleteOlderThan = "DELETE FROM auditrecords WHERE createdutc < @cutoff";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
