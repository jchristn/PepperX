namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>clientcertificates</c> (archive/FILE_PROTOCOLS_PLAN.md FP9). Parameters are named after columns.
    /// </summary>
    public static class SqlServerClientCertificateQueries
    {
        /// <summary>
        /// Every column.
        /// </summary>
        public const string Columns = "guid, tenantguid, credentialguid, userguid, name, thumbprint, subject, issuer, serialnumber, notbeforeutc, notafterutc, certificatepem, active, lastusedutc, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO clientcertificates (guid, tenantguid, credentialguid, userguid, name, thumbprint, subject, issuer, serialnumber, notbeforeutc, notafterutc, certificatepem, active, lastusedutc, createdutc, lastupdateutc) VALUES (@guid, @tenantguid, @credentialguid, @userguid, @name, @thumbprint, @subject, @issuer, @serialnumber, @notbeforeutc, @notafterutc, @certificatepem, @active, @lastusedutc, @createdutc, @lastupdateutc)";

        /// <summary>
        /// One certificate of a tenant.
        /// </summary>
        public const string Select = "SELECT guid, tenantguid, credentialguid, userguid, name, thumbprint, subject, issuer, serialnumber, notbeforeutc, notafterutc, certificatepem, active, lastusedutc, createdutc, lastupdateutc FROM clientcertificates WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// A certificate by thumbprint.
        /// </summary>
        public const string ReadByThumbprint = "SELECT guid, tenantguid, credentialguid, userguid, name, thumbprint, subject, issuer, serialnumber, notbeforeutc, notafterutc, certificatepem, active, lastusedutc, createdutc, lastupdateutc FROM clientcertificates WHERE thumbprint = @thumbprint";

        /// <summary>
        /// Change name and state.
        /// </summary>
        public const string Update = "UPDATE clientcertificates SET name = @name, active = @active, lastupdateutc = @lastupdateutc WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM clientcertificates WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Record a use.
        /// </summary>
        public const string Touch = "UPDATE clientcertificates SET lastusedutc = @lastusedutc WHERE tenantguid = @tenantguid AND guid = @guid";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
