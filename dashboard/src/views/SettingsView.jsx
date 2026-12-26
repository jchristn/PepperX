/**
 * Node configuration and console preferences.
 *
 * Two ways to edit the node's settings, both persisting to its configuration file: a form of common
 * operational knobs for convenience, and a full JSON editor covering every field. Either way the
 * change takes effect after a restart, because the server captures its configuration into services at
 * startup rather than reading it live; the Restart button exits the process so a container restart
 * policy applies it. Changes of the form go to every controller or to the one that answers, as the card at the top says
 * (`context/SettingsScope.jsx`); the JSON editor and the restart are for that one only.
 * Theme and language are separate: those live only in this browser.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { SettingsScopeProvider, useSettingsScopeState } from '@context/SettingsScope.jsx';
import useFormatters from '@hooks/useFormatters.js';
import AutoRefresh from '@components/AutoRefresh.jsx';
import GeneralSettings from '@components/GeneralSettings.jsx';
import RestartModal from '@components/RestartModal.jsx';
import StorageSettings from '@components/StorageSettings.jsx';
import DistributedStorageSettings from '@components/DistributedStorageSettings.jsx';
import AnalyticsSettings from '@components/AnalyticsSettings.jsx';
import S3Settings from '@components/S3Settings.jsx';
import FilesSettings from '@components/FilesSettings.jsx';
import NfsSettings from '@components/NfsSettings.jsx';
import SmbSettings from '@components/SmbSettings.jsx';
import SnapshotSettings from '@components/SnapshotSettings.jsx';
import ScriptingSettings from '@components/ScriptingSettings.jsx';
import FunctionLibraries from '@components/FunctionLibraries.jsx';
import { allControllers, orElse } from '@components/storage/loaders.js';
import DataTable from '@components/DataTable.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import CopyButton, { CopyableId } from '@components/CopyButton.jsx';
import { Badge } from '@components/Badges.jsx';
import { SettingsScopeCard } from '@components/SettingsScope.jsx';

export default function SettingsView() {
  const { t } = useTranslation();
  const { client, serverInfo, endpoint, theme, setTheme, locale, locales, setLocale, dismissSetup, notify, mode } = useApp();
  const formatters = useFormatters();

  const [settings, setSettings] = useState(null);
  const [controllers, setControllers] = useState([]);
  const [restartOpen, setRestartOpen] = useState(false);

  // The full configuration document, edited as raw JSON so every field (including ones with no form
  // control) is editable.
  const [rawText, setRawText] = useState('');
  const [rawError, setRawError] = useState(null);
  const [rawBusy, setRawBusy] = useState(false);

  const scope = useSettingsScopeState(settings);
  const { refresh: refreshScope } = scope;

  const load = useCallback(() => {
    if (!client) return;
    // A node running an older build has no settings route; the rest of the page still works.
    client
      .serverSettings()
      .then(setSettings)
      .catch(() => setSettings(null));

    void orElse(allControllers(client), []).then((members) => setControllers(members.filter((member) => member.IsHealthy)));

    client
      .rawServerSettings()
      .then((full) => setRawText(JSON.stringify(full, null, 2)))
      .catch(() => setRawText(''));
  }, [client]);

  useEffect(() => {
    load();
  }, [load]);

  const saveRawSettings = async () => {
    let parsed;
    try {
      parsed = JSON.parse(rawText);
    } catch {
      setRawError(t('settings.invalidJson'));
      return;
    }

    setRawBusy(true);
    setRawError(null);
    try {
      await client.updateRawServerSettings(parsed);
      // Reload so the editor reflects exactly what was persisted (normalized formatting and all).
      const full = await client.rawServerSettings();
      setRawText(JSON.stringify(full, null, 2));
      notify(t('settings.fullConfigSaved'), 'success');
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setRawBusy(false);
    }
  };

  const page = (
    <div className="page">
      <PageHeader title={t('settings.title')} subtitle={t('settings.subtitle')} />

      <SettingsScopeCard settings={settings} />

      <Card title={t('settings.server')}>
        <dl className="detail-grid">
          <dt>{t('topbar.endpoint')}</dt>
          <dd className="row">
            <code>{endpoint}</code>
            <CopyButton value={endpoint} />
          </dd>
          <dt>{t('settings.version')}</dt>
          <dd>{serverInfo?.Version ?? '—'}</dd>
          <dt>{t('settings.startedAt')}</dt>
          <dd>{serverInfo?.StartTimeUtc ? formatters.dateTime(serverInfo.StartTimeUtc) : '—'}</dd>
          <dt>{t('settings.uptime')}</dt>
          <dd>{serverInfo?.UptimeMs ? formatters.duration(serverInfo.UptimeMs) : '—'}</dd>
        </dl>
      </Card>

      <Card
        title={t('settings.protocols')}
        help={t('settings.protocolHint')}
        actions={
          <AutoRefresh
            onRefresh={() => {
              load();
              void refreshScope();
            }}
            storageKey="settings"
          />
        }
      >
        <DataTable
          columns={[
            { key: 'Name', label: t('common.name'), render: (item) => <strong>{item.Name}</strong> },
            {
              key: 'Enabled',
              label: t('common.status'),
              render: (item) => (
                <Badge tone={item.Enabled ? 'success' : 'neutral'}>{item.Enabled ? t('common.yes') : t('common.no')}</Badge>
              ),
            },
            {
              key: 'address',
              label: t('topbar.endpoint'),
              render: (item) => <code>{`${item.Scheme}://${item.Hostname}:${item.Port}`}</code>,
            },
          ]}
          items={settings?.Protocols ?? []}
          rowId={(item) => item.Name}
          emptyMessage={t('common.unknown')}
        />
      </Card>

      <Card title={t('settings.storage')}>
        <dl className="detail-grid">
          <dt>{t('mode.label')}</dt>
          <dd>
            <Badge tone={mode === 'Memory' ? 'warning' : 'info'}>{mode === 'Memory' ? t('mode.memory') : t('mode.durable')}</Badge>{' '}
            <span className="muted">{mode === 'Memory' ? t('settings.modeMemoryShort') : t('settings.modeDurableShort')}</span>
          </dd>
          {mode === 'Memory' ? null : (
            <>
              {settings?.Distributed && settings.Distributed.Seeds.length === 0 ? (
                <>
                  <dt>{t('settings.inProcessPaths')}</dt>
                  <dd className="mono break-all">{settings.Distributed.InProcessVolumes.join(', ') || t('common.unknown')}</dd>
                </>
              ) : null}
              <dt>{t('settings.verifyChecksum')}</dt>
              <dd>{settings ? (settings.VerifyChecksumOnRead ? t('common.yes') : t('common.no')) : '—'}</dd>
              <dt>{t('settings.database')}</dt>
              <dd className="mono break-all">
                {settings
                  ? `${settings.DatabaseType} · ${settings.DatabaseHostname}:${settings.DatabasePort}/${settings.DatabaseName}`
                  : '—'}
              </dd>
            </>
          )}
        </dl>
      </Card>

      <StorageSettings
        settings={settings}
        onSaved={(updated) => {
          if (updated) setSettings(updated);
        }}
      />

      <DistributedStorageSettings
        settings={settings}
        controllers={controllers}
        onSaved={(updated) => {
          if (updated) setSettings(updated);
        }}
      />

      <S3Settings
        settings={settings}
        onSaved={(updated) => {
          if (updated) setSettings(updated);
        }}
      />

      <FilesSettings
        settings={settings}
        onSaved={(updated) => {
          if (updated) setSettings(updated);
        }}
      />

      <NfsSettings
        settings={settings}
        onSaved={(updated) => {
          if (updated) setSettings(updated);
        }}
      />

      <SmbSettings
        settings={settings}
        onSaved={(updated) => {
          if (updated) setSettings(updated);
        }}
      />

      <SnapshotSettings
        settings={settings}
        onSaved={(updated) => {
          if (updated) setSettings(updated);
        }}
      />

      <ScriptingSettings
        settings={settings}
        onSaved={(updated) => {
          if (updated) setSettings(updated);
        }}
      />

      <FunctionLibraries />

      <AnalyticsSettings />

      <Card title={t('settings.cluster')}>
        <dl className="detail-grid">
          <dt>{t('settings.nodeId')}</dt>
          <dd>{settings ? <CopyableId value={settings.NodeId} /> : '—'}</dd>
          <dt>{t('settings.deleteMode')}</dt>
          <dd>{settings?.DeleteCoordinationMode ?? '—'}</dd>
          <dt>{t('settings.requestHistory')}</dt>
          <dd>
            {settings
              ? settings.RequestHistoryEnabled
                ? t('settings.retentionDays', { count: settings.RequestHistoryRetentionDays })
                : t('common.no')
              : '—'}
          </dd>
        </dl>
      </Card>

      <GeneralSettings
        settings={settings}
        onSaved={(updated) => {
          if (updated) setSettings(updated);
        }}
        onRestart={() => setRestartOpen(true)}
      />

      <Card
        title={t('settings.fullConfig')}
        help={scope.isAvailable ? `${t('settings.fullConfigHint')} ${t('settings.scope.fileHint')}` : t('settings.fullConfigHint')}
        actions={
          <button type="button" className="button-primary" onClick={saveRawSettings} disabled={rawBusy || !rawText}>
            {rawBusy ? t('common.loading') : t('common.save')}
          </button>
        }
      >
        <div className="settings-raw">
          <textarea
            className="settings-raw-editor"
            value={rawText}
            spellCheck={false}
            rows={22}
            onChange={(event) => {
              setRawText(event.target.value);
              setRawError(null);
            }}
          />
          {rawError ? <p className="field-error">{rawError}</p> : null}
        </div>
      </Card>

      <RestartModal open={restartOpen} onClose={() => setRestartOpen(false)} />

      <Card title={t('settings.appearance')}>
        <div className="form-field">
          <label htmlFor="settings-theme">{t('settings.theme')}</label>
          <select id="settings-theme" value={theme} onChange={(event) => setTheme(event.target.value)}>
            <option value="light">{t('settings.themeLight')}</option>
            <option value="dark">{t('settings.themeDark')}</option>
          </select>
        </div>

        <div className="form-field">
          <label htmlFor="settings-locale">{t('settings.language')}</label>
          <select id="settings-locale" value={locale} onChange={(event) => setLocale(event.target.value)}>
            {Object.values(locales).map((entry) => (
              <option key={entry.code} value={entry.code}>
                {entry.nativeName}
              </option>
            ))}
          </select>
        </div>

        <div className="form-field">
          <button type="button" className="button-secondary" onClick={() => dismissSetup(false)}>
            {t('topbar.runSetup')}
          </button>
        </div>
      </Card>
    </div>
  );

  return <SettingsScopeProvider value={scope}>{page}</SettingsScopeProvider>;
}
