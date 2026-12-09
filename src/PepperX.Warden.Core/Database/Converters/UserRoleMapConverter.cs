namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>userrolemaps</c> rows to <see cref="UserRoleMap"/> and binds its columns as statement parameters (named after
    /// the columns). Provider-neutral: <see cref="RowReader"/> absorbs each provider's column types.
    /// </summary>
    public static class UserRoleMapConverter
    {
        /// <summary>
        /// Map a row.
        /// </summary>
        /// <param name="row">Row with every column.</param>
        /// <returns>The record. Never null.</returns>
        public static UserRoleMap FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            UserRoleMap obj = new UserRoleMap();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.UserId = RowReader.GetRequiredString(row, "userguid");
            obj.RoleId = RowReader.GetRequiredString(row, "roleguid");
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
        public static SqlStatement Bind(SqlStatement statement, UserRoleMap obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("tenantguid", obj.TenantId)
                .With("userguid", obj.UserId)
                .With("roleguid", obj.RoleId)
                .With("isprotected", obj.IsProtected)
                .With("active", obj.Active)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
