namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>tenants</c> rows to <see cref="Tenant"/> and binds its columns as statement parameters (named after
    /// the columns). Provider-neutral: <see cref="RowReader"/> absorbs each provider's column types.
    /// </summary>
    public static class TenantConverter
    {
        /// <summary>
        /// Map a row.
        /// </summary>
        /// <param name="row">Row with every column.</param>
        /// <returns>The record. Never null.</returns>
        public static Tenant FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            Tenant obj = new Tenant();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.AccountId = RowReader.GetString(row, "accountguid");
            obj.ParentId = RowReader.GetString(row, "parentguid");
            obj.Name = RowReader.GetRequiredString(row, "name");
            obj.Region = RowReader.GetString(row, "region");
            obj.S3BaseDomain = RowReader.GetString(row, "s3basedomain");
            obj.RestBaseDomain = RowReader.GetString(row, "restbasedomain");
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
        public static SqlStatement Bind(SqlStatement statement, Tenant obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("accountguid", obj.AccountId)
                .With("parentguid", obj.ParentId)
                .With("name", obj.Name)
                .With("region", obj.Region)
                .With("s3basedomain", obj.S3BaseDomain)
                .With("restbasedomain", obj.RestBaseDomain)
                .With("isprotected", obj.IsProtected)
                .With("active", obj.Active)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
