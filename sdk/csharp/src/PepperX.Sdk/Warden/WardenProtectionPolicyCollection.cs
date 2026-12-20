namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// The protection policies a tenant may choose for its containers
    /// (<c>/v1.0/tenants/{tenantGuid}/protection-policies</c>), by name. Thread-safe.
    /// </summary>
    public sealed class WardenProtectionPolicyCollection : WardenPagedCollection<WardenTenantProtectionPolicy, WardenEnumerationQuery>
    {
        #region Constructors-and-Factories

        internal WardenProtectionPolicyCollection(WardenTransport transport, string tenantPath)
            : base(transport, tenantPath + "/protection-policies")
        {
        }

        #endregion
    }
}
