namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>credentialscopeassignments</c> rows to <see cref="CredentialScopeAssignment"/> and binds its columns as statement parameters (named after
    /// the columns). Provider-neutral: <see cref="RowReader"/> absorbs each provider's column types.
    /// </summary>
    public static class CredentialScopeAssignmentConverter
    {
        /// <summary>
        /// Map a row.
        /// </summary>
        /// <param name="row">Row with every column.</param>
        /// <returns>The record. Never null.</returns>
        public static CredentialScopeAssignment FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            CredentialScopeAssignment obj = new CredentialScopeAssignment();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.CredentialId = RowReader.GetRequiredString(row, "credentialguid");
            obj.RoleId = RowReader.GetString(row, "roleguid");
            obj.RoleName = RowReader.GetString(row, "rolename");
            obj.ResourceScope = Enum.Parse<ResourceScopeEnum>(RowReader.GetRequiredString(row, "resourcescope"), true);
            obj.ResourceId = RowReader.GetString(row, "resourceguid");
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
        public static SqlStatement Bind(SqlStatement statement, CredentialScopeAssignment obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("tenantguid", obj.TenantId)
                .With("credentialguid", obj.CredentialId)
                .With("roleguid", obj.RoleId)
                .With("rolename", obj.RoleName)
                .With("resourcescope", obj.ResourceScope)
                .With("resourceguid", obj.ResourceId)
                .With("isprotected", obj.IsProtected)
                .With("active", obj.Active)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
