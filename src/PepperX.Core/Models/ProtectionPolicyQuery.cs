namespace PepperX.Core.Models
{
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;

    /// <summary>
    /// Which protection policies to list. Null filters match everything.
    /// </summary>
    public class ProtectionPolicyQuery : EnumerationQuery
    {
        /// <summary>
        /// Scheme.
        /// </summary>
        public ProtectionSchemeEnum? Scheme { get; set; } = null;

        /// <summary>
        /// Whether it is the default policy.
        /// </summary>
        public bool? IsDefault { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ProtectionPolicyQuery()
        {
        }
    }
}
