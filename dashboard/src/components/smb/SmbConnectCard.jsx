/**
 * Controller > Connect, SMB card (design/files/UX.md U4, U5, "Node: SMB card"): pick a share, the account to sign in as
 * (the accounts the share allows, or Guest when it allows guests), and the client, and copy the commands. Every command
 * is built from this controller's SMB listener settings (`utils/smbSnippets.js`) and none holds a secret: Windows asks
 * for the password, macOS asks for it, and Linux reads it from a credentials file that
 * a command asks for. `?share=` preselects a share; the
 * card's anchor is `#smb`. With `container`, only that container's shares, without the card (`ContainerConnect`). A folded troubleshooting section says what the common client errors mean.
 */

import React, { useEffect, useMemo, useRef, useState } from 'react';
import { Link, useLocation, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import Collapsible from '@components/Collapsible.jsx';
import { ClientTabs, Command, ConnectFrame, Troubleshooting } from '@components/ConnectParts.jsx';
import { DEFAULT_SMB_PORT, SMB_SETTINGS_PATH, accountsPath, sharesPath, smbListener, smbRestartPending } from '@utils/smb.js';
import { SMB_CLIENTS, SMB_TROUBLESHOOTING, WINDOWS_GUEST_POLICY, isLoopbackHost, smbCommands } from '@utils/smbSnippets.js';

const GUEST = '\u0000guest';
const CHOICES = 100;

export default function SmbConnectCard({ settings, settingsFailed = false, container = null }) {
  const { t } = useTranslation();
  const { client, endpoint } = useApp();
  const formatters = useFormatters();
  const [params] = useSearchParams();
  const { hash } = useLocation();
  const anchor = useRef(null);
  const wanted = container ? null : params.get('share');

  const [shares, setShares] = useState(null);
  const [sharesFailed, setSharesFailed] = useState(false);
  const [accounts, setAccounts] = useState([]);
  const [shareName, setShareName] = useState(wanted ?? '');
  const [chosenSignIn, setSignInAs] = useState('');
  const [clientOs, setClientOs] = useState('windows');

  useEffect(() => {
    if (!client) return undefined;
    let isCurrent = true;
    client
      .listSmbShares({ ...(container ? { container } : {}), pageSize: CHOICES })
      .then((page) => {
        if (!isCurrent) return;
        setShares(page.items);
        setSharesFailed(false);
        setShareName((previous) => (page.items.some((share) => share.Name === previous) ? previous : page.items[0]?.Name ?? ''));
      })
      .catch(() => {
        if (!isCurrent) return;
        setShares([]);
        setSharesFailed(true);
      });
    client
      .listSmbAccounts({ pageSize: CHOICES })
      .then((page) => {
        if (isCurrent) setAccounts(page.items.map((account) => account.Name));
      })
      .catch(() => {
        if (isCurrent) setAccounts([]);
      });
    return () => {
      isCurrent = false;
    };
  }, [client, container]);

  useEffect(() => {
    if (!container && hash === '#smb' && shares !== null) anchor.current?.scrollIntoView?.({ block: 'start' });
  }, [container, hash, shares]);

  const share = shares?.find((entry) => entry.Name === shareName) ?? null;
  const guestOk = Boolean(share && share.GuestAccess && share.GuestAccess !== 'None');
  const signInChoices = useMemo(() => {
    const names = Array.isArray(share?.Accounts) ? share.Accounts : accounts;
    return [...names, ...(guestOk ? [GUEST] : [])];
  }, [share, accounts, guestOk]);

  // Worked out here and not in an effect, so no command for a guest shows for a moment while the lists arrive.
  const signInAs = signInChoices.includes(chosenSignIn) ? chosenSignIn : signInChoices[0] ?? '';

  const listener = smbListener(settings, endpoint);
  const isGuest = signInAs === GUEST || signInAs === '';
  const account = isGuest ? null : signInAs;
  const commands = smbCommands({
    host: listener.host,
    port: listener.port,
    share: share?.Name ?? (sharesFailed ? 'SHARE' : shareName || 'SHARE'),
    account,
    encryptionRequired: share?.Encryption === 'Required',
    maxDialect: settings?.Smb?.MaxDialect || '3.1.1',
  });
  const clientName = t(`clients.${clientOs}`);
  const copyTitle = t('clients.copyCommand', { client: clientName });

  const panel = () => {
    if (clientOs === 'windows') {
      return (
        <>
          {commands.windows.command ? (
            <>
              <Command label={t('clients.windowsCommand')} value={commands.windows.command} copyTitle={copyTitle} />
              <p className="field-hint">{t('clients.windowsPrompts', { name: account })}</p>
              {listener.port !== DEFAULT_SMB_PORT ? <p className="field-hint">{t('clients.windowsPortNote')}</p> : null}
            </>
          ) : (
            <div className="banner banner-warning" role="note">
              <span>
                {t('clients.windowsGuest')} <Link to={`${accountsPath()}?add=1`}>{t('clients.addAccount')}</Link>
              </span>
            </div>
          )}
          {commands.windows.explorer ? <Command label={t('clients.explorerPath')} value={commands.windows.explorer} copyTitle={t('clients.copyPath')} /> : null}
          {isGuest ? (
            <Collapsible title={t('clients.windowsGuestPolicy')} defaultOpen={false}>
              <p className="field-hint">{t('clients.windowsGuestPolicyWarning')}</p>
              <Command label={t('clients.powershell')} value={WINDOWS_GUEST_POLICY} copyTitle={copyTitle} />
            </Collapsible>
          ) : null}
        </>
      );
    }
    if (clientOs === 'macos') {
      return (
        <>
          <Command label={t('clients.finder')} value={commands.macos.finder} copyTitle={t('clients.copyPath')} />
          <Command label={t('clients.terminal')} value={commands.macos.terminal} copyTitle={copyTitle} />
          <p className="field-hint">{account ? t('clients.macosPrompts', { name: account }) : t('clients.macosGuest')}</p>
        </>
      );
    }
    return (
      <>
        <p className="field-hint">{t('clients.cifsUtils')}</p>
        {commands.linux.credentials ? (
          <>
            <Command label={t('clients.credentialsFile')} value={commands.linux.credentials} copyTitle={t('clients.copyCredentials')} />
            <p className="field-hint">{t('clients.credentialsFill', { name: account })}</p>
          </>
        ) : null}
        <Command label={account ? t('clients.linuxThenMount') : t('clients.linuxMount')} value={commands.linux.mount} copyTitle={copyTitle} />
      </>
    );
  };

  let body;
  if (shares === null) {
    body = <p className="card-padded muted">{t('common.loading')}</p>;
  } else if (!sharesFailed && shares.length === 0) {
    body = (
      <div className="card-padded">
        <p>{container ? t('clients.containerNotShared') : t('clients.noShares')}</p>
        <Link className="button-primary" to={`${sharesPath()}?add=${encodeURIComponent(container ?? '')}`}>
          {t('shares.add')}
        </Link>
      </div>
    );
  } else {
    body = (
      <>
        <div className="inline-filters card-padded">
          {sharesFailed ? null : (
            <label htmlFor="smb-connect-share">
              <span>{t('clients.share')}</span>
              <select id="smb-connect-share" value={shareName} onChange={(event) => setShareName(event.target.value)}>
                {shares.map((entry) => (
                  <option key={entry.Id} value={entry.Name}>
                    {entry.Name}
                  </option>
                ))}
              </select>
            </label>
          )}
          <label htmlFor="smb-connect-account">
            <span>{t('clients.signInAs')}</span>
            <select id="smb-connect-account" value={signInAs} onChange={(event) => setSignInAs(event.target.value)} disabled={signInChoices.length === 0}>
              {signInChoices.map((name) => (
                <option key={name} value={name}>
                  {name === GUEST ? t('clients.guestOption') : name}
                </option>
              ))}
            </select>
          </label>
        </div>
        {sharesFailed ? (
          <div className="banner banner-warning" role="status">
            <span>{t('clients.placeholderShare')}</span>
          </div>
        ) : null}
        {signInChoices.length === 0 && share ? (
          <div className="banner banner-warning" role="status">
            <span>
              {t('clients.noAccountForShare')} <Link to={`${accountsPath()}?add=1`}>{t('clients.addAccount')}</Link>
            </span>
          </div>
        ) : null}
        <ClientTabs id="smb" clients={SMB_CLIENTS} value={clientOs} onChange={setClientOs}>
          {isLoopbackHost(listener.host) ? <p className="field-warning">{t('clients.localhostWarning', { host: listener.host })}</p> : null}
          {panel()}
          {share ? (
            <p className="field-hint">
              {share.LastClientAddress
                ? t('clients.lastClient', { address: share.LastClientAddress, when: share.LastClientUtc ? formatters.relative(share.LastClientUtc) : t('common.unknown') })
                : t('clients.noClientYet')}
            </p>
          ) : null}
        </ClientTabs>
      </>
    );
  }

  return (
    <section id={container ? undefined : 'smb'} ref={anchor}>
      <ConnectFrame embedded={Boolean(container)} title={t('clients.smbTitle')} help={t('clients.smbHelp')}>
        {settingsFailed ? (
          <div className="banner banner-warning" role="status">
            <span>{t('clients.settingsDefaults')}</span>
          </div>
        ) : null}
        {listener.enabled === false ? (
          <div className="banner banner-warning" role="status">
            <span>
              {t('clients.smbOff')} <Link to={SMB_SETTINGS_PATH}>{t('shares.openSettings')}</Link>
            </span>
          </div>
        ) : null}
        {smbRestartPending(settings) ? (
          <div className="banner banner-warning" role="status">
            <span>
              {t('shares.smbRestartPending')} <Link to={SMB_SETTINGS_PATH}>{t('shares.openSettings')}</Link>
            </span>
          </div>
        ) : null}
        {body}
        <Troubleshooting
          rows={SMB_TROUBLESHOOTING.map((row) => ({
            ...row,
            means: t(`clients.smbTrouble.${row.id}.means`),
            action: t(`clients.smbTrouble.${row.id}.do`, { host: listener.host, port: listener.port }),
          }))}
        />
      </ConnectFrame>
    </section>
  );
}
