namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>authsessions</c> rows to <see cref="AuthSession"/> and binds its columns as statement parameters (named after
    /// the columns). Provider-neutral: <see cref="RowReader"/> absorbs each provider's column types.
    /// </summary>
    public static class AuthSessionConverter
    {
        /// <summary>
        /// Map a row.
        /// </summary>
        /// <param name="row">Row with every column.</param>
        /// <returns>The record. Never null.</returns>
        public static AuthSession FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            AuthSession obj = new AuthSession();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.TenantId = RowReader.GetString(row, "tenantguid");
            obj.AccountId = RowReader.GetString(row, "accountguid");
            obj.AdministratorId = RowReader.GetString(row, "administratorguid");
            obj.UserId = RowReader.GetString(row, "userguid");
            obj.CredentialId = RowReader.GetString(row, "credentialguid");
            obj.PrincipalType = Enum.Parse<PrincipalTypeEnum>(RowReader.GetRequiredString(row, "principaltype"), true);
            obj.AuthScheme = Enum.Parse<AuthSchemeEnum>(RowReader.GetRequiredString(row, "authscheme"), true);
            obj.TokenId = RowReader.GetRequiredString(row, "tokenid");
            obj.SourceIp = RowReader.GetString(row, "sourceip");
            obj.UserAgent = RowReader.GetString(row, "useragent");
            obj.ExpiresUtc = RowReader.GetDateTime(row, "expiresutc");
            obj.LastUsedUtc = RowReader.GetNullableDateTime(row, "lastusedutc");
            obj.RevokedUtc = RowReader.GetNullableDateTime(row, "revokedutc");
            obj.RevocationReason = RowReader.GetString(row, "revocationreason");
            obj.IsProtected = RowReader.GetBoolean(row, "isprotected");
            obj.Active = RowReader.GetBoolean(row, "active");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            return obj;
        }

        /// <summary>
        /// Bind every column of a record as a parameter.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Record.</param>
        /// <returns>The statement.</returns>
        public static SqlStatement Bind(SqlStatement statement, AuthSession obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("tenantguid", obj.TenantId)
                .With("accountguid", obj.AccountId)
                .With("administratorguid", obj.AdministratorId)
                .With("userguid", obj.UserId)
                .With("credentialguid", obj.CredentialId)
                .With("principaltype", obj.PrincipalType)
                .With("authscheme", obj.AuthScheme)
                .With("tokenid", obj.TokenId)
                .With("sourceip", obj.SourceIp)
                .With("useragent", obj.UserAgent)
                .With("expiresutc", obj.ExpiresUtc)
                .With("lastusedutc", obj.LastUsedUtc)
                .With("revokedutc", obj.RevokedUtc)
                .With("revocationreason", obj.RevocationReason)
                .With("isprotected", obj.IsProtected)
                .With("active", obj.Active)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
