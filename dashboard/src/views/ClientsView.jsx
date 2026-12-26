/**
 * Connect a client (M16-10): what this node's mode means for a client, where each protocol listens,
 * and copyable snippets for hashes, streams, transactions, and pub/sub in common Redis clients, plus
 * the REST command endpoint with curl. S3 snippets (S23.5) follow the node's S3 settings: virtual-hosted addressing
 * when `S3.BaseDomains` is set, the checksum default, and presigned downloads. The NFS and
 * SMB cards (design/files/UX.md U4) follow the Endpoints card: commands per client for an export or a share, built from
 * the listener settings.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import CopyButton from '@components/CopyButton.jsx';
import NfsConnectCard from '@components/files/NfsConnectCard.jsx';
import SmbConnectCard from '@components/smb/SmbConnectCard.jsx';
import { CURL_TOPICS, SNIPPET_LANGUAGES, SNIPPET_TOPICS, clientSnippets } from '@utils/snippets.js';
import { publicPortOf } from '@utils/objectUrls.js';
import { S3_SNIPPET_LANGUAGES, S3_SNIPPET_TOPICS, s3Endpoint, s3Snippets } from '@utils/s3Snippets.js';

function hostOf(endpoint) {
  try {
    return new URL(endpoint).hostname || 'localhost';
  } catch {
    return 'localhost';
  }
}

/** A listener's host for a client: a wildcard bind address means "the host the console reached". */
function listenerHost(hostname, endpoint) {
  return !hostname || hostname === '*' || hostname === '+' || hostname === '0.0.0.0' ? hostOf(endpoint) : hostname;
}

function containerPicker(id, t, container, containers, setContainer) {
  return (
    <label htmlFor={id} className="inline-filters">
      <span>{t('search.container')}</span>
      <select id={id} value={container} onChange={(event) => setContainer(event.target.value)}>
        {(containers.length ? containers.map((entry) => entry.Name) : [container]).map((name) => (
          <option key={name} value={name}>
            {name}
          </option>
        ))}
      </select>
    </label>
  );
}

export default function ClientsView() {
  const { t } = useTranslation();
  const { client, endpoint, mode } = useApp();

  const [settings, setSettings] = useState(null);
  const [settingsFailed, setSettingsFailed] = useState(false);
  const [containers, setContainers] = useState([]);
  const [container, setContainer] = useState('');
  const [language, setLanguage] = useState('redisCli');
  const [s3Language, setS3Language] = useState('awsCli');

  useEffect(() => {
    if (!client) return;
    client
      .serverSettings()
      .then((value) => {
        setSettings(value);
        setSettingsFailed(false);
      })
      .catch(() => {
        setSettings(null);
        setSettingsFailed(true);
      });
    client
      .enumerateContainers({ pageSize: 100 })
      .then((result) => {
        setContainers(result.items);
        setContainer((previous) => previous || result.items[0]?.Name || 'demo');
      })
      .catch(() => setContainer((previous) => previous || 'demo'));
  }, [client]);

  const resp = settings?.Protocols?.find((protocol) => protocol.Name === 'RESP');
  const snippets = clientSnippets({
    host: hostOf(endpoint),
    restUrl: endpoint,
    respPort: publicPortOf(resp) || 6379,
    container: container || 'demo',
  });
  const topics = language === 'curl' ? CURL_TOPICS : SNIPPET_TOPICS;

  // S23.5: S3 snippets for this node's S3 listener and settings (virtual-hosted when it has base domains).
  const s3Protocol = settings?.Protocols?.find((protocol) => protocol.Name === 'S3');
  const s3Url = s3Protocol ? `${s3Protocol.Scheme}://${listenerHost(s3Protocol.Hostname, endpoint)}:${publicPortOf(s3Protocol)}` : null;
  const s3 = settings?.S3;
  const s3Code = s3Snippets({
    s3Url: s3Url ?? 'http://localhost:8001',
    region: s3?.Region || 'us-west-1',
    baseDomains: s3?.BaseDomains ?? [],
    defaultChecksum: s3?.DefaultChecksumAlgorithm ?? 'Crc64Nvme',
    allowAnonymous: s3?.AllowAnonymous ?? true,
    bucket: container || 'demo',
  });
  const s3Target = s3Endpoint({ s3Url: s3Url ?? 'http://localhost:8001', baseDomains: s3?.BaseDomains ?? [] });

  return (
    <div className="page">
      <PageHeader title={t('clients.title')} subtitle={t('clients.subtitle')} />

      <Card title={mode === 'Memory' ? t('clients.memoryTitle') : t('clients.durableTitle')}>
        <p className="card-padded">{mode === 'Memory' ? t('clients.memoryText') : t('clients.durableText')}</p>
      </Card>

      <Card title={t('clients.endpoints')}>
        <dl className="detail-grid card-padded">
          {(settings?.Protocols ?? []).map((protocol) => (
            <React.Fragment key={protocol.Name}>
              <dt>{protocol.Name}</dt>
              <dd>
                <code>{`${protocol.Scheme}://${protocol.Hostname === '*' ? hostOf(endpoint) : protocol.Hostname}:${publicPortOf(protocol)}`}</code>
                {protocol.Enabled ? null : <span className="muted"> ({t('clients.disabled')})</span>}
              </dd>
            </React.Fragment>
          ))}
        </dl>
        <p className="field-hint card-padded">{t('clients.respDatabases')}</p>
      </Card>

      {/* A controller from before NFS or SMB has no Nfs or Smb block: no card. */}
      {settings?.Nfs || settingsFailed ? <NfsConnectCard settings={settings} settingsFailed={settingsFailed} /> : null}
      {settings?.Smb || settingsFailed ? <SmbConnectCard settings={settings} settingsFailed={settingsFailed} /> : null}

      <Card
        title={t('clients.snippets')}
        actions={language === 'curl' ? containerPicker('clients-container', t, container, containers, setContainer) : null}
      >
        <div className="tabs" role="tablist">
          {SNIPPET_LANGUAGES.map((name) => (
            <button
              key={name}
              type="button"
              role="tab"
              aria-selected={language === name}
              className={`tab${language === name ? ' is-active' : ''}`}
              onClick={() => setLanguage(name)}
            >
              {t(`clients.language.${name}`)}
            </button>
          ))}
        </div>
        <div className="tab-panel" role="tabpanel">
          {topics.map((topic) => (
            <section key={topic} className="snippet">
              <div className="snippet-head">
                <h3 className="detail-heading">{t(`clients.topic.${topic}`)}</h3>
                <CopyButton value={snippets[language][topic]} />
              </div>
              <pre className="value-pre">
                <code>{snippets[language][topic]}</code>
              </pre>
            </section>
          ))}
        </div>
      </Card>

      {s3Protocol?.Enabled ? (
        <Card title={t('clients.s3Snippets')} actions={containerPicker('clients-s3-bucket', t, container, containers, setContainer)}>
          <dl className="detail-grid card-padded">
            <dt>{t('clients.s3Endpoint')}</dt>
            <dd>
              <code>{s3Target.endpoint}</code>
            </dd>
            <dt>{t('clients.s3Addressing')}</dt>
            <dd>
              {s3Target.virtualHosted
                ? t('clients.s3VirtualHosted', { host: `${container || 'demo'}.${s3Target.baseDomain}` })
                : t('clients.s3PathStyle')}
            </dd>
            <dt>{t('clients.s3Region')}</dt>
            <dd>
              <code>{s3?.Region || 'us-west-1'}</code>
            </dd>
            <dt>{t('clients.s3Checksum')}</dt>
            <dd>{(s3?.DefaultChecksumAlgorithm ?? 'Crc64Nvme') === 'None' ? t('clients.s3ChecksumNone') : t('clients.s3ChecksumDefault')}</dd>
            <dt>{t('clients.s3Signing')}</dt>
            <dd>{s3?.AllowAnonymous ?? true ? t('clients.s3Anonymous') : t('clients.s3Signed')}</dd>
          </dl>
          <div className="tabs" role="tablist">
            {S3_SNIPPET_LANGUAGES.map((name) => (
              <button
                key={name}
                type="button"
                role="tab"
                aria-selected={s3Language === name}
                className={`tab${s3Language === name ? ' is-active' : ''}`}
                onClick={() => setS3Language(name)}
              >
                {t(`clients.s3Language.${name}`)}
              </button>
            ))}
          </div>
          <div className="tab-panel" role="tabpanel">
            {S3_SNIPPET_TOPICS.map((topic) => (
              <section key={topic} className="snippet">
                <div className="snippet-head">
                  <h3 className="detail-heading">{t(`clients.s3Topic.${topic}`)}</h3>
                  <CopyButton value={s3Code[s3Language][topic]} />
                </div>
                <pre className="value-pre">
                  <code>{s3Code[s3Language][topic]}</code>
                </pre>
              </section>
            ))}
          </div>
        </Card>
      ) : null}
    </div>
  );
}
