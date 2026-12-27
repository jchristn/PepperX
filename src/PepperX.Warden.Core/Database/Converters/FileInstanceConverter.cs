namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>fileinstances</c> rows.
    /// </summary>
    public static class FileInstanceConverter
    {
        /// <summary>
        /// Read a row.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <returns>The instance.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="row"/> is null.</exception>
        public static FileInstance FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            FileInstance obj = new FileInstance();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.HostKey = RowReader.GetString(row, "hostkey") ?? String.Empty;
            obj.SecretEncrypted = RowReader.GetRequiredString(row, "secretencrypted");
            obj.CreatedUtc = RowReader.GetDateTime(row, "createdutc");
            obj.LastUpdateUtc = RowReader.GetDateTime(row, "lastupdateutc");
            return obj;
        }

        /// <summary>
        /// Bind every column.
        /// </summary>
        /// <param name="statement">Statement.</param>
        /// <param name="obj">Instance.</param>
        /// <returns>The same statement.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SqlStatement Bind(SqlStatement statement, FileInstance obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("hostkey", obj.HostKey)
                .With("secretencrypted", obj.SecretEncrypted)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
