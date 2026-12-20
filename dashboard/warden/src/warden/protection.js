/**
 * The protection policies that a tenant may choose for a container (ST18.2), in the shape that the copied container
 * form reads. The management API answers them in camelCase and without anything about the storage nodes: a policy is
 * available or not, and the form does not say why.
 */

const pascal = (value) => (value ? String(value).charAt(0).toUpperCase() + String(value).slice(1) : value);

/** @param {import('./api/wardenApi.js').TenantProtectionPolicy} policy */
export function toChoice(policy) {
  return {
    Id: policy.id,
    Name: policy.name,
    Scheme: pascal(policy.scheme),
    Copies: policy.copies,
    DataShards: policy.dataShards,
    ParityShards: policy.parityShards,
    FailureDomainLevel: pascal(policy.failureDomainLevel),
    IsDefault: Boolean(policy.isDefault),
    IsSatisfiable: Boolean(policy.available),
  };
}

/** @returns {Promise<object[]>} What the tenant may choose, by name. */
export async function offeredPolicies(api, tenantId) {
  const policies = await api.offeredPolicies(tenantId);
  return policies.map(toChoice).sort((a, b) => a.Name.localeCompare(b.Name));
}
