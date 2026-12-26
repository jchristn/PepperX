/**
 * Settings, Files section (design/files/UX.md, "Settings"): how file data is stored, what new files get, and how writes
 * and background work are paced, for every file protocol. Each field says whether it applies at once or at the next
 * start and names its setting; the server checks the values again.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { useSettingsScope } from '@context/SettingsScope.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { withSavedWhere } from '@utils/clusterSettings.js';
import { symbolicMode } from '@utils/files.js';
import { FILES_FIELD, FILES_GROUPS, filesUpdate, filesValue, hasFilesField, toFilesDraft, validateFilesDraft } from '@utils/filesSettings.js';
import { Badge } from './Badges.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import { Card } from './PageHeader.jsx';
import { ScopeOutcome, ScopedField, useLockProps, useSaveLabel } from './SettingsScope.jsx';

function LiveBadge({ live }) {
  const { t } = useTranslation();
  return <Badge tone={live ? 'success' : 'warning'}>{live ? t('settings.appliesLive') : t('settings.needsRestart')}</Badge>;
}

export default function FilesSettings({ settings, onSaved }) {
  const { t } = useTranslation();
  const { notify } = useApp();
  const formatters = useFormatters();
  const scope = useSettingsScope();
  const lockProps = useLockProps();

  const [edited, setDraft] = useState(() => toFilesDraft(settings));
  const [errors, setErrors] = useState({});
  const [saving, setSaving] = useState(false);
  const [report, setReport] = useState(null);
  const saveLabel = useSaveLabel(saving);
  const draft = withSavedWhere((name) => scope.lockOf(FILES_FIELD[name]?.update), edited, toFilesDraft(settings));

  useEffect(() => {
    setDraft(toFilesDraft(settings));
    setErrors({});
  }, [settings]);

  // A controller without the Files block (an older build) shows nothing rather than an empty form.
  if (!settings?.Files || !draft) return null;

  const update = filesUpdate(settings, draft);
  const changed = Object.keys(update).length > 0;

  const save = async () => {
    const found = validateFilesDraft(draft, settings);
    setErrors(found);
    if (Object.keys(found).length > 0 || !changed) return;
    setSaving(true);
    try {
      const result = await scope.save('files', update, { saved: t('filesSettings.saved') });
      setReport(result?.Cluster ? null : { live: result?.AppliedLive ?? [], restart: result?.RestartRequired ?? [] });
      onSaved?.(result);
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setSaving(false);
    }
  };

  const hint = (entry) => {
    const value = filesValue(entry, draft[entry.name]);
    const shown = value === null ? null : entry.kind === 'mode' ? symbolicMode(value) : entry.unit === 'bytes' ? formatters.bytes(value) : null;
    return `${t(`filesSettings.hints.${entry.name}`)} ${shown ? `${shown} ` : ''}(${entry.setting})`;
  };

  return (
    <div id="files-settings">
      <Card
        title={t('filesSettings.title')}
        help={t('filesSettings.subtitle')}
        actions={
          <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={saving || !changed || !scope.isReady}>
            {saveLabel}
          </KeepFocusButton>
        }
      >
        <div className="settings-form">
          {FILES_GROUPS.map((group) => (
            <fieldset key={group.key} className="form-field plain-fieldset">
              <legend>{t(`filesSettings.groups.${group.key}`)}</legend>
              {group.fields
                .filter((entry) => hasFilesField(settings, entry))
                .map((entry) => {
                  const id = `files-${entry.name}`;
                  const error = errors[entry.name];
                  return (
                    <ScopedField
                      key={entry.name}
                      name={entry.update}
                      id={id}
                      label={
                        <>
                          {t(`filesSettings.labels.${entry.name}`)} <LiveBadge live={entry.live} />
                        </>
                      }
                      hint={hint(entry)}
                      error={error ? t(error.code, error.params) : null}
                    >
                      <input
                        id={id}
                        type="text"
                        inputMode="numeric"
                        dir="ltr"
                        autoComplete="off"
                        value={draft[entry.name]}
                        onChange={(event) => {
                          setDraft((previous) => ({ ...previous, [entry.name]: event.target.value }));
                          setErrors((previous) => ({ ...previous, [entry.name]: undefined }));
                        }}
                        {...lockProps(entry.update)}
                      />
                    </ScopedField>
                  );
                })}
            </fieldset>
          ))}
        </div>

        <ScopeOutcome section="files" />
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
    </div>
  );
}
