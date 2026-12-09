namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>userroleassignments</c> rows to <see cref="UserRoleAssignment"/> and binds its columns as statement parameters (named after
    /// the columns). Provider-neutral: <see cref="RowReader"/> absorbs each provider's column types.
    /// </summary>
    public static class UserRoleAssignmentConverter
    {
        /// <summary>
        /// Map a row.
        /// </summary>
        /// <param name="row">Row with every column.</param>
        /// <returns>The record. Never null.</returns>
        public static UserRoleAssignment FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            UserRoleAssignment obj = new UserRoleAssignment();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.UserId = RowReader.GetRequiredString(row, "userguid");
            obj.RoleId = RowReader.GetString(row, "roleguid");
            obj.RoleName = RowReader.GetString(row, "rolename");
            obj.ResourceScope = Enum.Parse<ResourceScopeEnum>(RowReader.GetRequiredString(row, "resourcescope"), true);
            obj.ResourceId = RowReader.GetString(row, "resourceguid");
            obj.InheritsToChildren = RowReader.GetBoolean(row, "inheritstochildren");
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
        public static SqlStatement Bind(SqlStatement statement, UserRoleAssignment obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("tenantguid", obj.TenantId)
                .With("userguid", obj.UserId)
                .With("roleguid", obj.RoleId)
                .With("rolename", obj.RoleName)
                .With("resourcescope", obj.ResourceScope)
                .With("resourceguid", obj.ResourceId)
                .With("inheritstochildren", obj.InheritsToChildren)
                .With("isprotected", obj.IsProtected)
                .With("active", obj.Active)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
