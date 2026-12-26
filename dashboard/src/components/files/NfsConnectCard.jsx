/**
 * Controller > Connect, NFS card (design/files/UX.md U4, "Node: NFS card"): pick an export, a version, and the client,
 * and copy the mount command. Every command comes from this controller's NFS settings (`utils/nfsSnippets.js`).
 * `?export=` preselects an export; the card's anchor is `#nfs`. With `container`, only that container's exports, without
 * the card (`ContainerConnect`), and `onUseSmb` goes to its SMB instructions.
 */

import React, { useEffect, useRef, useState } from 'react';
import { Link, useLocation, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { ClientTabs, Command, ConnectFrame, Troubleshooting } from '@components/ConnectParts.jsx';
import { NFS_SETTINGS_PATH, nfsExportsPath, nfsState } from '@utils/nfsExports.js';
import { NFS_CLIENTS, NFS_TROUBLESHOOTING, nfsCommands, nfsListener, nfsVersions } from '@utils/nfsSnippets.js';
import { isLoopbackHost } from '@utils/smbSnippets.js';

const CHOICES = 1000;

export default function NfsConnectCard({ settings, settingsFailed = false, container = null, onUseSmb = null }) {
  const { t } = useTranslation();
  const { client, endpoint } = useApp();
  const formatters = useFormatters();
  const [params] = useSearchParams();
  const { hash } = useLocation();
  const anchor = useRef(null);
  const wanted = container ? null : params.get('export');

  const [exports, setExports] = useState(null);
  const [failed, setFailed] = useState(false);
  const [name, setName] = useState(wanted ?? '');
  const [chosenVersion, setChosenVersion] = useState(null);
  const [clientOs, setClientOs] = useState('linux');

  useEffect(() => {
    if (!client) return undefined;
    let isCurrent = true;
    client
      .listNfsExports({ ...(container ? { container } : {}), maxResults: CHOICES })
      .then((page) => {
        if (!isCurrent) return;
        setExports(page.items);
        setFailed(false);
        setName((previous) => (page.items.some((entry) => entry.Name === previous) ? previous : page.items[0]?.Name ?? ''));
      })
      .catch(() => {
        if (!isCurrent) return;
        setExports([]);
        setFailed(true);
      });
    return () => {
      isCurrent = false;
    };
  }, [client, container]);

  useEffect(() => {
    if (!container && hash === '#nfs' && exports !== null) anchor.current?.scrollIntoView?.({ block: 'start' });
  }, [container, hash, exports]);

  const record = exports?.find((entry) => entry.Name === name) ?? null;
  const listener = nfsListener(settings, endpoint);
  const tls = Boolean(record?.RequireTls) || listener.tlsRequired;
  // TLS is offered for NFSv4 here: the MOUNT protocol of NFSv3 would need its own.
  const versions = nfsVersions(settings).filter((version) => !tls || version !== '3');
  const vers = versions.includes(chosenVersion) ? chosenVersion : versions[0] ?? '4.2';
  const commands = nfsCommands({ ...listener, name: record?.Name ?? 'EXPORT', vers, versions, tls });
  const copyTitle = t('clients.copyCommand', { client: t(`clients.${clientOs}`) });
  const smbLink = onUseSmb ? (
    <button type="button" className="button-secondary button-small" onClick={onUseSmb}>
      {t('clients.useSmb')}
    </button>
  ) : (
    <Link to="#smb">{t('clients.useSmb')}</Link>
  );

  const panel = () => {
    if (clientOs === 'macos') {
      if (!commands.macos) return <p>{tls ? t('clients.nfsNoTlsClient') : t('clients.macosNoVersion')} {smbLink}</p>;
      return (
        <>
          <Command label={t('clients.terminal')} value={commands.macos.mount} copyTitle={copyTitle} />
          {commands.macos.finder ? <Command label={t('clients.finder')} value={commands.macos.finder} copyTitle={t('clients.copyPath')} /> : null}
          <p className="field-hint">{commands.macos.isV3 ? t('clients.macosNfsV3') : t('clients.macosNfs')}</p>
        </>
      );
    }
    if (clientOs === 'windows') {
      return (
        <>
          <p>
            {t('clients.windowsNfs')} {smbLink}
          </p>
          {commands.windows ? (
            <>
              <p className="field-hint">{t('clients.windowsNfsFeature')}</p>
              <Command label={t('clients.windowsCommand')} value={commands.windows} copyTitle={copyTitle} />
            </>
          ) : null}
        </>
      );
    }
    return (
      <>
        <p className="field-hint">{t('clients.nfsCommon')}</p>
        <Command label={t('clients.linuxMount')} value={commands.linux.mount} copyTitle={copyTitle} />
        <Command label={t('clients.fstab')} value={commands.linux.fstab} copyTitle={t('clients.copyFstab')} />
        {tls ? <p className="field-hint">{t('clients.nfsTls')}</p> : null}
        {vers === '3' ? <p className="field-hint">{listener.hasRpcBind ? t('clients.nfsV3Locks') : t('clients.nfsV3NoLocks')}</p> : null}
      </>
    );
  };

  let body;
  if (exports === null) {
    body = <p className="card-padded muted">{t('common.loading')}</p>;
  } else if (!failed && exports.length === 0) {
    body = (
      <div className="card-padded">
        <p>{container ? t('clients.containerNotExported') : t('clients.noExports')}</p>
        <Link className="button-primary" to={`${nfsExportsPath()}?add=${encodeURIComponent(container ?? '')}`}>
          {t('exports.add')}
        </Link>
      </div>
    );
  } else {
    body = (
      <>
        <div className="inline-filters card-padded">
          {failed ? null : (
            <label htmlFor="nfs-connect-export">
              <span>{t('clients.export')}</span>
              <select id="nfs-connect-export" value={name} onChange={(event) => setName(event.target.value)}>
                {exports.map((entry) => (
                  <option key={entry.Id} value={entry.Name}>
                    {`/${entry.Name}`}
                  </option>
                ))}
              </select>
            </label>
          )}
          <label htmlFor="nfs-connect-version">
            <span>{t('clients.nfsVersion')}</span>
            <select id="nfs-connect-version" value={vers} onChange={(event) => setChosenVersion(event.target.value)}>
              {versions.map((version) => (
                <option key={version} value={version}>
                  {`NFSv${version}`}
                </option>
              ))}
            </select>
          </label>
        </div>
        {failed ? (
          <div className="banner banner-warning" role="status">
            <span>{t('clients.placeholderExport')}</span>
          </div>
        ) : null}
        <ClientTabs id="nfs" clients={NFS_CLIENTS} value={clientOs} onChange={setClientOs}>
          {isLoopbackHost(listener.host) ? <p className="field-warning">{t('clients.localhostWarning', { host: listener.host })}</p> : null}
          {panel()}
          {record ? (
            <>
              <p className="field-hint">
                {t('clients.exportAllows', { networks: formatters.list(record.ClientNetworks ?? []) })}{' '}
                {record.Squash === 'None' ? null : t(`clients.exportSquash${record.Squash}`, { uid: String(record.AnonymousUid) })}
              </p>
              <p className="field-hint">
                {record.LastClientAddress
                  ? t('clients.lastClient', { address: record.LastClientAddress, when: record.LastClientUtc ? formatters.relative(record.LastClientUtc) : t('common.unknown') })
                  : t('clients.noClientYet')}
              </p>
            </>
          ) : null}
        </ClientTabs>
      </>
    );
  }

  const state = nfsState(settings);
  return (
    <section id={container ? undefined : 'nfs'} ref={anchor}>
      <ConnectFrame embedded={Boolean(container)} title={t('clients.nfsTitle')} help={t('clients.nfsHelp')}>
        {settingsFailed ? (
          <div className="banner banner-warning" role="status">
            <span>{t('clients.settingsDefaults')}</span>
          </div>
        ) : null}
        {state === 'off' || state === 'pending' ? (
          <div className="banner banner-warning" role="status">
            <span>
              {state === 'off' ? t('clients.nfsOff') : t('exports.nfsRestartPending')} <Link to={NFS_SETTINGS_PATH}>{t('exports.openSettings')}</Link>
            </span>
          </div>
        ) : null}
        {body}
        <Troubleshooting
          rows={NFS_TROUBLESHOOTING.map((row) => ({
            ...row,
            means: t(`clients.nfsTrouble.${row.id}.means`),
            action: t(`clients.nfsTrouble.${row.id}.do`, { host: listener.host, port: String(listener.port) }),
          }))}
        />
      </ConnectFrame>
    </section>
  );
}
