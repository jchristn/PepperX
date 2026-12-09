namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// Create or update a permission. Properties left null are not sent, so an update keeps their values.
    /// </summary>
    public class WardenPermissionRequest
    {
        #region Public-Members

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Permit or deny.
        /// </summary>
        public WardenPermissionTypeEnum? PermissionType { get; set; } = null;

        /// <summary>
        /// Resource types.
        /// </summary>
        public List<WardenResourceTypeEnum>? ResourceTypes { get; set; } = null;

        /// <summary>
        /// Operation types.
        /// </summary>
        public List<WardenOperationTypeEnum>? OperationTypes { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenPermissionRequest()
        {
        }

        #endregion
    }
}
