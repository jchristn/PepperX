namespace PepperX.Warden.Core.Database.Converters
{
    using System;
    using System.Data;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Maps <c>admins</c> rows to <see cref="Administrator"/> and binds its columns as statement parameters (named after
    /// the columns). Provider-neutral: <see cref="RowReader"/> absorbs each provider's column types.
    /// </summary>
    public static class AdministratorConverter
    {
        /// <summary>
        /// Map a row.
        /// </summary>
        /// <param name="row">Row with every column.</param>
        /// <returns>The record. Never null.</returns>
        public static Administrator FromRow(DataRow row)
        {
            ArgumentNullException.ThrowIfNull(row);
            Administrator obj = new Administrator();
            obj.Id = RowReader.GetRequiredString(row, "guid");
            obj.AccountId = RowReader.GetString(row, "accountguid");
            obj.FirstName = RowReader.GetRequiredString(row, "firstname");
            obj.LastName = RowReader.GetRequiredString(row, "lastname");
            obj.Email = RowReader.GetRequiredString(row, "email");
            obj.PasswordHash = RowReader.GetRequiredString(row, "passwordsha256");
            obj.PasswordSalt = RowReader.GetRequiredString(row, "passwordsalt");
            obj.PasswordAlgorithm = RowReader.GetRequiredString(row, "passwordalgorithm");
            obj.Telephone = RowReader.GetString(row, "telephone");
            obj.AdditionalData = RowReader.GetString(row, "additionaldata");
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
        public static SqlStatement Bind(SqlStatement statement, Administrator obj)
        {
            ArgumentNullException.ThrowIfNull(statement);
            ArgumentNullException.ThrowIfNull(obj);
            return statement
                .With("guid", obj.Id)
                .With("accountguid", obj.AccountId)
                .With("firstname", obj.FirstName)
                .With("lastname", obj.LastName)
                .With("email", obj.Email)
                .With("passwordsha256", obj.PasswordHash)
                .With("passwordsalt", obj.PasswordSalt)
                .With("passwordalgorithm", obj.PasswordAlgorithm)
                .With("telephone", obj.Telephone)
                .With("additionaldata", obj.AdditionalData)
                .With("isprotected", obj.IsProtected)
                .With("active", obj.Active)
                .With("createdutc", obj.CreatedUtc)
                .With("lastupdateutc", obj.LastUpdateUtc);
        }
    }
}
