namespace PepperX.Warden.Core.Database.SqlServer.Queries
{
    /// <summary>
    /// SQL Server SQL for <c>admins</c>. Parameters are named after columns.
    /// </summary>
    public static class SqlServerAdministratorQueries
    {
        /// <summary>
        /// Every column, in model order.
        /// </summary>
        public const string Columns = "guid, accountguid, firstname, lastname, email, passwordsha256, passwordsalt, passwordalgorithm, telephone, additionaldata, isprotected, active, createdutc, lastupdateutc";

        /// <summary>
        /// Insert.
        /// </summary>
        public const string Insert = "INSERT INTO admins (guid, accountguid, firstname, lastname, email, passwordsha256, passwordsalt, passwordalgorithm, telephone, additionaldata, isprotected, active, createdutc, lastupdateutc) VALUES (@guid, @accountguid, @firstname, @lastname, @email, @passwordsha256, @passwordsalt, @passwordalgorithm, @telephone, @additionaldata, @isprotected, @active, @createdutc, @lastupdateutc)";

        /// <summary>
        /// Update.
        /// </summary>
        public const string Update = "UPDATE admins SET accountguid = @accountguid, firstname = @firstname, lastname = @lastname, email = @email, passwordsha256 = @passwordsha256, passwordsalt = @passwordsalt, passwordalgorithm = @passwordalgorithm, telephone = @telephone, additionaldata = @additionaldata, isprotected = @isprotected, active = @active, lastupdateutc = @lastupdateutc WHERE guid = @guid";

        /// <summary>
        /// Select.
        /// </summary>
        public const string Select = "SELECT guid, accountguid, firstname, lastname, email, passwordsha256, passwordsalt, passwordalgorithm, telephone, additionaldata, isprotected, active, createdutc, lastupdateutc FROM admins WHERE guid = @guid";

        /// <summary>
        /// Delete.
        /// </summary>
        public const string Delete = "DELETE FROM admins WHERE guid = @guid";

        /// <summary>
        /// ReadByEmail.
        /// </summary>
        public const string ReadByEmail = "SELECT guid, accountguid, firstname, lastname, email, passwordsha256, passwordsalt, passwordalgorithm, telephone, additionaldata, isprotected, active, createdutc, lastupdateutc FROM admins WHERE email = @email";

        /// <summary>
        /// Cascade step 0 of a delete (children before parents).
        /// </summary>
        public const string Cascade0 = "DELETE FROM authsessions WHERE administratorguid = @guid";

        /// <summary>
        /// Paging clause for enumerations.
        /// </summary>
        public const string Paging = "OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY";
    }
}
