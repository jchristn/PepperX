/**
 * Connect, SMB (FP10): the commands that open one of the tenant's containers as a share from Windows, macOS, Linux, and
 * `smbclient`, for the sign-in methods the tenant allows only. Each command asks for the password. A tenant with SMB off
 * is told who turns it on. A caller who may not read the settings gets both methods, with a note.
 */

import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import CopyButton from '@components/CopyButton.jsx';
import { LoadingState } from '@components/EmptyState.jsx';
import { Card } from '@components/PageHeader.jsx';
import { DEFAULT_SMB_PORT, smbCommands, smbDraft, smbHosts } from '../fileProtocols.js';
import { enumLabel } from '../format.js';
import { pathFor } from '../navigation.js';

const CLIENTS = ['windows', 'macos', 'linux', 'smbclient'];

/**
 * @param {object} props
 * @param {object} props.api
 * @param {string|null} props.tenantId
 * @param {Function} props.allows
 * @param {object|null} props.whoami
 */
export default function SmbConnect({ api, tenantId, allows, whoami }) {
  const { t } = useTranslation();
  const [state, setState] = useState({ loaded: false, answer: null, error: null });
  const [container, setContainer] = useState('');
  const [method, setMethod] = useState('accessKey');
  const [host, setHost] = useState('');

  useEffect(() => {
    let cancelled = false;
    if (!tenantId) {
      setState({ loaded: true, answer: null, error: null });
      return undefined;
    }
    setState({ loaded: false, answer: null, error: null });
    api
      .fileProtocols(tenantId)
      .then((answer) => !cancelled && setState({ loaded: true, answer, error: null }))
      .catch((error) => !cancelled && setState({ loaded: true, answer: null, error }));
    return () => {
      cancelled = true;
    };
  }, [api, tenantId]);

  if (!state.loaded) {
    return (
      <Card title={t('warden.smb.title')}>
        <LoadingState />
      </Card>
    );
  }

  const { answer, error } = state;
  const system = answer?.system;
  const settings = answer?.smb ? smbDraft(answer) : { enabled: true, accessKey: true, password: true, encryption: 'required' };
  const methods = ['accessKey', 'password'].filter((entry) => settings[entry]);
  const chosen = methods.includes(method) ? method : methods[0];
  const hosts = smbHosts(system, api.baseUrl);
  const chosenHost = hosts.includes(host) ? host : hosts[0];
  const port = system?.smbPort || DEFAULT_SMB_PORT;
  const user = chosen === 'password' ? whoami?.userId || '<user ID>' : whoami?.accessKey || '<access key>';
  const commands = smbCommands({ host: chosenHost, port, container, user, encryption: settings.encryption });
  const settingsLink = allows('tenantAdmin') ? <Link to={pathFor('fileProtocols')}>{t('warden.smb.openSettings')}</Link> : null;

  return (
    <Card title={t('warden.smb.title')} help={t('warden.smb.connectHelp')}>
      <div className="stack">
        {!tenantId || error ? <div className="banner banner-info">{t('warden.smb.notReadable')}</div> : null}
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
              <div className="form-field">
                <label htmlFor="smb-container">{t('warden.smb.container')}</label>
                <input id="smb-container" className="mono" value={container} autoComplete="off" spellCheck={false} onChange={(event) => setContainer(event.target.value)} />
                <p className="field-hint">{t('warden.smb.containerHelp')}</p>
              </div>
              <div className="form-field">
                <label htmlFor="smb-method">{t('warden.smb.signIn')}</label>
                <select id="smb-method" value={chosen} onChange={(event) => setMethod(event.target.value)}>
                  {methods.map((entry) => (
                    <option key={entry} value={entry}>
                      {enumLabel(t, 'smbMethod', entry)}
                    </option>
                  ))}
                </select>
                <p className="field-hint">{t(`warden.smb.${chosen}Help`)}</p>
              </div>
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
            {Number(port) !== DEFAULT_SMB_PORT ? <div className="banner banner-info">{t('warden.smb.otherPort', { port })}</div> : null}
            {CLIENTS.map((client) => (
              <section key={client} className="snippet">
                <div className="snippet-head">
                  <h3 className="detail-heading">{t(`warden.smb.client.${client}`)}</h3>
                  <CopyButton value={commands[client]} />
                </div>
                <pre className="value-pre">
                  <code>{commands[client]}</code>
                </pre>
              </section>
            ))}
            <p className="field-hint">
              {t('warden.smb.asksPassword')} {t('warden.smb.encryptionHelp')}
            </p>
          </>
        ) : null}
      </div>
    </Card>
  );
}
