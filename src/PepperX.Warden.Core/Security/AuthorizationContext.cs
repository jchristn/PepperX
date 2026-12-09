namespace PepperX.Warden.Core.Security
{
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// What the request may do (<c>AUTHENTICATION.md</c>, Authorization Context).
    /// </summary>
    public class AuthorizationContext
    {
        /// <summary>
        /// Outcome. <see cref="AuthorizationResultEnum.None"/> until authorization runs.
        /// </summary>
        public AuthorizationResultEnum Result { get; set; } = AuthorizationResultEnum.None;

        /// <summary>
        /// Requested resource type, or null before classification.
        /// </summary>
        public ResourceTypeEnum? ResourceType { get; set; } = null;

        /// <summary>
        /// Requested operation, or null before classification.
        /// </summary>
        public OperationTypeEnum? OperationType { get; set; } = null;

        /// <summary>
        /// Target resource ID (for example a frontend container ID), or null for tenant-level operations.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// Bypass that permitted the request (<c>Administrator</c>, <c>IsAdmin</c>, <c>IsTenantAdmin</c>), or null.
        /// </summary>
        public string? Bypass { get; set; } = null;

        /// <summary>
        /// IDs of the permissions that decided the outcome. Never null.
        /// </summary>
        public List<string> MatchedPermissions
        {
            get
            {
                return _MatchedPermissions;
            }
            set
            {
                _MatchedPermissions = value ?? new List<string>();
            }
        }

        private List<string> _MatchedPermissions = new List<string>();
    }
}
