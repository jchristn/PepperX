namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// An operation a permission or scope applies to. Values travel as camelCase strings.
    /// </summary>
    public enum WardenOperationTypeEnum
    {
        /// <summary>
        /// All.
        /// </summary>
        All,

        /// <summary>
        /// Create.
        /// </summary>
        Create,

        /// <summary>
        /// Read.
        /// </summary>
        Read,

        /// <summary>
        /// Write.
        /// </summary>
        Write,

        /// <summary>
        /// Update.
        /// </summary>
        Update,

        /// <summary>
        /// Delete.
        /// </summary>
        Delete,

        /// <summary>
        /// Execute.
        /// </summary>
        Execute,

        /// <summary>
        /// Admin.
        /// </summary>
        Admin
    }
}
