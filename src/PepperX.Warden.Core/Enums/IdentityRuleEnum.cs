namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Why an identity service refused an operation. Routes map these to status codes.
    /// </summary>
    public enum IdentityRuleEnum
    {
        /// <summary>
        /// The record, or a record it refers to, does not exist in the caller's tenant (404).
        /// </summary>
        NotFound,

        /// <summary>
        /// A unique value is already taken, such as an email address in the tenant (409).
        /// </summary>
        Conflict,

        /// <summary>
        /// The record is protected and cannot be deleted or renamed (409).
        /// </summary>
        Protected,

        /// <summary>
        /// The record is built in and cannot be changed through tenant operations; clone it instead (409).
        /// </summary>
        BuiltIn,

        /// <summary>
        /// A value is missing or malformed (400).
        /// </summary>
        Invalid,

        /// <summary>
        /// The caller may not do this to this record even though the route permits it, for example a tenant
        /// administrator changing a system administrator's user record or a caller nuking itself (403).
        /// </summary>
        Forbidden
    }
}
