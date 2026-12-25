namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>credentials</c> rows to <see cref="Credential"/> and binds its columns as statement parameters (named after
    /// the columns). Provider-neutral: <see cref="RowReader"/> absorbs each provider's column types.
    /// </summary>
    public static class CredentialConverter
    {
        /// <summary>
        /// Map a row.
        /// </summary>
        /// <param name="row">Row with every column.</param>
        /// <returns>The record. Never null.</returns>
        public static Credential FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            Credential obj = new Credential();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.UserId = RowReader.GetRequiredString(row, "userguid");
            obj.Name = RowReader.GetRequiredString(row, "name");
            obj.AccessKey = RowReader.GetRequiredString(row, "accesskey");
            obj.SecretKeyEncrypted = RowReader.GetRequiredString(row, "secretkeyencrypted");
            obj.SecretKeyLast4 = RowReader.GetRequiredString(row, "secretkeylast4");
            obj.AuthMode = Enum.Parse<AuthModeEnum>(RowReader.GetRequiredString(row, "authmode"), true);
            obj.LastUsedUtc = RowReader.GetNullableDateTime(row, "lastusedutc");
            obj.ExpiresUtc = RowReader.GetNullableDateTime(row, "expiresutc");
            obj.IsProtected = RowReader.GetBoolean(row, "isprotected");
            obj.Active = RowReader.GetBoolean(row, "active");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            obj.PosixUid = RowReader.GetNullableInt64(row, "posixuid");
            obj.PosixGid = RowReader.GetNullableInt64(row, "posixgid");
            return obj;
        }

        /// <summary>
        /// Bind every column of a record as a parameter.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Record.</param>
        /// <returns>The statement.</returns>
        public static SqlStatement Bind(SqlStatement statement, Credential obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("tenantguid", obj.TenantId)
                .With("userguid", obj.UserId)
                .With("name", obj.Name)
                .With("accesskey", obj.AccessKey)
                .With("secretkeyencrypted", obj.SecretKeyEncrypted)
                .With("secretkeylast4", obj.SecretKeyLast4)
                .With("authmode", obj.AuthMode)
                .With("lastusedutc", obj.LastUsedUtc)
                .With("expiresutc", obj.ExpiresUtc)
                .With("isprotected", obj.IsProtected)
                .With("active", obj.Active)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc)
                .With("posixuid", obj.PosixUid)
                .With("posixgid", obj.PosixGid);
        }
    }
}
