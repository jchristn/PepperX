namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>containers</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerFrontendContainerQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, tenantguid, name, backendname, createdbyguid, state, active, filenfs, filesmb, filereadonly, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO containers (guid, tenantguid, name, backendname, createdbyguid, state, active, filenfs, filesmb, filereadonly, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @name, @backendname, @createdbyguid, @state, @active, @filenfs, @filesmb, @filereadonly, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Read by ID within a tenant.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, name, backendname, createdbyguid, state, active, filenfs, filesmb, filereadonly, createdutc, lastupdateutc FROM containers WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Read by frontend name within a tenant.
        /// </summary>
        public const string SelectByName = "SELECT guid, tenantguid, name, backendname, createdbyguid, state, active, filenfs, filesmb, filereadonly, createdutc, lastupdateutc FROM containers WHERE tenantguid = @tenantguid AND name = @name";

        /// <summary>
        /// Read by backend name in any tenant.
        /// </summary>
        public const string SelectByBackendName = "SELECT guid, tenantguid, name, backendname, createdbyguid, state, active, filenfs, filesmb, filereadonly, createdutc, lastupdateutc FROM containers WHERE backendname = @backendname";

        /// <summary>
        /// Read by several backend names; <c>{0}</c> is the parameter list.
        /// </summary>
        public const string SelectByBackendNames = "SELECT guid, tenantguid, name, backendname, createdbyguid, state, active, filenfs, filesmb, filereadonly, createdutc, lastupdateutc FROM containers WHERE backendname IN ({0})";

        /// <summary>
        /// Select a tenant's records by several frontend names; <c>{0}</c> is the parameter list.
        /// </summary>
        public const string SelectByNames = "SELECT guid, tenantguid, name, backendname, createdbyguid, state, active, filenfs, filesmb, filereadonly, createdutc, lastupdateutc FROM containers WHERE tenantguid = @tenantguid AND name IN ({0})";

        /// <summary>
        /// Compare-and-set the state; reports the row it changed.
        /// </summary>
        public const string Transition = "UPDATE containers SET state = @tostate, lastupdateutc = @now OUTPUT inserted.guid WHERE tenantguid = @tenantguid AND guid = @guid AND state = @fromstate";

        /// <summary>
        /// Change how NFS and SMB clients may use a container; a null keeps the value. Reports the row it changed.
        /// </summary>
        public const string ChangeFileAccess = "UPDATE containers SET filenfs = COALESCE(@nfs, filenfs), filesmb = COALESCE(@smb, filesmb), filereadonly = COALESCE(@readonly, filereadonly), lastupdateutc = @now OUTPUT inserted.guid WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Replace the backend name of a provisioning record; reports the row it changed.
        /// </summary>
        public const string ChangeBackendName = "UPDATE containers SET backendname = @backendname, lastupdateutc = @now OUTPUT inserted.guid WHERE tenantguid = @tenantguid AND guid = @guid AND state = @state";

        /// <summary>
        /// Delete a container's RESP index mappings.
        /// </summary>
        public const string DeleteRespIndexes = "DELETE FROM containerrespindexes WHERE tenantguid = @tenantguid AND containerguid = @guid";

        /// <summary>
        /// Delete a container's RESP index mappings when the container is in a state.
        /// </summary>
        public const string DeleteRespIndexesInState = "DELETE FROM containerrespindexes WHERE tenantguid = @tenantguid AND containerguid = @guid AND EXISTS (SELECT 1 FROM containers WHERE tenantguid = @tenantguid AND guid = @guid AND state = @state)";

        /// <summary>
        /// Delete; reports the row it deleted.
        /// </summary>
        public const string Delete = "DELETE FROM containers OUTPUT deleted.guid WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete when in a state; reports the row it deleted.
        /// </summary>
        public const string DeleteInState = "DELETE FROM containers OUTPUT deleted.guid WHERE tenantguid = @tenantguid AND guid = @guid AND state = @state";

        /// <summary>
        /// Records not active, last updated before a time, oldest first.
        /// </summary>
        public const string ListPending = "SELECT guid, tenantguid, name, backendname, createdbyguid, state, active, filenfs, filesmb, filereadonly, createdutc, lastupdateutc FROM containers WHERE state <> @active AND lastupdateutc < @before ORDER BY lastupdateutc, id OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";

        /// <summary>
        /// First page of every record by ID.
        /// </summary>
        public const string ListFirstPage = "SELECT guid, tenantguid, name, backendname, createdbyguid, state, active, filenfs, filesmb, filereadonly, createdutc, lastupdateutc FROM containers ORDER BY guid OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";

        /// <summary>
        /// Next page of every record by ID.
        /// </summary>
        public const string ListPageAfter = "SELECT guid, tenantguid, name, backendname, createdbyguid, state, active, filenfs, filesmb, filereadonly, createdutc, lastupdateutc FROM containers WHERE guid > @after ORDER BY guid OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";

        /// <summary>
        /// Count records by state.
        /// </summary>
        public const string CountByState = "SELECT state, COUNT(*) AS c FROM containers GROUP BY state";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
