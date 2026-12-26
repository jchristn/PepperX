/**
 * Connect a client (M16-10): what this node's mode means for a client, where each protocol listens,
 * and copyable snippets for hashes, streams, transactions, and pub/sub in common Redis clients, plus
 * the REST command endpoint with curl.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import CopyButton from '@components/CopyButton.jsx';
import { CURL_TOPICS, SNIPPET_LANGUAGES, SNIPPET_TOPICS, clientSnippets } from '@utils/snippets.js';
import { publicPortOf } from '@utils/objectUrls.js';

function hostOf(endpoint) {
  try {
    return new URL(endpoint).hostname || '127.0.0.1';
  } catch {
    return '127.0.0.1';
  }
}

export default function ClientsView() {
  const { t } = useTranslation();
  const { client, endpoint, mode } = useApp();

  const [settings, setSettings] = useState(null);
  const [containers, setContainers] = useState([]);
  const [container, setContainer] = useState('');
  const [language, setLanguage] = useState('redisCli');

  useEffect(() => {
    if (!client) return;
    client.serverSettings().then(setSettings).catch(() => setSettings(null));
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

      <Card
        title={t('clients.snippets')}
        actions={
          language === 'curl' ? (
            <label htmlFor="clients-container" className="inline-filters">
              <span>{t('search.container')}</span>
              <select id="clients-container" value={container} onChange={(event) => setContainer(event.target.value)}>
                {(containers.length ? containers.map((entry) => entry.Name) : [container]).map((name) => (
                  <option key={name} value={name}>
                    {name}
                  </option>
                ))}
              </select>
            </label>
          ) : null
        }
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
    </div>
  );
}
