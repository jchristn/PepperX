/**
 * Which protection policy a container uses: the choice in the create dialog and the edit form, and the read-only form.
 *
 * Memory mode keeps one copy in memory whatever a policy says, so it has nothing to choose, and a deployment with one
 * storage node offers the choice only when a policy other than the default can be met.
 *
 * On Warden a tenant chooses among the policies that are published to it (`offeredPolicies` in the context). It learns
 * nothing about the storage nodes: a policy is available or not. A policy that the container has but that is no longer
 * published stays, until the container moves to another. Volatile and re-protecting are for system administrators.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { Badge } from '@components/Badges.jsx';
import { Field } from '@components/FilterBar.jsx';
import { availableDomains, isReshaped, policyLayout, policyNeeds, policySurvives, spaceFactor } from '@utils/storage.js';
import { storageShape } from '@utils/storageShape.js';
import ReprotectBox, { canReprotect } from './ReprotectBox.jsx';
import { allNodes, allPolicies, orElse } from './loaders.js';

/**
 * What the container pages need to know about protection: `null` until it is there, and in a Memory mode or older
 * controller for good.
 */
export function useProtectionChoices() {
  const { client, mode, offeredPolicies = null } = useApp();
  const [choices, setChoices] = useState(null);
  useEffect(() => {
    setChoices(null);
    if (offeredPolicies) {
      if (!mode || mode === 'Memory') return undefined;
      let isCurrent = true;
      offeredPolicies().then(
        (policies) => isCurrent && setChoices(offeredChoices(policies)),
        () => isCurrent && setChoices({ ...offeredChoices([]), hasFailed: true }),
      );
      return () => {
        isCurrent = false;
      };
    }
    if (!client?.protectionPolicies || mode === 'Memory') return undefined;
    let active = true;
    Promise.all([allPolicies(client), allNodes(client), orElse(client.storageHealth())]).then(
      ([policies, nodes, health]) => {
        if (!active) return;
        setChoices({
          policies,
          nodes,
          defaultPolicy: policies.find((policy) => policy.IsDefault) ?? null,
          shape: storageShape(mode, nodes),
          hasMemoryNodes: nodes.some((node) => node.Backend === 'Memory'),
          freeBytes: health?.Capacity?.RawFreeBytes ?? null,
        });
      },
      () => {},
    );
    return () => {
      active = false;
    };
  }, [client, mode, offeredPolicies]);
  return choices;
}

/** What a tenant may choose from. */
export function offeredChoices(policies) {
  return { isOffered: true, hasFailed: false, policies, nodes: [], defaultPolicy: policies.find((policy) => policy.IsDefault) ?? null, shape: null, hasMemoryNodes: false, freeBytes: null };
}

/** Whether the table of containers has a column for the protection. */
export function showsProtection(choices, containers = []) {
  if (!choices) return false;
  if (choices.isOffered) return choices.policies.length > 0 || containers.some((container) => container.ProtectionPolicyId || container.Volatile);
  return choices.shape === 'ScaleOut';
}

/** Whether the container names a policy that its tenant is no longer offered. */
function isWithdrawn(choices, policyId) {
  return Boolean(choices?.isOffered && !choices.hasFailed && policyId) && !choices.policies.some((policy) => policy.Id === policyId);
}

/** Whether there is anything to choose from. */
export function hasProtectionChoice(choices, current = null) {
  if (!choices) return false;
  if (choices.isOffered || choices.shape === 'ScaleOut' || current?.PolicyId || current?.Volatile) return true;
  return choices.policies.some((policy) => !policy.IsDefault && policy.IsSatisfiable);
}

/** The policy that a container uses: the one it names, or the default. */
export function effectivePolicy(choices, policyId) {
  return (policyId ? choices.policies.find((policy) => policy.Id === policyId) : choices.defaultPolicy) ?? null;
}

/** Cell of the containers table. */
export function ProtectionCell({ container, choices }) {
  const { t } = useTranslation();
  const policy = container.ProtectionPolicyId ? choices.policies.find((entry) => entry.Id === container.ProtectionPolicyId) : null;
  return (
    <span className="badge-row">
      {isWithdrawn(choices, container.ProtectionPolicyId) ? (
        <span title={container.ProtectionPolicyId}>{t('warden.protection.withdrawn')}</span>
      ) : container.ProtectionPolicyId ? <span>{policy?.Name ?? container.ProtectionPolicyId}</span> : <span className="muted">{t('containers.policyDefault')}</span>}
      {container.Volatile ? <Badge tone="warning">{t('containers.volatileBadge')}</Badge> : null}
    </span>
  );
}

/** The read-only section. `protection` is the container's own answer, with the counts. */
export function ProtectionDetails({ protection, choices }) {
  const { t } = useTranslation();
  const policy = choices && protection ? effectivePolicy(choices, protection.PolicyId) : null;
  if (!protection) return <p className="muted">{t('common.unknown')}</p>;
  return (
    <dl className="detail-grid">
      <dt>{t('storage.policies.policy')}</dt>
      <dd className="badge-row">
        <span>
          {protection.IsInherited
            ? choices?.isOffered && !policy
              ? t('containers.policyDefault')
              : t('containers.policyDefaultNamed', { name: protection.PolicyName, layout: policy ? policyLayout(t, policy) : '' })
            : isWithdrawn(choices, protection.PolicyId)
              ? t('warden.protection.optionWithdrawn', { name: protection.PolicyName })
              : protection.PolicyName}
        </span>
        {protection.Volatile ? <Badge tone="warning">{t('containers.volatileBadge')}</Badge> : null}
      </dd>
      {policy ? (
        <>
          <dt>{t('storage.policies.protection')}</dt>
          <dd>
            {policyLayout(t, policy)}. {policySurvives(t, policy)}
          </dd>
        </>
      ) : null}
      {protection.OutdatedExtentCount > 0 ? (
        <>
          <dt>{t('cluster.data')}</dt>
          <dd>{t('storage.policies.oldLayout', { count: protection.OutdatedExtentCount })}</dd>
        </>
      ) : null}
    </dl>
  );
}

/** Whether an edit changes the layout of data that is stored, and so may re-protect it. */
export function reprotectOffer(choices, protection, draft) {
  if (!choices || choices.isOffered || !protection || !protection.ExtentCount) return null;
  const before = effectivePolicy(choices, protection.PolicyId);
  const after = effectivePolicy(choices, draft.PolicyId);
  if (!before || !after || (!isReshaped(before, after) && !(protection.OutdatedExtentCount > 0 && !protection.ReprotectJobId))) return null;
  const stored = { count: protection.ExtentCount, bytes: protection.ExtentBytes };
  return { before, after, stored, isPossible: canReprotect(stored, before, after, choices.freeBytes) };
}

/**
 * The fields. `draft` is `{ PolicyId, Volatile, Reprotect }`; `protection` is what the container has now, or null for a
 * new one.
 */
export default function ProtectionFields({ idPrefix, choices, draft, onChange, protection = null, error = null }) {
  const { t } = useTranslation();
  const set = (field, value) => onChange({ ...draft, [field]: value });
  const chosen = effectivePolicy(choices, draft.PolicyId);
  const offer = reprotectOffer(choices, protection, draft);
  const withdrawn = !protection?.IsInherited && isWithdrawn(choices, protection?.PolicyId) ? protection : null;
  if (choices.hasFailed) return <p className="muted">{t('warden.protection.loadFailed')}</p>;
  if (choices.isOffered && !choices.policies.length && !withdrawn) return <p className="muted">{t('warden.protection.onlyDefault')}</p>;
  const named = choices.policies.filter((policy) => !policy.IsDefault || policy.Id === draft.PolicyId || policy.Id === protection?.PolicyId);
  return (
    <>
      <Field
        id={`${idPrefix}-policy-choice`}
        label={t('containers.policy')}
        error={error}
        hint={chosen ? `${policySurvives(t, chosen)} ${t('storage.policies.usesSpace', { factor: Math.round(spaceFactor(chosen) * 100) / 100 })}` : null}
      >
        <select id={`${idPrefix}-policy-choice`} value={draft.PolicyId ?? ''} onChange={(event) => set('PolicyId', event.target.value || null)}>
          <option value="">
            {choices.defaultPolicy
              ? t('containers.policyDefaultNamed', { name: choices.defaultPolicy.Name, layout: policyLayout(t, choices.defaultPolicy) })
              : t('containers.policyDefault')}
          </option>
          {named.map((policy) => (
            <option key={policy.Id} value={policy.Id} disabled={!policy.IsSatisfiable && policy.Id !== draft.PolicyId}>
              {policy.IsSatisfiable
                ? t('containers.policyOption', { name: policy.Name, layout: policyLayout(t, policy) })
                : choices.isOffered
                  ? t('warden.protection.optionUnavailable', { name: policy.Name })
                  : t('containers.policyOptionOff', { name: policy.Name, reason: policyNeeds(t, policy, availableDomains(choices.nodes, policy.FailureDomainLevel)) })}
            </option>
          ))}
          {withdrawn ? <option value={withdrawn.PolicyId}>{t('warden.protection.optionWithdrawn', { name: withdrawn.PolicyName })}</option> : null}
        </select>
      </Field>
      {withdrawn ? <p className="field-hint">{t('warden.protection.withdrawnHint')}</p> : null}
      {choices.isOffered && protection ? <p className="field-hint">{t('warden.protection.newDataOnly')}</p> : null}
      {!choices.isOffered && (choices.hasMemoryNodes || protection?.Volatile || draft.Volatile) ? (
        <div className="form-field">
          <label className="checkbox-row" htmlFor={`${idPrefix}-volatile`}>
            <input id={`${idPrefix}-volatile`} type="checkbox" checked={draft.Volatile} aria-describedby={`${idPrefix}-volatile-hint`} onChange={(event) => set('Volatile', event.target.checked)} />
            <span>{t('containers.volatile')}</span>
          </label>
          <p className="field-hint" id={`${idPrefix}-volatile-hint`}>
            {t('containers.volatileHint')}
          </p>
        </div>
      ) : null}
      {offer ? (
        <ReprotectBox
          id={`${idPrefix}-reprotect`}
          checked={draft.Reprotect}
          onChange={(value) => set('Reprotect', value)}
          stored={offer.stored}
          before={offer.before}
          after={offer.after}
          freeBytes={choices.freeBytes}
        />
      ) : null}
    </>
  );
}
