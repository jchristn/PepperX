/**
 * Settings, Analytics section (M25.8, M25-11): recording on or off, flush and sample intervals,
 * retention per tier, the Memory-mode store limit, slow-request capture, key and client capture, and a
 * reset that clears every tier. Every field applies live. Saved through the flat `Analytics*` fields on
 * `UpdateSettingsRequest`; read from the `Analytics` block (`AnalyticsSettingsView`).
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { useSettingsScope } from '@context/SettingsScope.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { changedOnly, withSavedWhere } from '@utils/clusterSettings.js';
import { Card } from './PageHeader.jsx';
import ConfirmModal from './ConfirmModal.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import { ScopeBadge, ScopeNote, ScopeOutcome, ScopedField, useLockProps, useSaveLabel } from './SettingsScope.jsx';

const MIB = 1_048_576;

/** Numeric fields with their ranges (M25.8). `MemoryMaxMiB` is edited in MiB and sent as bytes. */
export const ANALYTICS_FIELDS = [
  { name: 'FlushIntervalSeconds', min: 5, max: 60 },
  { name: 'SampleIntervalSeconds', min: 10, max: 3600 },
  { name: 'MinuteRetentionHours', min: 1, max: 168 },
  { name: 'QuarterHourRetentionDays', min: 1, max: 90 },
  { name: 'HourRetentionDays', min: 1, max: 400 },
  { name: 'SixHourRetentionDays', min: 1, max: 3650 },
  { name: 'MemoryMaxMiB', min: 1, max: 4096, memoryOnly: true },
  { name: 'SlowRequestThresholdMs', min: 1, max: 600000 },
  { name: 'SlowRequestMaxPerMinute', min: 0, max: 10000 },
  { name: 'SlowRequestRetentionDays', min: 1, max: 90 },
  { name: 'KeySampleRate', min: 1, max: 1000000 },
  { name: 'TopKeysPerContainer', min: 8, max: 1024 },
];

const FLAGS = ['Enabled', 'CaptureKeys', 'CaptureClients'];

export function toAnalyticsDraft(settings) {
  const draft = {};
  for (const field of ANALYTICS_FIELDS) {
    if (field.name === 'MemoryMaxMiB') draft.MemoryMaxMiB = settings?.MemoryMaxBytes ? String(Math.round(settings.MemoryMaxBytes / MIB)) : '64';
    else draft[field.name] = settings?.[field.name] === undefined || settings?.[field.name] === null ? '' : String(settings[field.name]);
  }
  for (const flag of FLAGS) draft[flag] = Boolean(settings?.[flag]);
  return draft;
}

/** Errors by field name: whole numbers inside each range. Memory-only fields are skipped in Durable. */
export function validateAnalyticsDraft(draft, mode = 'Durable') {
  const errors = {};
  for (const field of ANALYTICS_FIELDS) {
    if (field.memoryOnly && mode !== 'Memory') continue;
    const text = String(draft[field.name] ?? '').trim();
    if (!/^\d+$/.test(text) || Number(text) < field.min || Number(text) > field.max) {
      errors[field.name] = { min: field.min, max: field.max };
    }
  }
  return errors;
}

/** The values to send, as `AnalyticsSettingsView` names them (the client prefixes `Analytics`). */
export function analyticsUpdate(draft, mode = 'Durable') {
  const update = {};
  for (const flag of FLAGS) update[flag] = Boolean(draft[flag]);
  for (const field of ANALYTICS_FIELDS) {
    if (field.memoryOnly) {
      if (mode === 'Memory') update.MemoryMaxBytes = Number(draft.MemoryMaxMiB) * MIB;
      continue;
    }
    update[field.name] = Number(draft[field.name]);
  }
  return update;
}

export default function AnalyticsSettings() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { client, mode, notify } = useApp();
  const scope = useSettingsScope();
  const lockProps = useLockProps();
  const [settings, setSettings] = useState(undefined);
  const [edited, setDraft] = useState(toAnalyticsDraft(null));
  const [saving, setSaving] = useState(false);
  const [resetOpen, setResetOpen] = useState(false);
  const [submitted, setSubmitted] = useState(false);

  useEffect(() => {
    if (!client) return;
    let alive = true;
    client
      .analyticsSettings()
      .then((loaded) => {
        if (!alive) return;
        setSettings(loaded);
        setDraft(toAnalyticsDraft(loaded));
      })
      .catch(() => alive && setSettings(null));
    return () => {
      alive = false;
    };
  }, [client]);

  const saveLabel = useSaveLabel(saving);
  const saved = toAnalyticsDraft(settings);
  const draft = withSavedWhere((name) => scope.lockOf(`Analytics${name}`), edited, saved);
  const update = changedOnly(analyticsUpdate(saved, mode), analyticsUpdate(draft, mode));
  const changed = Object.keys(update).length > 0;
  const errors = validateAnalyticsDraft(draft, mode);
  const invalid = Object.keys(errors).length > 0;
  const set = (name, value) => setDraft((current) => ({ ...current, [name]: value }));

  const save = async () => {
    setSubmitted(true);
    if (invalid || !changed) return;
    setSaving(true);
    try {
      const names = Object.fromEntries(Object.entries(update).map(([name, value]) => [`Analytics${name}`, value]));
      const result = await scope.save('analytics', names, {
        saved: t('analytics.settings.saved'),
        send: (...options) => client.updateAnalyticsSettings(update, ...options),
      });
      if (result?.Analytics) {
        setSettings(result.Analytics);
        setDraft(toAnalyticsDraft(result.Analytics));
      }
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setSaving(false);
    }
  };

  const reset = async () => {
    try {
      const result = await client.resetAnalytics({ confirm: true });
      setResetOpen(false);
      notify(t('analytics.settings.resetDone', { count: result?.DeletedRows ?? 0, formatted: formatters.number(result?.DeletedRows ?? 0) }), 'success');
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const errorText = (name) => (submitted && errors[name] ? t('analytics.settings.range', { min: formatters.number(errors[name].min), max: formatters.number(errors[name].max) }) : null);

  return (
    <section id="analytics-settings">
      <Card
        title={t('analytics.settings.title')}
        help={t('analytics.settings.hint')}
        actions={
          settings ? (
            <div className="row">
              <button type="button" className="button-danger" onClick={() => setResetOpen(true)}>
                {t('analytics.settings.reset')}
              </button>
              <KeepFocusButton className="button-primary" onClick={save} disabled={saving || !changed || !scope.isReady}>
                {saveLabel}
              </KeepFocusButton>
            </div>
          ) : null
        }
      >
        {settings === undefined ? (
          <p className="muted card-padded">{t('common.loading')}</p>
        ) : settings === null ? (
          <p className="muted card-padded">{t('analytics.settings.unavailable')}</p>
        ) : (
          <div className="settings-form">
            {FLAGS.map((flag) => (
              <div key={flag}>
                <label className="checkbox-row" htmlFor={`analytics-${flag}`}>
                  <input id={`analytics-${flag}`} type="checkbox" checked={draft[flag]} onChange={(event) => set(flag, event.target.checked)} {...lockProps(`Analytics${flag}`)} />
                  <span>{t(`analytics.settings.field.${flag}`)}</span>
                  <ScopeBadge name={`Analytics${flag}`} />
                  <span className="field-hint">{t(`analytics.settings.fieldHint.${flag}`)}</span>
                </label>
                <ScopeNote name={`Analytics${flag}`} />
              </div>
            ))}
            {ANALYTICS_FIELDS.filter((field) => !field.memoryOnly || mode === 'Memory').map((field) => (
              <ScopedField
                key={field.name}
                name={`Analytics${field.name}`}
                id={`analytics-${field.name}`}
                label={t(`analytics.settings.field.${field.name}`)}
                hint={t(`analytics.settings.fieldHint.${field.name}`)}
                error={errorText(field.name)}
              >
                <input
                  id={`analytics-${field.name}`}
                  type="text"
                  inputMode="numeric"
                  value={draft[field.name]}
                  aria-invalid={Boolean(errorText(field.name))}
                  onChange={(event) => set(field.name, event.target.value.replace(/[^\d]/g, ''))}
                  {...lockProps(`Analytics${field.name}`)}
                />
              </ScopedField>
            ))}
          </div>
        )}
        <ScopeOutcome section="analytics" />
      </Card>

      <ConfirmModal
        open={resetOpen}
        danger
        title={t('analytics.settings.reset')}
        message={t('analytics.settings.resetConfirm')}
        requireText="reset"
        requireTextLabel={t('analytics.settings.typeReset')}
        confirmLabel={t('analytics.settings.reset')}
        onConfirm={reset}
        onCancel={() => setResetOpen(false)}
      />
    </section>
  );
}
