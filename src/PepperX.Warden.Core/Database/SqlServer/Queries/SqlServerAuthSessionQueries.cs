namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>authsessions</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerAuthSessionQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, tenantguid, accountguid, administratorguid, userguid, credentialguid, principaltype, authscheme, tokenid, sourceip, useragent, expiresutc, lastusedutc, revokedutc, revocationreason, isprotected, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO authsessions (guid, tenantguid, accountguid, administratorguid, userguid, credentialguid, principaltype, authscheme, tokenid, sourceip, useragent, expiresutc, lastusedutc, revokedutc, revocationreason, isprotected, active, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @accountguid, @administratorguid, @userguid, @credentialguid, @principaltype, @authscheme, @tokenid, @sourceip, @useragent, @expiresutc, @lastusedutc, @revokedutc, @revocationreason, @isprotected, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Update.
        /// </summary>
        public const string Update = "UPDATE authsessions SET accountguid = @accountguid, administratorguid = @administratorguid, userguid = @userguid, credentialguid = @credentialguid, principaltype = @principaltype, authscheme = @authscheme, tokenid = @tokenid, sourceip = @sourceip, useragent = @useragent, expiresutc = @expiresutc, lastusedutc = @lastusedutc, revokedutc = @revokedutc, revocationreason = @revocationreason, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Select.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, accountguid, administratorguid, userguid, credentialguid, principaltype, authscheme, tokenid, sourceip, useragent, expiresutc, lastusedutc, revokedutc, revocationreason, isprotected, active, createdutc, lastupdateutc FROM authsessions WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM authsessions WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// SelectById.
        /// </summary>
        public const string SelectById = "SELECT guid, tenantguid, accountguid, administratorguid, userguid, credentialguid, principaltype, authscheme, tokenid, sourceip, useragent, expiresutc, lastusedutc, revokedutc, revocationreason, isprotected, active, createdutc, lastupdateutc FROM authsessions WHERE guid = @guid";

        /// <summary>
        /// Touch.
        /// </summary>
        public const string Touch = "UPDATE authsessions SET lastusedutc = @lastusedutc WHERE guid = @guid";

        /// <summary>
        /// Renew.
        /// </summary>
        public const string Renew = "UPDATE authsessions SET tokenid = @tokenid, expiresutc = @expiresutc WHERE guid = @guid AND revokedutc IS NULL";

        /// <summary>
        /// Revoke.
        /// </summary>
        public const string Revoke = "UPDATE authsessions SET revokedutc = @now, revocationreason = @reason, active = @inactive, lastupdateutc = @now WHERE revokedutc IS NULL AND guid = @guid";

        /// <summary>
        /// RevokeByUser.
        /// </summary>
        public const string RevokeByUser = "UPDATE authsessions SET revokedutc = @now, revocationreason = @reason, active = @inactive, lastupdateutc = @now WHERE revokedutc IS NULL AND tenantguid = @tenantguid AND userguid = @userguid";

        /// <summary>
        /// RevokeByCredential.
        /// </summary>
        public const string RevokeByCredential = "UPDATE authsessions SET revokedutc = @now, revocationreason = @reason, active = @inactive, lastupdateutc = @now WHERE revokedutc IS NULL AND tenantguid = @tenantguid AND credentialguid = @credentialguid";

        /// <summary>
        /// RevokeByTenant.
        /// </summary>
        public const string RevokeByTenant = "UPDATE authsessions SET revokedutc = @now, revocationreason = @reason, active = @inactive, lastupdateutc = @now WHERE revokedutc IS NULL AND tenantguid = @tenantguid";

        /// <summary>
        /// RevokeByAdministrator.
        /// </summary>
        public const string RevokeByAdministrator = "UPDATE authsessions SET revokedutc = @now, revocationreason = @reason, active = @inactive, lastupdateutc = @now WHERE revokedutc IS NULL AND administratorguid = @administratorguid";

        /// <summary>
        /// CountLive.
        /// </summary>
        public const string CountLive = "SELECT COUNT(*) AS c FROM authsessions WHERE revokedutc IS NULL AND ";

        /// <summary>
        /// DeleteExpired.
        /// </summary>
        public const string DeleteExpired = "DELETE FROM authsessions WHERE expiresutc < @before OR revokedutc < @before";

        /// <summary>
        /// CountExpired.
        /// </summary>
        public const string CountExpired = "SELECT COUNT(*) AS c FROM authsessions WHERE expiresutc < @before OR revokedutc < @before";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
