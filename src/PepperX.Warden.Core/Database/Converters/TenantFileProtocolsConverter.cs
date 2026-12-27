namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>tenantfileprotocols</c> rows.
    /// </summary>
    public static class TenantFileProtocolsConverter
    {
        /// <summary>
        /// Read a row.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <returns>The settings.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="row"/> is null.</exception>
        public static TenantFileProtocols FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            TenantFileProtocols obj = new TenantFileProtocols();
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.Nfs.Enabled = RowReader.GetBoolean(row, "nfsenabled");
            obj.Nfs.Tls = Enum.Parse<FileAuthModeEnum>(RowReader.GetRequiredString(row, "nfstls"), true);
            obj.Nfs.Kerberos = Enum.Parse<FileAuthModeEnum>(RowReader.GetRequiredString(row, "nfskerberos"), true);
            obj.Nfs.KerberosMinimumFlavor = Enum.Parse<KerberosFlavorEnum>(RowReader.GetRequiredString(row, "nfskerberosminimum"), true);
            obj.Smb.Enabled = RowReader.GetBoolean(row, "smbenabled");
            obj.Smb.AccessKey = RowReader.GetBoolean(row, "smbaccesskey");
            obj.Smb.Password = RowReader.GetBoolean(row, "smbpassword");
            obj.Smb.Kerberos = RowReader.GetBoolean(row, "smbkerberos");
            obj.Smb.Encryption = Enum.Parse<SmbEncryptionEnum>(RowReader.GetRequiredString(row, "smbencryption"), true);
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            return obj;
        }

        /// <summary>
        /// Bind every column.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Settings.</param>
        /// <returns>The same statement.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SqlStatement Bind(SqlStatement statement, TenantFileProtocols obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("tenantguid", obj.TenantId)
                .With("nfsenabled", obj.Nfs.Enabled)
                .With("nfstls", obj.Nfs.Tls.ToString())
                .With("nfskerberos", obj.Nfs.Kerberos.ToString())
                .With("nfskerberosminimum", obj.Nfs.KerberosMinimumFlavor.ToString())
                .With("smbenabled", obj.Smb.Enabled)
                .With("smbaccesskey", obj.Smb.AccessKey)
                .With("smbpassword", obj.Smb.Password)
                .With("smbkerberos", obj.Smb.Kerberos)
                .With("smbencryption", obj.Smb.Encryption.ToString())
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
