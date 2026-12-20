/**
 * Settings, Storage nodes: how this controller talks to storage nodes, when it calls one down, and how much background
 * work it does. The cluster key is only shown as set or not; the protection policy belongs to the cluster and is on
 * Storage, Policies.
 */

import React, { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation } from 'react-router-dom';

import { useApp } from '@context/AppContext.jsx';
import { differingControllers, distributedShape, distributedUpdate, fieldsOf, toDistributedDraft, validateDistributedDraft } from '@utils/distributedSettings.js';
import { errorText } from '@utils/storage.js';
import Collapsible from './Collapsible.jsx';
import { Field } from './FilterBar.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import { Card } from './PageHeader.jsx';
import { LiveBadge } from './StorageSettings.jsx';

/** The anchor that other pages link to. */
export const DISTRIBUTED_SETTINGS_ID = 'storage-node-settings';

export default function DistributedStorageSettings({ settings, controllers = [], onSaved }) {
  const { t } = useTranslation();
  const { client, notify, mode } = useApp();
  const distributed = settings?.Distributed ?? null;
  const [draft, setDraft] = useState(() => toDistributedDraft(distributed));
  const [errors, setErrors] = useState({});
  const [saving, setSaving] = useState(false);
  const [warnings, setWarnings] = useState([]);

  useEffect(() => {
    setDraft(toDistributedDraft(distributed));
    setErrors({});
  }, [distributed]);

  // A link to this card: the browser cannot scroll to it by itself, because it is drawn after the settings have loaded.
  const { hash } = useLocation();
  const anchor = useRef(null);
  const hasSettings = distributed !== null;
  useEffect(() => {
    if (hasSettings && hash === `#${DISTRIBUTED_SETTINGS_ID}`) anchor.current?.scrollIntoView?.({ block: 'start' });
  }, [hasSettings, hash]);

  // A controller before these settings were in the API has no block to edit.
  if (!distributed || mode === 'Memory') return null;

  const isScaleOut = distributedShape(distributed) === 'ScaleOut';
  const fields = fieldsOf(distributed);
  const update = distributedUpdate(distributed, draft);
  const hasAdvancedError = fields.some((field) => field.group === 'advanced' && errors[field.name]);
  const changed = Object.keys(update).length > 0;
  const different = differingControllers(distributed, settings.NodeId, controllers);
  // Two controllers on one machine have the same host name.
  const nameOf = (member) => (member.Hostname ? `${member.Hostname} (${member.Id})` : member.Id);

  const set = (name, value) => {
    setDraft((previous) => ({ ...previous, [name]: value }));
    setErrors((previous) => ({ ...previous, [name]: undefined }));
  };

  const save = async () => {
    const found = validateDistributedDraft(distributed, draft);
    setErrors(found);
    if (Object.keys(found).length > 0 || !changed) return;
    setSaving(true);
    try {
      const result = await client.updateServerSettings(update);
      setWarnings(result?.Warnings ?? []);
      notify(t('settings.distributedSaved'), 'success');
      onSaved?.(result);
    } catch (caught) {
      notify(errorText(t, caught), 'danger');
    } finally {
      setSaving(false);
    }
  };

  const errorOf = (name) => (errors[name] ? t(...errors[name]) : null);
  const label = (name, live = true) => (
    <>
      {t(`settings.distributedField.${name}`)} <LiveBadge live={live} />
    </>
  );
  const group = (name) =>
    fields
      .filter((field) => field.group === name)
      .map((field) => (
        <Field key={field.name} id={`distributed-${field.name}`} label={label(field.name)} hint={t(`settings.distributedHint.${field.name}`)} error={errorOf(field.name)}>
          <input
            id={`distributed-${field.name}`}
            type="number"
            min={field.min}
            max={field.max}
            step={field.scale ? 'any' : '1'}
            value={draft[field.name]}
            onChange={(event) => set(field.name, event.target.value)}
          />
        </Field>
      ));

  return (
    <div id={DISTRIBUTED_SETTINGS_ID} ref={anchor}>
      <Card
        title={t('settings.distributed')}
        help={t('settings.distributedHintCard')}
        actions={
          <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={saving || !changed}>
            {saving ? t('common.loading') : t('common.save')}
          </KeepFocusButton>
        }
      >
        <div className="settings-form is-grouped">
          {controllers.length > 1 ? (
            <div className="banner banner-info">
              <div>
                <p>{t('settings.distributedPerController', { name: nameOf(controllers.find((member) => member.Id === settings.NodeId) ?? { Id: settings.NodeId }) })}</p>
                <p>{t('settings.distributedEverywhere')}</p>
              </div>
            </div>
          ) : null}
          {different.length > 0 ? (
            <div className="banner banner-warning">
              <div>
                <p>{t('settings.distributedDiffers')}</p>
                <ul>
                  {different.map(({ member, names }) => (
                    <li key={member.Id}>
                      {nameOf(member)}: {names.map((name) => t(`settings.distributedField.${name}`)).join(', ')}
                    </li>
                  ))}
                </ul>
              </div>
            </div>
          ) : null}
          {isScaleOut ? (
            <>
              <h3 className="detail-heading">{t('settings.distributedGroup.connection')}</h3>
              <Field id="distributed-Seeds" label={label('Seeds')} hint={t('settings.distributedHint.Seeds')} error={errorOf('Seeds')}>
                <textarea id="distributed-Seeds" className="mono" rows={3} spellCheck={false} value={draft.Seeds} onChange={(event) => set('Seeds', event.target.value)} />
              </Field>
              <div className="form-field">
                <span className="field-label">{label('ClusterKey', false)}</span>
                <p>{distributed.ClusterKeySet ? t('settings.clusterKeySet') : t('settings.clusterKeyNotSet')}</p>
                <p className="field-hint">{t('settings.distributedHint.ClusterKey')}</p>
              </div>
              {group('connection')}
              <h3 className="detail-heading">{t('settings.distributedGroup.detection')}</h3>
              {group('detection')}
            </>
          ) : null}
          <h3 className="detail-heading">{t('settings.distributedGroup.background')}</h3>
          <Field id="distributed-RunBackgroundJobs" label={label('RunBackgroundJobs')} hint={t('settings.distributedHint.RunBackgroundJobs')}>
            <label className="checkbox-row" htmlFor="distributed-RunBackgroundJobs">
              <input id="distributed-RunBackgroundJobs" type="checkbox" checked={draft.RunBackgroundJobs} onChange={(event) => set('RunBackgroundJobs', event.target.checked)} />
              <span>{draft.RunBackgroundJobs ? t('cluster.on') : t('cluster.off')}</span>
            </label>
          </Field>
          {group('background')}
          {/* Open when something in it is wrong, so that the error is not behind a closed heading. */}
          <Collapsible key={hasAdvancedError ? 'open' : 'closed'} title={t('storage.policies.advanced')} defaultOpen={hasAdvancedError}>
            <div className="settings-form is-nested">{group('advanced')}</div>
          </Collapsible>
        </div>
        {warnings.length > 0 ? (
          <div className="card-padded settings-report" role="status">
            {warnings.map((warning) => (
              <p key={warning} className="banner banner-warning">
                {warning}
              </p>
            ))}
          </div>
        ) : null}
      </Card>
    </div>
  );
}
