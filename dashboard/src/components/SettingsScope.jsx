/**
 * The parts of the settings page that deal with all controllers: the choice of where changes go, the settings that have
 * one value for all, the marks on their fields, and what became of a change.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { useSettingsScope } from '@context/SettingsScope.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { SCRUB_SETTINGS, clusterOutcome, memberName, settingLabel, settingValue, settingsToShare } from '@utils/clusterSettings.js';
import { errorText, wireText } from '@utils/storage.js';
import { Badge } from './Badges.jsx';
import Collapsible from './Collapsible.jsx';
import ConfirmModal from './ConfirmModal.jsx';
import DataTable from './DataTable.jsx';
import { Field } from './FilterBar.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import { Card } from './PageHeader.jsx';

const TITLE_ID = 'settings-scope-title';
const TONES = { Applied: 'success', Pending: 'info', Failed: 'danger', Offline: 'neutral' };

const noteId = (name) => `scope-note-${name}`;

/** The label of a Save button, which says where the change goes when there is a choice. */
export function useSaveLabel(isSaving) {
  const { t } = useTranslation();
  const { isAvailable, isForAll } = useSettingsScope();
  if (isSaving) return t('common.loading');
  if (!isAvailable) return t('common.save');
  return t(isForAll ? 'settings.scope.saveForAll' : 'settings.scope.saveForOne');
}

/** Props for the control of a setting: off while it cannot be edited here, with the reason as its description. */
export function useLockProps() {
  const { lockOf } = useSettingsScope();
  return (name) => (lockOf(name) ? { disabled: true, 'aria-describedby': noteId(name) } : {});
}

/** Marks a setting that has one value for all controllers. */
export function ScopeBadge({ name }) {
  const { t } = useTranslation();
  const { isSet } = useSettingsScope();
  return isSet(name) ? <Badge tone="info">{t('settings.scope.all')}</Badge> : null;
}

/** Why a setting cannot be edited here. */
export function ScopeNote({ name }) {
  const { t } = useTranslation();
  const lock = useSettingsScope().lockOf(name);
  if (!lock) return null;
  return (
    <p id={noteId(name)} className="field-hint">
      {lock === 'mode' ? t('settings.scope.lockedMode') : t('settings.scope.locked')}
    </p>
  );
}

/** A `Field` for the setting `name` of the API. */
export function ScopedField({ name, label, children, ...rest }) {
  return (
    <Field
      {...rest}
      label={
        <>
          {label} <ScopeBadge name={name} />
        </>
      }
    >
      {children}
      <ScopeNote name={name} />
    </Field>
  );
}

function MemberLine({ member }) {
  const { t } = useTranslation();
  return (
    <li>
      <strong>{memberName(member)}</strong>: {wireText(t, 'settings.scope.state', member.State)}.{' '}
      {member.State === 'Applied' ? t('settings.scope.waits', { names: member.RestartRequired.join(', ') }) : t(`settings.scope.stateHint.${member.State}`, { defaultValue: '' })}
      {member.Error ? ` ${member.Error}` : null}
    </li>
  );
}

/** What became of the last change for all controllers, under the section that made it. Follows the controllers until all have answered. */
export function ScopeOutcome({ section, className = 'card-padded settings-report' }) {
  const { t } = useTranslation();
  const { outcome, cluster } = useSettingsScope();
  const isHere = outcome?.section === section && cluster;
  const { controllers, behind, waiting } = clusterOutcome(cluster, outcome ?? {});
  const lines = [...behind, ...waiting];
  return (
    <div role="status">
      {isHere ? (
        <div className={className}>
          <div className={`banner banner-${behind.length > 0 ? 'warning' : 'success'}`}>
            <div>
              <p>
                {behind.length > 0
                  ? t('settings.scope.outcomeBehind')
                  : waiting.length > 0
                    ? t('settings.scope.outcomeWaiting')
                    : t('settings.scope.outcomeAll', { count: controllers })}
              </p>
              {lines.length > 0 ? (
                <ul>
                  {lines.map((member) => (
                    <MemberLine key={member.NodeId ?? member.StorageNodeId} member={member} />
                  ))}
                </ul>
              ) : null}
            </div>
          </div>
        </div>
      ) : null}
    </div>
  );
}

function MemberTable({ title, members }) {
  const { t } = useTranslation();
  return (
    <DataTable
      columns={[
        { key: 'name', label: title, render: (member) => memberName(member) },
        { key: 'state', label: t('common.status'), render: (member) => <Badge tone={TONES[member.State] ?? 'neutral'}>{wireText(t, 'settings.scope.state', member.State)}</Badge> },
        {
          key: 'detail',
          label: t('settings.scope.detail'),
          render: (member) => (
            <>
              {member.State === 'Applied' ? null : t(`settings.scope.stateHint.${member.State}`, { defaultValue: '' })}
              {member.Error ? ` ${member.Error}` : null}
              {member.RestartRequired?.length > 0 ? t('settings.scope.waits', { names: member.RestartRequired.join(', ') }) : null}
            </>
          ),
        },
      ]}
      items={members}
      rowId={memberName}
    />
  );
}

/** Hands one value of this controller to all. A form sends only what was edited, so it cannot do this for a value that is already right here. */
function ShareSetting({ settings }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { notify } = useApp();
  const { cluster, save } = useSettingsScope();
  const [name, setName] = useState('');
  const [saving, setSaving] = useState(false);
  const groups = settingsToShare(settings, cluster);
  const chosen = groups.flatMap((group) => group.settings).find((setting) => setting.name === name);

  const share = async () => {
    setSaving(true);
    try {
      await save('share', { [name]: chosen.value }, {});
      setName('');
    } catch (caught) {
      notify(errorText(t, caught), 'danger');
    } finally {
      setSaving(false);
    }
  };

  return (
    <div>
      <Field id="scope-share" label={t('settings.scope.share')} hint={t('settings.scope.shareHint')}>
        <div className="row">
          <select id="scope-share" value={chosen ? name : ''} onChange={(event) => setName(event.target.value)}>
            <option value="">{t('settings.scope.shareChoose')}</option>
            {groups.map((group) => (
              <optgroup key={group.titleKey} label={t(group.titleKey)}>
                {group.settings.map((setting) => (
                  <option key={setting.name} value={setting.name}>
                    {t(setting.labelKey)}: {settingValue(t, formatters, setting.name, setting.value)}
                  </option>
                ))}
              </optgroup>
            ))}
          </select>
          <KeepFocusButton className="button-secondary" onClick={() => void share()} disabled={saving || !chosen}>
            {saving ? t('common.loading') : t('settings.scope.shareButton')}
          </KeepFocusButton>
        </div>
      </Field>
      <ScopeOutcome section="share" className="settings-scope-outcome" />
    </div>
  );
}

/** Settings, at the top: where changes go, and what is set for all controllers. */
export function SettingsScopeCard({ settings }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { notify, mode } = useApp();
  const { scope, setScope, isForAll, isReady, isAvailable, cluster, error, refresh, release } = useSettingsScope();
  const [releasing, setReleasing] = useState(null);

  if (mode === 'Memory' || (isReady && !isAvailable && !error)) return null;

  const set = Object.entries(cluster?.Settings ?? {}).map(([name, value]) => ({ name, value }));
  const self = cluster?.Controllers.find((controller) => controller.NodeId === settings?.NodeId);
  const selfName = self ? memberName(self) : settings?.NodeId ?? '';

  const confirmRelease = async () => {
    const label = settingLabel(t, releasing.name);
    try {
      await release(releasing.name);
      notify(t('settings.scope.released', { name: label }), 'success');
    } catch (caught) {
      notify(errorText(t, caught), 'danger');
      void refresh();
    }
    setReleasing(null);
    // The button that opened the dialog is gone with its row.
    document.getElementById(TITLE_ID)?.focus();
  };

  return (
    <Card title={t('settings.scope.title')} titleId={TITLE_ID}>
      {error ? <p className="banner banner-warning" role="alert">{t('settings.scope.loadFailed', { message: errorText(t, error) })}</p> : null}
      {!isReady ? <p className="muted card-padded">{t('common.loading')}</p> : null}
      {isAvailable ? (
        <div className="settings-scope">
          <fieldset className="form-field plain-fieldset" aria-describedby="settings-scope-hint">
            <legend>{t('settings.scope.choice')}</legend>
            <div className="segmented is-radio">
              {['cluster', 'controller'].map((value) => (
                <label key={value} className={scope === value ? 'is-active' : undefined}>
                  <input type="radio" name="settings-scope" value={value} checked={scope === value} onChange={() => setScope(value)} />
                  {value === 'cluster' ? t('settings.scope.all') : t('settings.scope.one')}
                </label>
              ))}
            </div>
            <p id="settings-scope-hint" className="field-hint" aria-live="polite">
              {isForAll ? t('settings.scope.allHint', { name: selfName }) : t('settings.scope.oneHint', { name: selfName })}
            </p>
          </fieldset>
          {isForAll ? <ShareSetting settings={settings} /> : null}
          {set.length === 0 ? (
            <p className="field-hint">{t('settings.scope.empty')}</p>
          ) : (
            <Collapsible title={t('settings.scope.list')} meta={formatters.number(set.length)}>
              <DataTable
                columns={[
                  {
                    key: 'name',
                    label: t('settings.scope.setting'),
                    render: ({ name }) => (
                      <>
                        {settingLabel(t, name)} <code className="muted break-all">{name}</code>
                      </>
                    ),
                  },
                  { key: 'value', label: t('settings.scope.value'), render: ({ name, value }) => <span className="break-all">{settingValue(t, formatters, name, value)}</span> },
                  {
                    key: 'release',
                    label: t('common.actions'),
                    align: 'right',
                    render: (item) => (
                      <button type="button" className="button-secondary" aria-label={t('settings.scope.releaseOne', { name: settingLabel(t, item.name) })} onClick={() => setReleasing(item)}>
                        {t('settings.scope.release')}
                      </button>
                    ),
                  },
                ]}
                items={set}
                rowId={(item) => item.name}
              />
              <MemberTable title={t('settings.scope.controllers')} members={cluster.Controllers} />
              {cluster.StorageNodes?.length > 0 ? <MemberTable title={t('settings.scope.storageNodes')} members={cluster.StorageNodes} /> : null}
            </Collapsible>
          )}
        </div>
      ) : null}
      <ConfirmModal
        open={releasing !== null}
        title={releasing ? t('settings.scope.releaseTitle', { name: settingLabel(t, releasing.name) }) : ''}
        message={t('settings.scope.releaseMessage')}
        detail={SCRUB_SETTINGS.includes(releasing?.name) && cluster?.StorageNodes?.length > 0 ? t('settings.scope.releaseStorageNodes') : null}
        confirmLabel={t('settings.scope.release')}
        onConfirm={confirmRelease}
        onCancel={() => setReleasing(null)}
      />
    </Card>
  );
}
