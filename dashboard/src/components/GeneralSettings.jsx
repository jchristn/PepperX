/**
 * Settings, the form of common operational settings: log level, delete coordination, checksums, and request history,
 * with the restart that some of them need.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { useSettingsScope } from '@context/SettingsScope.jsx';
import { changedOnly, withSavedWhere } from '@utils/clusterSettings.js';
import KeepFocusButton from './KeepFocusButton.jsx';
import { Card } from './PageHeader.jsx';
import { ScopeOutcome, ScopedField, useLockProps, useSaveLabel } from './SettingsScope.jsx';

const LOG_LEVELS = ['Debug', 'Info', 'Warn', 'Error', 'Alert', 'Critical', 'Emergency'];
const DELETE_MODES = ['Cluster', 'Local'];
const NUMBERS = ['RequestHistoryRetentionDays', 'RequestHistoryMaxRequestBodyBytes', 'RequestHistoryMaxResponseBodyBytes'];

/** The editable fields, pulled out of a settings response into form state. */
function toDraft(settings) {
  return {
    LogMinimumSeverity: settings?.LogMinimumSeverity || 'Info',
    VerifyChecksumOnRead: Boolean(settings?.VerifyChecksumOnRead),
    DeleteCoordinationMode: settings?.DeleteCoordinationMode || 'Cluster',
    RequestHistoryEnabled: Boolean(settings?.RequestHistoryEnabled),
    RequestHistoryRetentionDays: settings?.RequestHistoryRetentionDays ?? 0,
    RequestHistoryMaxRequestBodyBytes: settings?.RequestHistoryMaxRequestBodyBytes ?? 0,
    RequestHistoryMaxResponseBodyBytes: settings?.RequestHistoryMaxResponseBodyBytes ?? 0,
  };
}

/** An emptied number keeps its saved value: it would be sent as 0, which means something else. */
const toUpdate = (draft, saved) => ({ ...draft, ...Object.fromEntries(NUMBERS.map((name) => [name, draft[name] === '' ? saved[name] : Number(draft[name])])) });

export default function GeneralSettings({ settings, onSaved, onRestart }) {
  const { t } = useTranslation();
  const { notify } = useApp();
  const scope = useSettingsScope();
  const lockProps = useLockProps();
  const [edited, setDraft] = useState(() => toDraft(settings));
  const [saving, setSaving] = useState(false);
  const saveLabel = useSaveLabel(saving);

  useEffect(() => setDraft(toDraft(settings)), [settings]);

  const saved = toDraft(settings);
  const draft = withSavedWhere(scope.lockOf, edited, saved);
  // Only what was edited, because what is sent for all controllers is then set for all.
  const update = changedOnly(saved, toUpdate(draft, saved));
  const changed = Boolean(settings) && Object.keys(update).length > 0;
  const set = (name, value) => setDraft((previous) => ({ ...previous, [name]: value }));

  const save = async () => {
    setSaving(true);
    try {
      onSaved?.(await scope.save('general', update, { saved: t('settings.saved') }));
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setSaving(false);
    }
  };

  return (
    <Card
      title={t('settings.editable')}
      help={t('settings.rebootNote')}
      actions={
        <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={saving || !changed || !scope.isReady}>
          {saveLabel}
        </KeepFocusButton>
      }
    >
      <div className="settings-form">
        <ScopedField name="LogMinimumSeverity" id="set-log" label={t('settings.logSeverity')}>
          <select
            id="set-log"
            value={draft.LogMinimumSeverity}
            onChange={(event) => set('LogMinimumSeverity', event.target.value)}
            {...lockProps('LogMinimumSeverity')}
          >
            {LOG_LEVELS.map((level) => (
              <option key={level} value={level}>
                {level}
              </option>
            ))}
          </select>
        </ScopedField>

        <ScopedField name="DeleteCoordinationMode" id="set-delete" label={t('settings.deleteMode')}>
          <select
            id="set-delete"
            value={draft.DeleteCoordinationMode}
            onChange={(event) => set('DeleteCoordinationMode', event.target.value)}
            {...lockProps('DeleteCoordinationMode')}
          >
            {DELETE_MODES.map((choice) => (
              <option key={choice} value={choice}>
                {choice}
              </option>
            ))}
          </select>
        </ScopedField>

        <ScopedField name="VerifyChecksumOnRead" id="set-verify" label={t('settings.verifyChecksum')}>
          <label className="checkbox-row" htmlFor="set-verify-input">
            <input
              id="set-verify-input"
              type="checkbox"
              aria-label={t('settings.verifyChecksum')}
              checked={draft.VerifyChecksumOnRead}
              onChange={(event) => set('VerifyChecksumOnRead', event.target.checked)}
              {...lockProps('VerifyChecksumOnRead')}
            />
            <span>{t('common.yes')}</span>
          </label>
        </ScopedField>

        <ScopedField name="RequestHistoryEnabled" id="set-history" label={t('settings.requestHistoryEnabled')}>
          <label className="checkbox-row" htmlFor="set-history-input">
            <input
              id="set-history-input"
              type="checkbox"
              aria-label={t('settings.requestHistoryEnabled')}
              checked={draft.RequestHistoryEnabled}
              onChange={(event) => set('RequestHistoryEnabled', event.target.checked)}
              {...lockProps('RequestHistoryEnabled')}
            />
            <span>{t('common.yes')}</span>
          </label>
        </ScopedField>

        <ScopedField name="RequestHistoryRetentionDays" id="set-retention" label={t('settings.retentionDays')}>
          <input
            id="set-retention"
            type="number"
            min="0"
            value={draft.RequestHistoryRetentionDays}
            onChange={(event) => set('RequestHistoryRetentionDays', event.target.value)}
            {...lockProps('RequestHistoryRetentionDays')}
          />
        </ScopedField>

        <ScopedField name="RequestHistoryMaxRequestBodyBytes" id="set-reqbody" label={t('settings.maxRequestBody')}>
          <input
            id="set-reqbody"
            type="number"
            min="0"
            value={draft.RequestHistoryMaxRequestBodyBytes}
            onChange={(event) => set('RequestHistoryMaxRequestBodyBytes', event.target.value)}
            {...lockProps('RequestHistoryMaxRequestBodyBytes')}
          />
        </ScopedField>

        <ScopedField name="RequestHistoryMaxResponseBodyBytes" id="set-respbody" label={t('settings.maxResponseBody')}>
          <input
            id="set-respbody"
            type="number"
            min="0"
            value={draft.RequestHistoryMaxResponseBodyBytes}
            onChange={(event) => set('RequestHistoryMaxResponseBodyBytes', event.target.value)}
            {...lockProps('RequestHistoryMaxResponseBodyBytes')}
          />
        </ScopedField>
      </div>

      <ScopeOutcome section="general" />
      <div className="settings-restart">
        <div>
          <strong>{t('settings.restart')}</strong>
          <p className="field-hint">{t('settings.restartHint')}</p>
        </div>
        <button type="button" className="button-danger" onClick={onRestart} disabled={!settings}>
          {t('settings.restart')}
        </button>
      </div>
    </Card>
  );
}
