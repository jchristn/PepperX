namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Operations a permission covers. <see cref="Write"/> expands to Create, Update, and Delete.
    /// </summary>
    public enum OperationTypeEnum
    {
        /// <summary>
        /// Every operation.
        /// </summary>
        All,

        /// <summary>
        /// Create resources.
        /// </summary>
        Create,

        /// <summary>
        /// Read resources.
        /// </summary>
        Read,

        /// <summary>
        /// Create, Update, and Delete.
        /// </summary>
        Write,

        /// <summary>
        /// Change resources.
        /// </summary>
        Update,

        /// <summary>
        /// Remove resources.
        /// </summary>
        Delete,

        /// <summary>
        /// Run or trigger operations.
        /// </summary>
        Execute,

        /// <summary>
        /// Privileged control-plane operations.
        /// </summary>
        Admin
    }
}
