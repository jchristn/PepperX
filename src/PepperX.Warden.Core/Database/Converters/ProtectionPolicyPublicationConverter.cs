namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>protectionpolicypublications</c> rows.
    /// </summary>
    public static class ProtectionPolicyPublicationConverter
    {
        /// <summary>
        /// Read a row.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <returns>The record.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="row"/> is null.</exception>
        public static ProtectionPolicyPublication FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            ProtectionPolicyPublication obj = new ProtectionPolicyPublication();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.PolicyId = RowReader.GetRequiredString(row, "policyguid");
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.Active = RowReader.GetBoolean(row, "active");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            return obj;
        }

        /// <summary>
        /// Bind every column.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Record.</param>
        /// <returns>The same statement.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SqlStatement Bind(SqlStatement statement, ProtectionPolicyPublication obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("policyguid", obj.PolicyId)
                .With("tenantguid", obj.TenantId)
                .With("active", obj.Active)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
