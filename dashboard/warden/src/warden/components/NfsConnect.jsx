/**
 * Data > Connect, NFS (FP9): how a Linux client mounts the tenant's containers through Warden, with mutual TLS (a
 * client certificate registered on a credential) or Kerberos (a realm with a keytab). The commands use the system's
 * NFS host names and port and the methods in force from `GET /v1.0/tenants/{tenantGuid}/file-protocols/connect`, which
 * anyone of the tenant may read. A method the tenant has off gets no commands, a tenant with NFS off is told who turns it
 * on, and a container withdrawn from NFS gets no commands either. AUTH_SYS alone is always refused, so no command uses it.
 */

import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { Command, ConnectFrame, Troubleshooting } from '@components/ConnectParts.jsx';
import ContainerNameInput from '@components/ContainerNameInput.jsx';
import { LoadingState } from '@components/EmptyState.jsx';
import { useFileAccess, isWithdrawn } from '../fileAccess.js';
import { enumLabel } from '../format.js';
import { KERBEROS_FLAVORS, connectSystem, mountCommand, mountHosts, normalizeMode, publicPort } from '../fileProtocols.js';
import { pathFor } from '../navigation.js';
import { FileAccessNote } from './FileAccess.jsx';

/** Makes the client's key and certificate, and prints the certificate to register. The key never leaves the client. */
export const CERTIFICATE_COMMAND =
  'sudo mkdir -p /etc/pki/nfs && ' +
  'sudo openssl req -x509 -newkey rsa:3072 -sha256 -nodes -days 365 -subj "/CN=$(hostname)" -addext "extendedKeyUsage=clientAuth" ' +
  '-keyout /etc/pki/nfs/client.key -out /etc/pki/nfs/client.pem && ' +
  'sudo chmod 600 /etc/pki/nfs/client.key && sudo cat /etc/pki/nfs/client.pem';

/** Points `tlshd` (ktls-utils) at the registered certificate and starts it. */
export const TLSHD_COMMAND = `sudo tee /etc/tlshd.conf > /dev/null <<'EOF' && sudo systemctl enable tlshd && sudo systemctl restart tlshd
[authenticate.client]
x509.certificate= /etc/pki/nfs/client.pem
x509.private_key= /etc/pki/nfs/client.key
x509.truststore= /etc/pki/nfs/warden-ca.pem
EOF`;

/**
 * Starting the Kerberos client side. `mount` runs as root, and by default `rpc.gssd` gives root only a ticket from the
 * machine's keytab, without which its service does not even start. `-n` lets root use a ticket of its own.
 */
export const KERBEROS_CLIENT = `sudo systemctl stop rpc-gssd; sudo systemctl start rpc_pipefs.target && sudo rpc.gssd -n
sudo kinit USER@REALM`;

/** What the client prints, by row of the troubleshooting table. */
const NFS_ERRORS = { refused: 'access denied by server while mounting, No such file or directory', tls: 'mount.nfs: Protocol not supported', denied: 'Permission denied' };

/**
 * @param {object} props
 * @param {object} props.api
 * @param {string|null} props.tenantId
 * @param {Function} props.allows
 * @param {string} [props.initialContainer]
 * @param {boolean} [props.embedded] For `initialContainer` alone: no card, and no field to choose another (`ContainerConnect`).
 */
export default function NfsConnect({ api, tenantId, allows, initialContainer = '', embedded = false }) {
  const { t } = useTranslation();
  const [state, setState] = useState({ loaded: false, answer: null, error: null });
  const [container, setContainer] = useState(initialContainer);
  const [version, setVersion] = useState('4.2');
  const [host, setHost] = useState('');
  const [flavor, setFlavor] = useState('krb5p');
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
      <ConnectFrame embedded={embedded} title={t('warden.nfsConnect.title')}>
        <LoadingState />
      </ConnectFrame>
    );
  }

  const { answer, error } = state;
  const nfs = answer?.nfs;
  const system = connectSystem(answer);
  const hosts = mountHosts(system, api.baseUrl);
  const chosenHost = hosts.includes(host) ? host : hosts[0];
  const port = publicPort('nfs', system);
  // Without an answer (no tenant, or the read failed) both methods are shown.
  const tls = nfs ? normalizeMode(nfs.tls) : 'allowed';
  const kerberos = nfs ? normalizeMode(nfs.kerberos) : 'allowed';
  const flavors = nfs?.kerberosFlavors?.length ? nfs.kerberosFlavors.map((entry) => String(entry).toLowerCase()) : KERBEROS_FLAVORS;
  const chosenFlavor = flavors.includes(flavor) ? flavor : flavors[flavors.length - 1];
  const off = nfs && !nfs.enabled;
  const settingsLink = allows('tenantAdmin') ? <Link to={pathFor('fileProtocols')}>{t('warden.nfsConnect.openSettings')}</Link> : null;

  return (
    <ConnectFrame embedded={embedded} title={t('warden.nfsConnect.title')} help={t('warden.nfsConnect.summary')}>
      <div className="stack">
        {!tenantId ? <div className="banner banner-info">{t('warden.nfsConnect.noTenant')}</div> : null}
        {error ? <div className="banner banner-info">{t('warden.nfsConnect.unknown')}</div> : null}
        {off ? (
          <div className="banner banner-info" role="status">
            {t('warden.nfsConnect.off')} {settingsLink}
          </div>
        ) : null}
        {!off && system && !system.nfsListening ? (
          <div className="banner banner-warning" role="status">
            {t('warden.nfsConnect.listenerOff')}
          </div>
        ) : null}

        {!off ? (
          <>
            <div className="form-grid">
              {embedded ? null : (
                <div className="form-field">
                  <label htmlFor="nfs-container">{t('warden.nfsConnect.container')}</label>
                  <ContainerNameInput id="nfs-container" className="mono" value={container} onChange={setContainer} />
                  <p className="field-hint">{t('warden.nfsConnect.containerHelp')}</p>
                </div>
              )}
              <div className="form-field">
                <label htmlFor="nfs-version">{t('warden.nfsConnect.version')}</label>
                <select id="nfs-version" value={version} onChange={(event) => setVersion(event.target.value)}>
                  <option value="4.2">{t('warden.nfsConnect.v42')}</option>
                  <option value="3">{t('warden.nfsConnect.v3')}</option>
                </select>
              </div>
              {hosts.length > 1 ? (
                <div className="form-field">
                  <label htmlFor="nfs-host">{t('warden.nfsConnect.host')}</label>
                  <select id="nfs-host" className="mono" value={chosenHost} onChange={(event) => setHost(event.target.value)}>
                    {hosts.map((entry) => (
                      <option key={entry} value={entry}>
                        {entry}
                      </option>
                    ))}
                  </select>
                </div>
              ) : null}
            </div>
            <FileAccessNote access={access} protocol="nfs" container={container} />
          </>
        ) : null}
        {!off && !isWithdrawn(access, 'nfs') ? (
          <>
            <p className="field-hint">
              {t('warden.nfsConnect.server', { host: chosenHost, port })} {t('warden.nfsConnect.authSys')}
            </p>
            {version === '3' ? <p className="field-hint">{t('warden.nfsConnect.v3Help')}</p> : null}

            {tls !== 'off' ? (
              <div className="stack">
                <h3 className="card-title">{t('warden.nfsConnect.tlsTitle')}</h3>
                <ol className="stack">
                  <li>{t('warden.nfsConnect.tlsStepMake')}</li>
                  <li>
                    {t('warden.nfsConnect.tlsStep1')} {t('warden.nfsConnect.roleNote')} {allows('tenantAdmin') ? <Link to={pathFor('credentials')}>{t('warden.nfsConnect.openCredentials')}</Link> : null}
                  </li>
                  <li>{t('warden.nfsConnect.tlsStep2')}</li>
                  <li>{t('warden.nfsConnect.tlsStep3')}</li>
                </ol>
                <Command label={t('warden.nfsConnect.makeCertificate')} value={CERTIFICATE_COMMAND} />
                <Command label={t('warden.nfsConnect.tlshd')} value={TLSHD_COMMAND} />
                <Command label={t('warden.nfsConnect.mount')} value={mountCommand({ method: 'tls', host: chosenHost, port, container, version, flavor: chosenFlavor, alsoKerberos: kerberos === 'required' })} />
              </div>
            ) : (
              <p className="muted">{t('warden.nfsConnect.tlsOff')}</p>
            )}

            {kerberos !== 'off' && version === '3' ? <p className="field-hint">{t('warden.nfsConnect.v3Kerberos')}</p> : null}
            {kerberos !== 'off' && version !== '3' ? (
              <div className="stack">
                <h3 className="card-title">{t('warden.nfsConnect.kerberosTitle')}</h3>
                <ol className="stack">
                  <li>{t('warden.nfsConnect.kerberosStep1')}</li>
                  <li>{t('warden.nfsConnect.kerberosStep2')}</li>
                  <li>{t('warden.nfsConnect.kerberosStep3')}</li>
                </ol>
                <div className="form-field">
                  <label htmlFor="nfs-flavor-connect">{t('warden.fileProtocols.flavor')}</label>
                  <select id="nfs-flavor-connect" value={chosenFlavor} onChange={(event) => setFlavor(event.target.value)}>
                    {flavors.map((entry) => (
                      <option key={entry} value={entry}>
                        {enumLabel(t, 'kerberosFlavor', entry)}
                      </option>
                    ))}
                  </select>
                </div>
                <Command label={t('warden.nfsConnect.kerberosClient')} value={KERBEROS_CLIENT} />
                <Command label={t('warden.nfsConnect.mount')} value={mountCommand({ method: 'kerberos', host: chosenHost, port, container, version, flavor: chosenFlavor, alsoTls: tls === 'required' })} />
              </div>
            ) : null}
            {kerberos === 'off' ? <p className="muted">{t('warden.nfsConnect.kerberosOff')}</p> : null}

            {tls === 'required' && kerberos === 'required' ? <p className="field-hint">{t('warden.nfsConnect.bothRequired')}</p> : null}
            <Troubleshooting rows={Object.entries(NFS_ERRORS).map(([id, says]) => ({ id, says, means: t(`warden.nfsConnect.trouble.${id}.means`), action: t(`warden.nfsConnect.trouble.${id}.action`) }))} />
            {settingsLink ? <p className="field-hint">{settingsLink}</p> : null}
          </>
        ) : null}
      </div>
    </ConnectFrame>
  );
}
