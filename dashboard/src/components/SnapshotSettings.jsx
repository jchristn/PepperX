/**
 * Settings, Snapshots section: whether snapshots and clones can be taken, and their limits. Every field applies at once.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { useSettingsScope } from '@context/SettingsScope.jsx';
import { withSavedWhere } from '@utils/clusterSettings.js';
import { SNAPSHOT_FIELDS, snapshotSettingsUpdate, toSnapshotDraft, validateSnapshotDraft } from '@utils/snapshotSettings.js';
import { Card } from './PageHeader.jsx';
import { Badge } from './Badges.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import { ScopeOutcome, ScopedField, useLockProps, useSaveLabel } from './SettingsScope.jsx';

function AppliesNow() {
  const { t } = useTranslation();
  return <Badge tone="success">{t('settings.appliesLive')}</Badge>;
}

export default function SnapshotSettings({ settings, onSaved }) {
  const { t } = useTranslation();
  const { notify } = useApp();
  const scope = useSettingsScope();
  const lockProps = useLockProps();

  const [edited, setDraft] = useState(() => toSnapshotDraft(settings));
  const [errors, setErrors] = useState({});
  const [saving, setSaving] = useState(false);
  const [report, setReport] = useState(null);
  const saveLabel = useSaveLabel(saving);
  const draft = withSavedWhere((name) => scope.lockOf(`Snapshots${name}`), edited, toSnapshotDraft(settings));

  useEffect(() => {
    setDraft(toSnapshotDraft(settings));
    setErrors({});
  }, [settings]);

  // A node without the Snapshots block (an older build) shows nothing rather than an empty form.
  if (!settings?.Snapshots || !draft) return null;

  const set = (name, value) => {
    setDraft((previous) => ({ ...previous, [name]: value }));
    setErrors((previous) => ({ ...previous, [name]: undefined }));
  };

  const update = snapshotSettingsUpdate(settings, draft);
  const changed = Object.keys(update).length > 0;

  const save = async () => {
    const found = validateSnapshotDraft(draft);
    setErrors(found);
    if (Object.keys(found).length > 0 || !changed) return;
    setSaving(true);
    try {
      const result = await scope.save('snapshots', update, { saved: t('settings.snapshotsSaved') });
      setReport(result?.Cluster ? null : result?.AppliedLive ?? []);
      onSaved?.(result);
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setSaving(false);
    }
  };

  return (
    <Card
      title={t('settings.snapshotsSection')}
      help={t('settings.snapshotsSectionHint')}
      actions={
        <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={saving || !changed || !scope.isReady}>
          {saveLabel}
        </KeepFocusButton>
      }
    >
      <div className="settings-form">
        {SNAPSHOT_FIELDS.map((field) => {
          const id = `snapshots-${field.name}`;
          return (
            <ScopedField
              key={field.name}
              name={`Snapshots${field.name}`}
              id={field.kind === 'bool' ? `${id}-field` : id}
              label={
                <>
                  {t(`settings.snapshotsField.${field.name}`)} <AppliesNow />
                </>
              }
              hint={t(`settings.snapshotsHint.${field.name}`)}
              error={errors[field.name] ? t(errors[field.name].code, errors[field.name].params) : null}
            >
              {field.kind === 'bool' ? (
                <label className="checkbox-row" htmlFor={id}>
                  <input
                    id={id}
                    type="checkbox"
                    aria-label={t(`settings.snapshotsField.${field.name}`)}
                    checked={draft[field.name]}
                    onChange={(event) => set(field.name, event.target.checked)}
                    {...lockProps(`Snapshots${field.name}`)}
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
                  {...lockProps(`Snapshots${field.name}`)}
                />
              )}
            </ScopedField>
          );
        })}
      </div>

      <ScopeOutcome section="snapshots" />
      {report?.length ? (
        <div className="card-padded settings-report" role="status">
          <p>
            <AppliesNow /> {report.join(', ')}
          </p>
        </div>
      ) : null}
    </Card>
  );
}
