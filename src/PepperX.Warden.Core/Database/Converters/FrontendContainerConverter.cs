namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>containers</c> rows to <see cref="FrontendContainer"/> and binds its columns as statement parameters
    /// (named after the columns). Provider-neutral: <see cref="RowReader"/> absorbs each provider's column types.
    /// </summary>
    public static class FrontendContainerConverter
    {
        /// <summary>
        /// Map a row.
        /// </summary>
        /// <param name="row">Row with every column.</param>
        /// <returns>The record. Never null.</returns>
        public static FrontendContainer FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            FrontendContainer obj = new FrontendContainer();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.Name = RowReader.GetRequiredString(row, "name");
            obj.BackendName = RowReader.GetRequiredString(row, "backendname");
            obj.CreatedBy = RowReader.GetString(row, "createdbyguid");
            obj.State = Enum.Parse<ContainerStateEnum>(RowReader.GetRequiredString(row, "state"), true);
            obj.Active = RowReader.GetBoolean(row, "active");
            obj.FileAccess.Nfs = RowReader.GetBoolean(row, "filenfs");
            obj.FileAccess.Smb = RowReader.GetBoolean(row, "filesmb");
            obj.FileAccess.ReadOnly = RowReader.GetBoolean(row, "filereadonly");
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
        public static SqlStatement Bind(SqlStatement statement, FrontendContainer obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("tenantguid", obj.TenantId)
                .With("name", obj.Name)
                .With("backendname", obj.BackendName)
                .With("createdbyguid", obj.CreatedBy)
                .With("state", obj.State)
                .With("active", obj.Active)
                .With("filenfs", obj.FileAccess.Nfs)
                .With("filesmb", obj.FileAccess.Smb)
                .With("filereadonly", obj.FileAccess.ReadOnly)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
