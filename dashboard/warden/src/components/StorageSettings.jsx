/**
 * Settings, Storage section (M16-08): the mode, the memory settings, the snapshot delay, the
 * structured-value caps, and the RESP data-type settings with the keyspace-notification flags as
 * checkboxes. Each field says whether a change applies at once or at the next start, and a mode change
 * needs the target mode typed, because switching discards or hides every key (D14).
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { useSettingsScope } from '@context/SettingsScope.jsx';
import useFormatters from '@hooks/useFormatters.js';
import {
  EVICTION_POLICIES,
  NOTIFY_FLAGS,
  composeNotifyFlags,
  notifyFlagsEffective,
  parseNotifyFlags,
} from '@utils/valueTypes.js';
import { withSavedWhere } from '@utils/clusterSettings.js';
import { STORAGE_FIELDS, appliesLive, modeConfirmWord, storageUpdate, toStorageDraft, validateStorageDraft } from '@utils/storageSettings.js';
import { Card } from './PageHeader.jsx';
import { Badge } from './Badges.jsx';
import ConfirmModal from './ConfirmModal.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import { ScopeOutcome, ScopedField, useLockProps, useSaveLabel } from './SettingsScope.jsx';

/** Checkboxes for the keyspace-notification flags, composing and parsing the flag string. */
export function NotifyFlagsEditor({ value, onChange, ...control }) {
  const { t } = useTranslation();
  const flags = parseNotifyFlags(value);

  const toggle = (flag) => {
    const next = new Set(flags);
    if (next.has(flag)) next.delete(flag);
    else next.add(flag);
    onChange(composeNotifyFlags(next));
  };

  return (
    <div className="notify-flags">
      <div className="notify-flags-grid">
        {NOTIFY_FLAGS.map((flag) => (
          <label key={flag} className="checkbox-row" htmlFor={`notify-${flag === '$' ? 'string' : flag}`}>
            <input id={`notify-${flag === '$' ? 'string' : flag}`} type="checkbox" checked={flags.has(flag)} onChange={() => toggle(flag)} {...control} />
            <code>{flag}</code>
            <span>{t(`settings.notifyFlag.${flag === '$' ? 'string' : flag}`)}</span>
          </label>
        ))}
      </div>
      <p className="field-hint">
        {t('settings.notifyValue')}: <code>{value || '""'}</code>
        {value && !notifyFlagsEffective(value) ? <span className="text-warning"> {t('settings.notifyIneffective')}</span> : null}
      </p>
    </div>
  );
}

export function LiveBadge({ live }) {
  const { t } = useTranslation();
  return <Badge tone={live ? 'success' : 'warning'}>{live ? t('settings.appliesLive') : t('settings.needsRestart')}</Badge>;
}

export default function StorageSettings({ settings, onSaved }) {
  const { t } = useTranslation();
  const { notify, mode } = useApp();
  const scope = useSettingsScope();
  const lockProps = useLockProps();
  const formatters = useFormatters();

  const [edited, setDraft] = useState(() => toStorageDraft(settings));
  const [errors, setErrors] = useState({});
  const [saving, setSaving] = useState(false);
  const [report, setReport] = useState(null);
  const [confirmMode, setConfirmMode] = useState(false);
  const saveLabel = useSaveLabel(saving);

  useEffect(() => {
    setDraft(toStorageDraft(settings));
    setErrors({});
  }, [settings]);

  if (!settings) return null;

  const set = (name, value) => {
    setDraft((previous) => ({ ...previous, [name]: value }));
    setErrors((previous) => ({ ...previous, [name]: undefined }));
  };

  const draft = withSavedWhere(scope.lockOf, edited, toStorageDraft(settings));
  const update = storageUpdate(settings, draft);
  const changed = Object.keys(update).length > 0;
  const modeChange = update.Mode !== undefined;

  const send = async () => {
    setConfirmMode(false);
    setSaving(true);
    try {
      const result = await scope.save('storage', update, { saved: t('settings.storageSaved') });
      setReport(result?.Cluster ? null : { live: result?.AppliedLive ?? [], restart: result?.RestartRequired ?? [], warnings: result?.Warnings ?? [] });
      onSaved?.(result);
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setSaving(false);
    }
  };

  const save = () => {
    const found = validateStorageDraft(draft);
    setErrors(found);
    if (Object.keys(found).length > 0 || !changed) return;
    if (modeChange) setConfirmMode(true);
    else void send();
  };

  const errorText = (name) => (errors[name] ? t(errors[name].code, errors[name].params) : null);

  const numberField = (field) => (
    <ScopedField
      key={field.name}
      name={field.name}
      id={`storage-${field.name}`}
      label={
        <>
          {t(`settings.storageField.${field.name}`)} <LiveBadge live={appliesLive(field, mode)} />
        </>
      }
      hint={t(`settings.storageHint.${field.name}`)}
      error={errorText(field.name)}
    >
      <input
        id={`storage-${field.name}`}
        type="number"
        min={field.min}
        max={field.max}
        step="1"
        value={draft[field.name]}
        onChange={(event) => set(field.name, event.target.value)}
        {...lockProps(field.name)}
      />
    </ScopedField>
  );

  const byName = Object.fromEntries(STORAGE_FIELDS.map((field) => [field.name, field]));
  const memoryFields = STORAGE_FIELDS.filter((field) => field.mode === 'Memory' && field.kind === 'integer');
  const valueFields = ['StructuredSnapshotDelaySeconds', 'MaxStructuredWriteBytes', 'MaxRenderMembers', 'MaxJsonDocumentBytes', 'VectorExactScanThreshold'];
  const respFields = ['RespMaxTransactionCommands', 'RespMaxSubscriptionsPerConnection', 'RespPubSubOutputBufferBytes', 'RespStreamNodeMaxEntries'];

  return (
    <Card
      title={t('settings.storageSection')}
      help={t('settings.storageSectionHint')}
      actions={
        <KeepFocusButton className="button-primary" onClick={save} disabled={saving || !changed || !scope.isReady}>
          {saveLabel}
        </KeepFocusButton>
      }
    >
      <div className="settings-form">
        <ScopedField
          name="Mode"
          id="storage-mode"
          label={
            <>
              {t('mode.label')} <LiveBadge live={false} />
            </>
          }
          hint={t('settings.modeHint', { mode: t(`mode.${mode === 'Memory' ? 'memory' : 'durable'}`) })}
        >
          <select id="storage-mode" value={draft.Mode} onChange={(event) => set('Mode', event.target.value)} {...lockProps('Mode')}>
            <option value="Durable">{t('mode.durable')}</option>
            <option value="Memory">{t('mode.memory')}</option>
          </select>
        </ScopedField>
        {modeChange ? (
          <p className="banner banner-warning" role="alert">
            {draft.Mode === 'Memory' ? t('settings.toMemoryWarning') : t('settings.toDurableWarning')}
          </p>
        ) : null}

        <h3 className="detail-heading">{t('settings.memorySettings')}</h3>
        {mode !== 'Memory' ? <p className="field-hint">{t('settings.memoryInDurable')}</p> : null}
        <ScopedField
          name="MemoryEvictionPolicy"
          id="storage-MemoryEvictionPolicy"
          label={
            <>
              {t('settings.storageField.MemoryEvictionPolicy')} <LiveBadge live={appliesLive(byName.MemoryEvictionPolicy, mode)} />
            </>
          }
          hint={t('settings.storageHint.MemoryEvictionPolicy')}
          error={errorText('MemoryEvictionPolicy')}
        >
          <select
            id="storage-MemoryEvictionPolicy"
            value={draft.MemoryEvictionPolicy}
            onChange={(event) => set('MemoryEvictionPolicy', event.target.value)}
            {...lockProps('MemoryEvictionPolicy')}
          >
            {EVICTION_POLICIES.map((policy) => (
              <option key={policy} value={policy}>
                {policy}
              </option>
            ))}
          </select>
        </ScopedField>
        {memoryFields.map(numberField)}
        {draft.MemoryMaxMemoryBytes !== '' && Number(draft.MemoryMaxMemoryBytes) > 0 ? (
          <p className="field-hint">{t('settings.memoryLimitIs', { value: formatters.bytes(Number(draft.MemoryMaxMemoryBytes)) })}</p>
        ) : null}

        <h3 className="detail-heading">{t('settings.structuredValues')}</h3>
        {valueFields.map((name) => numberField(byName[name]))}

        <h3 className="detail-heading">{t('settings.respDataTypes')}</h3>
        <ScopedField
          name="RespNotifyKeyspaceEvents"
          id="storage-notify"
          label={
            <>
              {t('settings.storageField.RespNotifyKeyspaceEvents')} <LiveBadge live />
            </>
          }
          hint={t('settings.storageHint.RespNotifyKeyspaceEvents')}
          error={errorText('RespNotifyKeyspaceEvents')}
        >
          <NotifyFlagsEditor value={draft.RespNotifyKeyspaceEvents} onChange={(value) => set('RespNotifyKeyspaceEvents', value)} {...lockProps('RespNotifyKeyspaceEvents')} />
        </ScopedField>
        {respFields.map((name) => numberField(byName[name]))}
      </div>

      <ScopeOutcome section="storage" />
      {report ? (
        <div className="card-padded settings-report" role="status">
          {report.live.length ? (
            <p>
              <LiveBadge live /> {report.live.join(', ')}
            </p>
          ) : null}
          {report.restart.length ? (
            <p>
              <LiveBadge live={false} /> {report.restart.join(', ')}
            </p>
          ) : null}
          {report.warnings.map((warning) => (
            <p key={warning} className="banner banner-warning">
              {warning}
            </p>
          ))}
        </div>
      ) : null}

      <ConfirmModal
        open={confirmMode}
        danger
        title={t('settings.modeChangeTitle')}
        message={draft.Mode === 'Memory' ? t('settings.toMemoryWarning') : t('settings.toDurableWarning')}
        detail={t('settings.modeChangeDetail')}
        requireText={modeConfirmWord(draft.Mode)}
        requireTextLabel={t('settings.typeToConfirm', { word: modeConfirmWord(draft.Mode) })}
        confirmLabel={t('settings.modeChangeConfirm')}
        onConfirm={send}
        onCancel={() => setConfirmMode(false)}
      />
    </Card>
  );
}
