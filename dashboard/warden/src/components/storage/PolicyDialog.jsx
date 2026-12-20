/**
 * Create or edit a protection policy. A summary under the fields says what the policy survives, what it costs, and
 * whether the cluster can meet it now; the server checks again on save. Keeping less protection asks a second time.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import Collapsible from '@components/Collapsible.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { Field } from '@components/FilterBar.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import {
  LEVELS,
  availableDomains,
  domainsNeeded,
  draftPolicy,
  errorText,
  isReshaped,
  isWeaker,
  policyDraft,
  policyNeeds,
  policyRequest,
  policySurvives,
  spaceFactor,
  validatePolicyDraft,
} from '@utils/storage.js';
import ReprotectBox, { canReprotect } from './ReprotectBox.jsx';
import { DialogBanner } from './StorageActionDialog.jsx';

const SUMMARY_DELAY_MS = 500;
const range = (from, to) => Array.from({ length: to - from + 1 }, (_, index) => from + index);

/** What a policy means, announced once the person stops changing it. */
export function PolicySummary({ policy, available, children = null }) {
  const { t } = useTranslation();
  const canBeMet = domainsNeeded(policy) <= available;
  const lines = [
    policySurvives(t, policy),
    t('storage.policies.usesSpace', { count: Math.round(spaceFactor(policy) * 100) / 100 }),
    policyNeeds(t, policy, available),
    policy.Scheme === 'ErasureCoding' && policy.ParityShards === 1 ? t('storage.policies.oneParity') : null,
    canBeMet ? null : t('storage.policies.notSavable'),
  ].filter(Boolean);
  const text = lines.join(' ');
  const [spoken, setSpoken] = useState(text);
  useEffect(() => {
    const timer = window.setTimeout(() => setSpoken(text), SUMMARY_DELAY_MS);
    return () => window.clearTimeout(timer);
  }, [text]);
  return (
    <div className={`policy-summary${canBeMet ? '' : ' is-warning'}`}>
      {lines.map((line) => (
        <p key={line}>{line}</p>
      ))}
      {children}
      <span className="visually-hidden" aria-live="polite">
        {spoken}
      </span>
    </div>
  );
}

/**
 * @param {object} props
 * @param {object|null} props.policy The policy to edit, or null for a new one.
 * @param {object[]} props.nodes All storage nodes, for what the cluster can meet.
 * @param {number|null} props.freeBytes
 */
export default function PolicyDialog({ open, policy, nodes, freeBytes, onClose, onSaved }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const [draft, setDraft] = useState(() => policyDraft());
  const [errors, setErrors] = useState({});
  const [reprotect, setReprotect] = useState(true);
  const [refusal, setRefusal] = useState(null);
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!open) return;
    setDraft(policyDraft(policy));
    setErrors({});
    setReprotect(true);
    setRefusal(null);
    setConfirming(false);
  }, [open, policy]);

  if (!open) return null;

  const set = (field, value) => {
    setDraft((previous) => ({ ...previous, [field]: value }));
    setErrors({});
    setRefusal(null);
  };
  const next = draftPolicy(draft);
  const isCoded = next.Scheme === 'ErasureCoding';
  const available = availableDomains(nodes, next.FailureDomainLevel);
  const canBeMet = domainsNeeded(next) <= available;
  const stored = { count: policy?.ExtentCount ?? 0, bytes: policy?.ExtentBytes ?? 0 };
  const reshaped = Boolean(policy) && isReshaped(policy, next);
  // Data that kept its old layout after an earlier change can catch up here without another change.
  const isOutdated = Boolean(policy) && policy.OutdatedExtentCount > 0 && !policy.ReprotectJobId;
  const offersReprotect = stored.count > 0 && (reshaped || isOutdated);
  const willReprotect = offersReprotect && reprotect && canReprotect(stored, policy, next, freeBytes);
  const isWeakening = Boolean(policy) && isWeaker(policy, next);
  const fields = policyRequest(policy, next);
  const hasChanges = Object.keys(fields).length > 0 || (isOutdated && willReprotect);

  const save = async () => {
    setBusy(true);
    setRefusal(null);
    try {
      if (policy) await client.updateProtectionPolicy(policy.Id, willReprotect ? { ...fields, Reprotect: true } : fields);
      else await client.createProtectionPolicy(fields);
    } catch (caught) {
      setConfirming(false);
      // The name is the only thing that can clash.
      if (caught.errorType === 'Conflict') setErrors({ Name: ['storage.policies.nameTaken'] });
      else setRefusal(caught);
      return;
    } finally {
      setBusy(false);
    }
    notify(t(`storage.policies.${policy ? (willReprotect ? 'savedReprotecting' : 'saved') : 'created'}`, { name: next.Name }), 'success');
    onClose();
    await onSaved();
  };

  const submit = () => {
    const found = validatePolicyDraft(draft);
    setErrors(found);
    if (Object.keys(found).length > 0) return;
    if (isWeakening && stored.count > 0) setConfirming(true);
    else void save();
  };

  const errorOf = (field) => (errors[field] ? t(...errors[field]) : null);
  const select = (field, label, options) => (
    <Field id={`policy-${field}`} label={label}>
      <select id={`policy-${field}`} value={draft[field]} onChange={(event) => set(field, Number(event.target.value))}>
        {options.map((option) => (
          <option key={option} value={option}>
            {option}
          </option>
        ))}
      </select>
    </Field>
  );
  const hasAdvancedError = Boolean(errors.MinWriteShards || errors.SmallMiB || errors.ChunkMiB);

  return (
    <>
      <Modal
        open
        onClose={onClose}
        title={policy ? t('storage.policies.editTitle', { name: policy.Name }) : t('storage.policies.createTitle')}
        footer={
          <>
            <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
              {t('common.cancel')}
            </button>
            <KeepFocusButton className="button-primary" onClick={submit} disabled={busy || (!canBeMet && (!policy || reshaped)) || (Boolean(policy) && !hasChanges)} aria-describedby={refusal ? 'policy-refusal' : undefined}>
              {busy ? t('common.loading') : policy ? t('common.save') : t('common.create')}
            </KeepFocusButton>
          </>
        }
      >
        {refusal ? <DialogBanner id="policy-refusal">{errorText(t, refusal)}</DialogBanner> : null}
        <Field id="policy-name" label={t('common.name')} hint={t('storage.policies.nameHelp')} error={errorOf('Name')}>
          <input id="policy-name" type="text" maxLength={64} value={draft.Name} spellCheck={false} onChange={(event) => set('Name', event.target.value)} />
        </Field>

        <fieldset className="form-field plain-fieldset">
          <legend>{t('storage.policies.protection')}</legend>
          <div className="segmented is-radio">
            {['Replication', 'ErasureCoding'].map((scheme) => (
              <label key={scheme} className={draft.Scheme === scheme ? 'is-active' : undefined}>
                <input type="radio" name="policy-scheme" value={scheme} checked={draft.Scheme === scheme} onChange={() => setDraft((previous) => ({ ...previous, Scheme: scheme, MinWriteShards: '' }))} />
                {t(`storage.policies.scheme.${scheme}`)}
              </label>
            ))}
          </div>
          <p className="field-hint">{t(`storage.policies.schemeHint.${draft.Scheme}`)}</p>
          <div className="form-columns">
            {isCoded ? (
              <>
                {select('DataShards', t('storage.policies.dataShards'), range(2, 16))}
                {select('ParityShards', t('storage.policies.parityShards'), range(1, 4))}
              </>
            ) : (
              select('Copies', t('storage.policies.copies'), range(1, 8))
            )}
          </div>
        </fieldset>

        <Field id="policy-level" label={t('storage.policies.level')} hint={t('storage.policies.levelHint')}>
          <select id="policy-level" value={draft.FailureDomainLevel} onChange={(event) => set('FailureDomainLevel', event.target.value)}>
            {LEVELS.map((level) => (
              <option key={level} value={level}>
                {t(`storage.policies.levelName.${level}`)}
              </option>
            ))}
          </select>
        </Field>

        <PolicySummary policy={next} available={available} />

        <Collapsible key={hasAdvancedError ? 'open' : 'closed'} title={t('storage.policies.advanced')} defaultOpen={hasAdvancedError}>
          <Field id="policy-min-write" label={t('storage.policies.minWrite')} hint={t('storage.policies.minWriteHint')} error={errorOf('MinWriteShards')}>
            <input id="policy-min-write" type="number" value={draft.MinWriteShards} placeholder={String(draftPolicy({ ...draft, MinWriteShards: '' }).MinWriteShards)} onChange={(event) => set('MinWriteShards', event.target.value)} />
          </Field>
          {isCoded ? (
            <Field id="policy-small" label={`${t('storage.policies.smallObjects')} (MiB)`} hint={t('storage.policies.smallObjectsHint')} error={errorOf('SmallMiB')}>
              <input id="policy-small" type="number" step="any" min="0" max="1024" value={draft.SmallMiB} onChange={(event) => set('SmallMiB', event.target.value)} />
            </Field>
          ) : null}
          <Field id="policy-chunk" label={`${t('storage.policies.chunk')} (MiB)`} hint={t('storage.policies.chunkHint')} error={errorOf('ChunkMiB')}>
            <input id="policy-chunk" type="number" step="any" min="0.0625" max="16" value={draft.ChunkMiB} onChange={(event) => set('ChunkMiB', event.target.value)} />
          </Field>
        </Collapsible>

        {offersReprotect ? (
          <ReprotectBox id="policy-reprotect" checked={reprotect} onChange={setReprotect} stored={stored} before={policy} after={next} freeBytes={freeBytes} />
        ) : null}
      </Modal>
      <ConfirmModal
        open={confirming}
        danger
        title={t('storage.policies.lessTitle')}
        message={t('storage.policies.lessMessage')}
        detail={willReprotect ? t('storage.policies.lessDetail') : t('storage.policies.reprotectOff')}
        confirmLabel={t('storage.policies.lessConfirm')}
        onConfirm={save}
        onCancel={() => setConfirming(false)}
      />
    </>
  );
}
