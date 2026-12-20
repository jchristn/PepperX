/**
 * Settings, Storage nodes: how this controller talks to storage nodes, when it calls one down, and how much background
 * work it does. With separate storage nodes, how often and how fast they check their data can only be set for all of
 * them, so those two fields show while changes go to all controllers. The cluster key is only shown as set or not; the protection policy belongs to the cluster and is on
 * Storage, Policies.
 */

import React, { useEffect, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation } from 'react-router-dom';

import { useApp } from '@context/AppContext.jsx';
import { useSettingsScope } from '@context/SettingsScope.jsx';
import { withSavedWhere } from '@utils/clusterSettings.js';
import { differingControllers, distributedShape, distributedUpdate, fieldsOf, toDistributedDraft, validateDistributedDraft, withStorageNodeValues } from '@utils/distributedSettings.js';
import { errorText } from '@utils/storage.js';
import Collapsible from './Collapsible.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import { Card } from './PageHeader.jsx';
import { ScopeOutcome, ScopedField, useLockProps, useSaveLabel } from './SettingsScope.jsx';
import { LiveBadge } from './StorageSettings.jsx';

/** The anchor that other pages link to. */
export const DISTRIBUTED_SETTINGS_ID = 'storage-node-settings';

export default function DistributedStorageSettings({ settings, controllers = [], onSaved }) {
  const { t } = useTranslation();
  const { notify, mode } = useApp();
  const scope = useSettingsScope();
  const lockProps = useLockProps();
  const own = settings?.Distributed ?? null;
  const forAll = scope.cluster?.Settings;
  const scrubInterval = forAll?.DistributedScrubIntervalHours;
  const scrubSpeed = forAll?.DistributedScrubBytesPerSecond;
  // Only these two, so that nothing else that is set for all controllers empties the form.
  const distributed = useMemo(
    () => withStorageNodeValues(own, { DistributedScrubIntervalHours: scrubInterval, DistributedScrubBytesPerSecond: scrubSpeed }),
    [own, scrubInterval, scrubSpeed],
  );
  const [edited, setDraft] = useState(() => toDistributedDraft(distributed));
  const [errors, setErrors] = useState({});
  const [saving, setSaving] = useState(false);
  const [warnings, setWarnings] = useState([]);
  const saveLabel = useSaveLabel(saving);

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
  }, [hasSettings, hash, scope.isReady]);

  // A controller before these settings were in the API has no block to edit.
  if (!distributed || mode === 'Memory') return null;

  const isScaleOut = distributedShape(distributed) === 'ScaleOut';
  const { isForAll } = scope;
  const draft = withSavedWhere((name) => scope.lockOf(`Distributed${name}`), edited, toDistributedDraft(distributed));
  const fields = fieldsOf(distributed, { isForAll });
  const update = distributedUpdate(distributed, draft, { isForAll });
  const hasAdvancedError = fields.some((field) => field.group === 'advanced' && errors[field.name]);
  const changed = Object.keys(update).length > 0;
  // What is set for all is on its way to those that do not have it yet, and the list at the top shows it.
  const different = differingControllers(own, settings.NodeId, controllers)
    .map(({ member, names }) => ({ member, names: names.filter((name) => !scope.isSet(`Distributed${name}`)) }))
    .filter(({ names }) => names.length > 0);
  // Two controllers on one machine have the same host name.
  const nameOf = (member) => (member.Hostname ? `${member.Hostname} (${member.Id})` : member.Id);

  const set = (name, value) => {
    setDraft((previous) => ({ ...previous, [name]: value }));
    setErrors((previous) => ({ ...previous, [name]: undefined }));
  };

  const save = async () => {
    const found = validateDistributedDraft(distributed, draft, { isForAll });
    setErrors(found);
    if (Object.keys(found).length > 0 || !changed) return;
    setSaving(true);
    try {
      const result = await scope.save('distributed', update, { saved: t('settings.distributedSaved') });
      setWarnings(result?.Warnings ?? []);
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
        <ScopedField key={field.name} name={`Distributed${field.name}`} id={`distributed-${field.name}`} label={label(field.name)} hint={field.isForStorageNodes && isScaleOut ? `${t(`settings.distributedHint.${field.name}`)} ${t('settings.scope.storageNodesHint')}` : t(`settings.distributedHint.${field.name}`)} error={errorOf(field.name)}>
          <input
            id={`distributed-${field.name}`}
            type="number"
            min={field.min}
            max={field.max}
            step={field.scale ? 'any' : '1'}
            placeholder={field.isForStorageNodes && isScaleOut ? t('settings.scope.storageNodesOwn') : undefined}
            value={draft[field.name]}
            onChange={(event) => set(field.name, event.target.value)}
            {...lockProps(`Distributed${field.name}`)}
          />
        </ScopedField>
      ));

  return (
    <div id={DISTRIBUTED_SETTINGS_ID} ref={anchor}>
      <Card
        title={t('settings.distributed')}
        help={t('settings.distributedHintCard')}
        actions={
          <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={saving || !changed || !scope.isReady}>
            {saveLabel}
          </KeepFocusButton>
        }
      >
        <div className="settings-form is-grouped">
          {controllers.length > 1 && !isForAll ? (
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
              <ScopedField name="DistributedSeeds" id="distributed-Seeds" label={label('Seeds')} hint={t('settings.distributedHint.Seeds')} error={errorOf('Seeds')}>
                <textarea id="distributed-Seeds" className="mono" rows={3} spellCheck={false} value={draft.Seeds} onChange={(event) => set('Seeds', event.target.value)} {...lockProps('DistributedSeeds')} />
              </ScopedField>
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
          <ScopedField name="DistributedRunBackgroundJobs" id="distributed-RunBackgroundJobs" label={label('RunBackgroundJobs')} hint={t('settings.distributedHint.RunBackgroundJobs')}>
            <label className="checkbox-row" htmlFor="distributed-RunBackgroundJobs">
              <input id="distributed-RunBackgroundJobs" type="checkbox" checked={draft.RunBackgroundJobs} onChange={(event) => set('RunBackgroundJobs', event.target.checked)} {...lockProps('DistributedRunBackgroundJobs')} />
              <span>{draft.RunBackgroundJobs ? t('cluster.on') : t('cluster.off')}</span>
            </label>
          </ScopedField>
          {isForAll && !draft.RunBackgroundJobs ? (
            <p className="banner banner-warning" role="alert">
              {t('settings.scope.backgroundOff')}
            </p>
          ) : null}
          {group('background')}
          {/* Open when something in it is wrong, so that the error is not behind a closed heading. */}
          <Collapsible key={hasAdvancedError ? 'open' : 'closed'} title={t('storage.policies.advanced')} defaultOpen={hasAdvancedError}>
            <div className="settings-form is-nested">{group('advanced')}</div>
          </Collapsible>
        </div>
        <ScopeOutcome section="distributed" />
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
