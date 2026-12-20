/**
 * Settings, Lua scripts section: whether scripts run, on which protocols, and their limits. Each field says whether it applies at
 * once or at the next start. The directory of function libraries is shown only, because the settings API does not change it.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { SCRIPTING_FIELDS, scriptingUpdate, toScriptingDraft, validateScriptingDraft } from '@utils/scripts.js';
import { Card } from './PageHeader.jsx';
import { Field } from './FilterBar.jsx';
import { Badge } from './Badges.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';

function LiveBadge({ live }) {
  const { t } = useTranslation();
  return <Badge tone={live ? 'success' : 'warning'}>{live ? t('settings.appliesLive') : t('settings.needsRestart')}</Badge>;
}

export default function ScriptingSettings({ settings, onSaved }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();

  const [draft, setDraft] = useState(() => toScriptingDraft(settings));
  const [errors, setErrors] = useState({});
  const [saving, setSaving] = useState(false);
  const [report, setReport] = useState(null);

  useEffect(() => {
    setDraft(toScriptingDraft(settings));
    setErrors({});
  }, [settings]);

  // A node without the Scripting block (an older build) shows nothing rather than an empty form.
  if (!settings?.Scripting || !draft) return null;

  const set = (name, value) => {
    setDraft((previous) => ({ ...previous, [name]: value }));
    setErrors((previous) => ({ ...previous, [name]: undefined }));
  };

  const update = scriptingUpdate(settings, draft);
  const changed = Object.keys(update).length > 0;

  const save = async () => {
    const found = validateScriptingDraft(draft);
    setErrors(found);
    if (Object.keys(found).length > 0 || !changed) return;
    setSaving(true);
    try {
      const result = await client.updateServerSettings(update);
      setReport({ live: result?.AppliedLive ?? [], restart: result?.RestartRequired ?? [] });
      notify(t('settings.scriptingSaved'), 'success');
      onSaved?.(result);
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setSaving(false);
    }
  };

  return (
    <Card
      title={t('settings.scriptingSection')}
      help={t('settings.scriptingSectionHint')}
      actions={
        <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={saving || !changed}>
          {saving ? t('common.loading') : t('common.save')}
        </KeepFocusButton>
      }
    >
      <dl className="detail-grid card-padded">
        <dt>{t('settings.scriptingDirectory')}</dt>
        <dd className="mono break-all">{settings.Scripting.FunctionDirectory || <span className="muted">{t('common.none')}</span>}</dd>
      </dl>

      <div className="settings-form">
        {SCRIPTING_FIELDS.map((field) => {
          const id = `scripting-${field.name}`;
          return (
            <Field
              key={field.name}
              id={field.kind === 'bool' ? `${id}-field` : id}
              label={
                <>
                  {t(`settings.scriptingField.${field.name}`)} <LiveBadge live={field.live} />
                </>
              }
              hint={t(`settings.scriptingHint.${field.name}`)}
              error={errors[field.name] ? t(errors[field.name].code, errors[field.name].params) : null}
            >
              {field.kind === 'bool' ? (
                <label className="checkbox-row" htmlFor={id}>
                  <input
                    id={id}
                    type="checkbox"
                    aria-label={t(`settings.scriptingField.${field.name}`)}
                    checked={draft[field.name]}
                    onChange={(event) => set(field.name, event.target.checked)}
                  />
                  <span>{t('common.yes')}</span>
                </label>
              ) : (
                <input
                  id={id}
                  type="number"
                  min={field.min}
                  max={field.max}
                  step="1"
                  value={draft[field.name]}
                  onChange={(event) => set(field.name, event.target.value)}
                />
              )}
            </Field>
          );
        })}
      </div>

      {(draft.AllowOnCommandInterface && !settings.Scripting.AllowOnCommandInterface) || (draft.AllowOnMcp && !settings.Scripting.AllowOnMcp) ? (
        <p className="banner banner-warning" role="alert">
          {t('settings.scriptingAllowWarning')}
        </p>
      ) : null}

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
        </div>
      ) : null}
    </Card>
  );
}
