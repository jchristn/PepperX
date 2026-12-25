namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>users</c> rows to <see cref="User"/> and binds its columns as statement parameters (named after
    /// the columns). Provider-neutral: <see cref="RowReader"/> absorbs each provider's column types.
    /// </summary>
    public static class UserConverter
    {
        /// <summary>
        /// Map a row.
        /// </summary>
        /// <param name="row">Row with every column.</param>
        /// <returns>The record. Never null.</returns>
        public static User FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            User obj = new User();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.FirstName = RowReader.GetRequiredString(row, "firstname");
            obj.LastName = RowReader.GetRequiredString(row, "lastname");
            obj.Email = RowReader.GetRequiredString(row, "email");
            obj.PasswordHash = RowReader.GetRequiredString(row, "passwordsha256");
            obj.PasswordSalt = RowReader.GetRequiredString(row, "passwordsalt");
            obj.PasswordAlgorithm = RowReader.GetRequiredString(row, "passwordalgorithm");
            obj.IsAdmin = RowReader.GetBoolean(row, "isadmin");
            obj.IsTenantAdmin = RowReader.GetBoolean(row, "istenantadmin");
            obj.IsProtected = RowReader.GetBoolean(row, "isprotected");
            obj.Active = RowReader.GetBoolean(row, "active");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            obj.PosixUid = RowReader.GetNullableInt64(row, "posixuid");
            obj.PosixGid = RowReader.GetNullableInt64(row, "posixgid");
            obj.SmbPasswordEncrypted = RowReader.GetString(row, "smbpasswordencrypted");
            obj.SmbPasswordSetUtc = RowReader.GetNullableDateTime(row, "smbpasswordsetutc");
            return obj;
        }

        /// <summary>
        /// Bind every column of a record as a parameter.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Record.</param>
        /// <returns>The statement.</returns>
        public static SqlStatement Bind(SqlStatement statement, User obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("tenantguid", obj.TenantId)
                .With("firstname", obj.FirstName)
                .With("lastname", obj.LastName)
                .With("email", obj.Email)
                .With("passwordsha256", obj.PasswordHash)
                .With("passwordsalt", obj.PasswordSalt)
                .With("passwordalgorithm", obj.PasswordAlgorithm)
                .With("isadmin", obj.IsAdmin)
                .With("istenantadmin", obj.IsTenantAdmin)
                .With("isprotected", obj.IsProtected)
                .With("active", obj.Active)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc)
                .With("posixuid", obj.PosixUid)
                .With("posixgid", obj.PosixGid)
                .With("smbpasswordencrypted", obj.SmbPasswordEncrypted)
                .With("smbpasswordsetutc", obj.SmbPasswordSetUtc);
        }
    }
}
