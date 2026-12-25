namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>clientcertificates</c> rows.
    /// </summary>
    public static class ClientCertificateConverter
    {
        /// <summary>
        /// Read a row.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <returns>The certificate.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="row"/> is null.</exception>
        public static ClientCertificate FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            ClientCertificate obj = new ClientCertificate();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.CredentialId = RowReader.GetRequiredString(row, "credentialguid");
            obj.UserId = RowReader.GetRequiredString(row, "userguid");
            obj.Name = RowReader.GetRequiredString(row, "name");
            obj.Thumbprint = RowReader.GetRequiredString(row, "thumbprint");
            obj.Subject = RowReader.GetString(row, "subject") ?? String.Empty;
            obj.Issuer = RowReader.GetString(row, "issuer") ?? String.Empty;
            obj.SerialNumber = RowReader.GetString(row, "serialnumber") ?? String.Empty;
            obj.NotBeforeUtc = RowReader.GetDateTime(row, "notbeforeutc");
            obj.NotAfterUtc = RowReader.GetDateTime(row, "notafterutc");
            obj.CertificatePem = RowReader.GetString(row, "certificatepem") ?? String.Empty;
            obj.Active = RowReader.GetBoolean(row, "active");
            obj.LastUsedUtc = RowReader.GetNullableDateTime(row, "lastusedutc");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            return obj;
        }

        /// <summary>
        /// Bind every column.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Certificate.</param>
        /// <returns>The same statement.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SqlStatement Bind(SqlStatement statement, ClientCertificate obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("tenantguid", obj.TenantId)
                .With("credentialguid", obj.CredentialId)
                .With("userguid", obj.UserId)
                .With("name", obj.Name)
                .With("thumbprint", obj.Thumbprint)
                .With("subject", obj.Subject)
                .With("issuer", obj.Issuer)
                .With("serialnumber", obj.SerialNumber)
                .With("notbeforeutc", obj.NotBeforeUtc)
                .With("notafterutc", obj.NotAfterUtc)
                .With("certificatepem", obj.CertificatePem)
                .With("active", obj.Active)
                .With("lastusedutc", obj.LastUsedUtc)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
