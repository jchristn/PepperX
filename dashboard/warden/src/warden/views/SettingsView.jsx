/**
 * Warden settings (W16.5, W15.2). The form is generated from whatever the server returns, one section per top-level
 * object, so it follows the settings model without a hand-kept field list. Secrets arrive as `[redacted]`, show as
 * masked, and are only sent when replaced. Fields set by an environment variable (`overriddenFields`) are read-only.
 * Saving sends only what changed; the answer says which paths applied live and which need a restart.
 */

import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { LoadingState } from '@components/EmptyState.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import { useApp } from '@context/AppContext.jsx';
import { REDACTED } from '../api/wardenApi.js';
import { useAuth } from '../auth/AuthContext.jsx';
import { FailureState, UnavailableState } from '../components/UnavailableState.jsx';

const SKIP = new Set(['overriddenFields']);

/** Flatten an object to `[path, value]` leaves; arrays are leaves (edited as JSON). */
export function flattenSettings(value, prefix = '') {
  const leaves = [];
  for (const [key, child] of Object.entries(value || {})) {
    if (!prefix && SKIP.has(key)) continue;
    const path = prefix ? `${prefix}.${key}` : key;
    if (child && typeof child === 'object' && !Array.isArray(child)) leaves.push(...flattenSettings(child, path));
    else leaves.push([path, child]);
  }
  return leaves;
}

/** Build the nested body holding only the changed paths. A secret still reading `[redacted]` is never sent. */
export function changedBody(original, draft) {
  const body = {};
  for (const [path, value] of Object.entries(draft)) {
    if (value === REDACTED) continue;
    if (JSON.stringify(value) === JSON.stringify(original[path])) continue;
    const keys = path.split('.');
    let node = body;
    keys.slice(0, -1).forEach((key) => {
      node[key] = node[key] || {};
      node = node[key];
    });
    node[keys[keys.length - 1]] = value;
  }
  return body;
}

function SettingInput({ path, value, original, overridden, onChange }) {
  const { t } = useTranslation();
  const id = `setting-${path}`;
  const secret = original === REDACTED;
  if (typeof original === 'boolean') {
    return (
      <label className="checkbox-row" htmlFor={id}>
        <input id={id} type="checkbox" checked={Boolean(value)} disabled={overridden} onChange={(event) => onChange(event.target.checked)} />
        <span className="mono">{path}</span>
      </label>
    );
  }
  const asJson = Array.isArray(original) || original === null;
  return (
    <div className="form-field">
      <label htmlFor={id} className="mono">
        {path}
        {secret ? <Badge tone="neutral">{t('warden.settings.secret')}</Badge> : null}
        {overridden ? <Badge tone="warning">{t('warden.settings.overridden')}</Badge> : null}
      </label>
      <input
        id={id}
        className="mono"
        type={secret ? 'password' : typeof original === 'number' ? 'number' : 'text'}
        value={asJson ? JSON.stringify(value ?? null) : secret && value === REDACTED ? '' : value ?? ''}
        placeholder={secret ? t('warden.settings.secretPlaceholder') : undefined}
        disabled={overridden}
        autoComplete="off"
        onChange={(event) => {
          const raw = event.target.value;
          if (secret) onChange(raw === '' ? REDACTED : raw);
          else if (typeof original === 'number') onChange(raw === '' ? '' : Number(raw));
          else if (asJson) {
            try {
              onChange(JSON.parse(raw));
            } catch {
              onChange(raw);
            }
          } else onChange(raw);
        }}
      />
    </div>
  );
}

export default function SettingsView() {
  const { t } = useTranslation();
  const { notify } = useApp();
  const { api, checkHealth } = useAuth();
  const [settings, setSettings] = useState(null);
  const [draft, setDraft] = useState({});
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  const [outcome, setOutcome] = useState(null);
  const [restartOpen, setRestartOpen] = useState(false);

  const load = useCallback(async () => {
    setError(null);
    try {
      const next = await api.settings();
      setSettings(next);
      setDraft(Object.fromEntries(flattenSettings(next)));
    } catch (caught) {
      setError(caught);
    }
  }, [api]);

  useEffect(() => {
    void load();
  }, [load]);

  const original = useMemo(() => Object.fromEntries(flattenSettings(settings)), [settings]);
  // The server names overridden fields in PascalCase (`Bootstrap.AdministratorEmail`); the JSON paths are camelCase.
  const overridden = useMemo(() => new Set((settings?.overriddenFields || []).map((field) => String(field).toLowerCase())), [settings]);
  const sections = useMemo(() => {
    const grouped = new Map();
    for (const path of Object.keys(original)) {
      const section = path.includes('.') ? path.split('.')[0] : 'general';
      if (!grouped.has(section)) grouped.set(section, []);
      grouped.get(section).push(path);
    }
    return [...grouped.entries()];
  }, [original]);
  const changes = changedBody(original, draft);
  const dirty = Object.keys(changes).length > 0;

  const save = async () => {
    setSaving(true);
    setOutcome(null);
    try {
      const answer = await api.updateSettings(changes);
      setOutcome(answer);
      notify(t('warden.toasts.saved'), 'success');
      await load();
    } catch (caught) {
      // 400 InvalidSettings: `details` is the list of `{ field, message }`; nothing was changed.
      const fieldErrors = Array.isArray(caught?.details) ? caught.details : caught?.details?.errors;
      setOutcome({ errors: fieldErrors?.length ? fieldErrors : [{ field: '', message: caught?.message }] });
    } finally {
      setSaving(false);
    }
  };

  const restart = async () => {
    setRestartOpen(false);
    try {
      await api.restart();
      notify(t('warden.settings.restarting'), 'info');
      window.setTimeout(() => void checkHealth(), 3000);
    } catch (caught) {
      notify(caught?.message || t('warden.states.failed'), 'danger');
    }
  };

  const actions = (
    <>
      <button type="button" className="button-secondary" onClick={() => setRestartOpen(true)} disabled={Boolean(error)}>
        {t('warden.settings.restart')}
      </button>
      <button type="button" className="button-secondary" onClick={() => setDraft(original)} disabled={!dirty || saving}>
        {t('warden.settings.discard')}
      </button>
      <button type="button" className="button-primary" onClick={() => void save()} disabled={!dirty || saving}>
        {saving ? t('warden.common.saving') : t('warden.common.save')}
      </button>
    </>
  );

  return (
    <div className="page">
      <PageHeader title={t('warden.nav.settings')} subtitle={t('warden.pages.settings.summary')} actions={actions} />
      {error?.isMissingRoute ? <UnavailableState route="GET /v1.0/settings" planItem="W15.2" /> : null}
      {error && !error.isMissingRoute ? <FailureState error={error} onRetry={() => void load()} /> : null}
      {!settings && !error ? <LoadingState /> : null}

      {outcome?.restartRequired?.length ? (
        <div className="banner banner-warning row-between" role="status">
          <span>{t('warden.settings.restartRequired', { fields: outcome.restartRequired.join(', ') })}</span>
          <button type="button" className="button-secondary button-small" onClick={() => setRestartOpen(true)}>
            {t('warden.settings.restart')}
          </button>
        </div>
      ) : null}
      {outcome?.appliedLive?.length ? (
        <div className="banner banner-info" role="status">
          {t('warden.settings.appliedLive', { fields: outcome.appliedLive.join(', ') })}
        </div>
      ) : null}
      {outcome?.warnings?.length ? (
        <div className="banner banner-warning" role="status">
          <ul>
            {outcome.warnings.map((warning) => (
              <li key={warning}>{warning}</li>
            ))}
          </ul>
        </div>
      ) : null}
      {outcome && !outcome.errors && outcome.persisted === false ? (
        <div className="banner banner-warning" role="status">
          {t('warden.settings.notPersisted')}
        </div>
      ) : null}
      {outcome?.errors?.length ? (
        <div className="banner banner-danger" role="alert">
          <ul>
            {outcome.errors.map((item) => (
              <li key={`${item.field}:${item.message}`}>
                {item.field ? <span className="mono">{item.field}: </span> : null}
                {item.message}
              </li>
            ))}
          </ul>
        </div>
      ) : null}

      {settings
        ? sections.map(([section, paths]) => (
            <Card key={section} title={t(`warden.settings.sections.${section}`, { defaultValue: section })}>
              <div className="form-grid">
                {paths.map((path) => (
                  <SettingInput
                    key={path}
                    path={path}
                    value={draft[path]}
                    original={original[path]}
                    overridden={overridden.has(path.toLowerCase())}
                    onChange={(value) => setDraft((previous) => ({ ...previous, [path]: value }))}
                  />
                ))}
              </div>
            </Card>
          ))
        : null}

      <ConfirmModal
        open={restartOpen}
        danger
        title={t('warden.settings.restartTitle')}
        message={t('warden.settings.restartMessage')}
        confirmLabel={t('warden.settings.restart')}
        onCancel={() => setRestartOpen(false)}
        onConfirm={() => void restart()}
      />
    </div>
  );
}
