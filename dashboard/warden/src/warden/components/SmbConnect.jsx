/**
 * Connect, SMB (FP10): the commands that open one of the tenant's containers as a share from Windows, macOS, Linux, and
 * `smbclient`, for the sign-in methods the tenant allows only. Each command asks for the password, or uses the Kerberos ticket
 * the person has. The methods in force come from `GET /v1.0/tenants/{tenantGuid}/file-protocols/connect`, which anyone of the
 * tenant may read. A tenant with SMB off is told who turns it on, and a container withdrawn from SMB gets no commands.
 */

import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { Command, ConnectFrame, Troubleshooting } from '@components/ConnectParts.jsx';
import ContainerNameInput from '@components/ContainerNameInput.jsx';
import { LoadingState } from '@components/EmptyState.jsx';
import { useFileAccess, isWithdrawn } from '../fileAccess.js';
import { DEFAULT_SMB_PORT, SMB_METHODS, connectSystem, publicPort, smbCommands, smbDraft, smbHosts } from '../fileProtocols.js';
import { enumLabel } from '../format.js';
import { pathFor } from '../navigation.js';
import { FileAccessNote } from './FileAccess.jsx';

const CLIENTS = ['windows', 'macos', 'linux', 'smbclient'];

/** What the client prints, by row of the troubleshooting table. */
const SMB_ERRORS = { signIn: 'mount error(13), Authentication error', ticket: 'mount error(126)', dialect: 'mount error(95)', share: 'mount error(2), No such file or directory', denied: 'Permission denied' };

/**
 * @param {object} props
 * @param {object} props.api
 * @param {string|null} props.tenantId
 * @param {Function} props.allows
 * @param {object|null} props.whoami
 * @param {string} [props.initialContainer]
 * @param {string} [props.initialAccessKey] A credential to sign in with, other than the caller's own.
 * @param {boolean} [props.embedded] For `initialContainer` alone: no card, and no field to choose another (`ContainerConnect`).
 */
export default function SmbConnect({ api, tenantId, allows, whoami, initialContainer = '', initialAccessKey = '', embedded = false }) {
  const { t } = useTranslation();
  const [state, setState] = useState({ loaded: false, answer: null, error: null });
  const [container, setContainer] = useState(initialContainer);
  const [method, setMethod] = useState('accessKey');
  // Who signs in: the caller, or the credential the link names. Both can be typed over.
  const [accessKey, setAccessKey] = useState(initialAccessKey || whoami?.accessKey || '');
  const [userId, setUserId] = useState(whoami?.userId || '');
  const [host, setHost] = useState('');
  const access = useFileAccess(api, tenantId, container);

  useEffect(() => {
    let cancelled = false;
    if (!tenantId) {
      setState({ loaded: true, answer: null, error: null });
      return undefined;
    }
    setState({ loaded: false, answer: null, error: null });
    api
      .fileProtocolsConnect(tenantId)
      .then((answer) => !cancelled && setState({ loaded: true, answer, error: null }))
      .catch((error) => !cancelled && setState({ loaded: true, answer: null, error }));
    return () => {
      cancelled = true;
    };
  }, [api, tenantId]);

  if (!state.loaded) {
    return (
      <ConnectFrame embedded={embedded} title={t('warden.smb.title')}>
        <LoadingState />
      </ConnectFrame>
    );
  }

  const { answer, error } = state;
  const system = connectSystem(answer);
  const settings = answer?.smb ? smbDraft(answer) : { enabled: true, accessKey: true, password: true, encryption: 'preferred' };
  const methods = SMB_METHODS.filter((entry) => settings[entry]);
  const chosen = methods.includes(method) ? method : methods[0];
  const kerberos = chosen === 'kerberos';
  const hosts = smbHosts(system, api.baseUrl);
  const chosenHost = hosts.includes(host) ? host : hosts[0];
  const port = publicPort('smb', system);
  const [signIn, setSignIn] = chosen === 'password' ? [userId, setUserId] : [accessKey, setAccessKey];
  // An ID holds no spaces or quotes, and nothing else may end up in a command to paste.
  const user = signIn.replace(/[^\w.@-]/g, '') || (chosen === 'password' ? 'USER_ID' : 'ACCESS_KEY');
  const commands = smbCommands({ host: chosenHost, port, container, user, kerberos, encryption: settings.encryption });
  const settingsLink = allows('tenantAdmin') ? <Link to={pathFor('fileProtocols')}>{t('warden.smb.openSettings')}</Link> : null;

  return (
    <ConnectFrame embedded={embedded} title={t('warden.smb.title')} help={t('warden.smb.connectHelp')}>
      <div className="stack">
        {!tenantId ? <div className="banner banner-info">{t('warden.smb.noTenant')}</div> : null}
        {error ? <div className="banner banner-info">{t('warden.smb.unknown')}</div> : null}
        {!settings.enabled ? (
          <div className="banner banner-info" role="status">
            {t('warden.smb.off')} {settingsLink}
          </div>
        ) : null}
        {settings.enabled && system && !system.smbListening ? (
          <div className="banner banner-warning" role="status">
            {t('warden.smb.listenerOff')}
          </div>
        ) : null}
        {settings.enabled && chosen ? (
          <>
            <div className="form-grid">
              {embedded ? null : (
                <div className="form-field">
                  <label htmlFor="smb-container">{t('warden.smb.container')}</label>
                  <ContainerNameInput id="smb-container" className="mono" value={container} onChange={setContainer} />
                  <p className="field-hint">{t('warden.smb.containerHelp')}</p>
                </div>
              )}
              <div className="form-field">
                <label htmlFor="smb-method">{t('warden.smb.signIn')}</label>
                <select id="smb-method" value={chosen} onChange={(event) => setMethod(event.target.value)}>
                  {methods.map((entry) => (
                    <option key={entry} value={entry}>
                      {enumLabel(t, 'smbMethod', entry)}
                    </option>
                  ))}
                </select>
                <p className="field-hint">
                  {t(kerberos ? 'warden.smb.kerberosConnectHelp' : `warden.smb.${chosen}Help`)} {chosen === 'accessKey' ? t('warden.smb.roleNote') : null}
                </p>
              </div>
              {kerberos || isWithdrawn(access, 'smb') ? null : (
                <div className="form-field">
                  <label htmlFor="smb-user">{t(chosen === 'password' ? 'warden.smb.userId' : 'warden.smb.accessKey')}</label>
                  <input id="smb-user" className="mono" value={signIn} autoComplete="off" spellCheck={false} onChange={(event) => setSignIn(event.target.value)} />
                  {signIn ? null : <p className="field-hint">{t('warden.smb.userMissing')}</p>}
                </div>
              )}
              {hosts.length > 1 ? (
                <div className="form-field">
                  <label htmlFor="smb-host">{t('warden.smb.host')}</label>
                  <select id="smb-host" className="mono" value={chosenHost} onChange={(event) => setHost(event.target.value)}>
                    {hosts.map((entry) => (
                      <option key={entry} value={entry}>
                        {entry}
                      </option>
                    ))}
                  </select>
                </div>
              ) : null}
            </div>
            <FileAccessNote access={access} protocol="smb" container={container} />
          </>
        ) : null}
        {settings.enabled && chosen && !isWithdrawn(access, 'smb') ? (
          <>
            {Number(port) !== DEFAULT_SMB_PORT ? <div className="banner banner-info">{t('warden.smb.otherPort', { port })}</div> : null}
            {CLIENTS.map((client) => (
              <Command key={client} label={t(`warden.smb.client.${client}`)} value={commands[client]} />
            ))}
            <p className="field-hint">
              {kerberos ? null : t('warden.smb.asksPassword')} {t('warden.smb.encryptionHelp')}
            </p>
            <Troubleshooting rows={Object.entries(SMB_ERRORS).filter(([id]) => kerberos || id !== 'ticket').map(([id, says]) => ({ id, says, means: t(`warden.smb.trouble.${id}.means`), action: t(`warden.smb.trouble.${id}.action`) }))} />
          </>
        ) : null}
      </div>
    </ConnectFrame>
  );
}
