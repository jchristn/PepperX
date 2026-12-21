namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>snapshotownership</c> and <c>backupownership</c> rows. Both tables have the same columns except the
    /// resource column (<c>snapshotid</c>, <c>backupid</c>), which queries select as <c>resourceid</c>.
    /// </summary>
    public static class OwnershipRecordConverter
    {
        /// <summary>
        /// Read a row.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <param name="kind">Which table the row came from.</param>
        /// <returns>The record.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="row"/> is null.</exception>
        public static OwnershipRecord FromRow(DataRow row, OwnershipKindEnum kind)
        {
            ArgumentNullException.ThrowIfNull(row);
            OwnershipRecord obj = new OwnershipRecord();
            obj.Kind = kind;
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.ResourceId = RowReader.GetRequiredString(row, "resourceid");
            obj.TenantId = RowReader.GetRequiredString(row, "tenantguid");
            obj.ContainerId = RowReader.GetString(row, "containerguid");
            obj.ContainerName = RowReader.GetString(row, "containername");
            obj.BackendName = RowReader.GetString(row, "backendname");
            obj.Active = RowReader.GetBoolean(row, "active");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            return obj;
        }

        /// <summary>
        /// Read a row of a container summary (<c>containerguid</c>, <c>containername</c>, <c>backendname</c>,
        /// <c>createdutc</c>).
        /// </summary>
        /// <param name="row">Row.</param>
        /// <param name="kind">Which table the row came from.</param>
        /// <param name="tenantId">Tenant the summary was read for.</param>
        /// <returns>The record, with no resource ID.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="row"/> is null.</exception>
        public static OwnershipRecord ContainerFromRow(DataRow row, OwnershipKindEnum kind, string tenantId)
        {
            ArgumentNullException.ThrowIfNull(row);
            OwnershipRecord obj = new OwnershipRecord();
            obj.Kind = kind;
            obj.Id = String.Empty;
            obj.TenantId = tenantId;
            obj.ContainerId = RowReader.GetString(row, "containerguid");
            obj.ContainerName = RowReader.GetString(row, "containername");
            obj.BackendName = RowReader.GetString(row, "backendname");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = obj.CreatedUtc;
            return obj;
        }

        /// <summary>
        /// Bind every column (the resource column as <c>resourceid</c>).
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Record.</param>
        /// <returns>The same statement.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SqlStatement Bind(SqlStatement statement, OwnershipRecord obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("resourceid", obj.ResourceId)
                .With("tenantguid", obj.TenantId)
                .With("containerguid", obj.ContainerId)
                .With("containername", obj.ContainerName)
                .With("backendname", obj.BackendName)
                .With("active", obj.Active)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
