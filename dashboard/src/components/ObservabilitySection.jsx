/**
 * Observability section, at the bottom of the Analytics page: one card per telemetry service in the
 * docker compose stack. It was its own page (`/observability`, which now redirects here) until the
 * Analytics page absorbed it, so the sidebar has one fewer entry.
 *
 * These are external services (Grafana, Prometheus, Tempo, Loki, the OTLP collector) rather than
 * anything the node's REST API serves, so every card is a plain outbound link that opens in a new
 * tab. Grafana is the intended entry point; the backends without a browsable UI still get a card so
 * a reader who opens one is not surprised by a blank page.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { observabilityHost, observabilityPorts } from '@utils/observability.js';
import { Card } from './PageHeader.jsx';
import { ExternalIcon } from './Icons.jsx';

/**
 * The provisioned Grafana dashboards the console links to directly (`/d/<uid>`): the cluster and its storage nodes
 * first, because that is where to look when something is wrong.
 */
export const GRAFANA_DASHBOARDS = [
  { key: 'cluster', uid: 'pepperx-cluster' },
  { key: 'storageNodes', uid: 'pepperx-storage-nodes' },
  { key: 'memory', uid: 'pepperx-memory' },
  { key: 'dataTypes', uid: 'pepperx-data-types' },
  { key: 'overview', uid: 'pepperx-overview' },
  { key: 'resp', uid: 'pepperx-resp' },
  { key: 'storage', uid: 'pepperx-storage' },
];

export default function ObservabilitySection() {
  const { t } = useTranslation();
  const { endpoint } = useApp();

  const host = observabilityHost(endpoint);
  const ports = observabilityPorts(endpoint);
  const httpUrl = (port) => `http://${host}:${port}`;

  const services = [
    {
      key: 'grafana',
      name: 'Grafana',
      description: t('observability.grafanaDesc'),
      credentials: 'admin / admin',
      url: httpUrl(ports.grafana),
      primary: true,
    },
    {
      key: 'prometheus',
      name: 'Prometheus',
      description: t('observability.prometheusDesc'),
      credentials: null,
      url: httpUrl(ports.prometheus),
    },
    {
      key: 'tempo',
      name: 'Tempo',
      description: t('observability.tempoDesc'),
      credentials: null,
      url: httpUrl(ports.tempo),
    },
    {
      key: 'loki',
      name: 'Loki',
      description: t('observability.lokiDesc'),
      credentials: null,
      url: httpUrl(ports.loki),
    },
    {
      key: 'collector',
      name: 'OpenTelemetry Collector',
      description: t('observability.collectorDesc'),
      credentials: null,
      url: httpUrl(ports.otlpHttp),
      grpcUrl: `grpc://${host}:${ports.otlpGrpc}`,
    },
  ];

  return (
    <section id="observability" className="observability-section" aria-labelledby="observability-heading">
      <div className="observability-section-header">
        <h2 id="observability-heading" className="observability-section-title">
          {t('observability.title')}
        </h2>
        <p className="observability-section-subtitle">{t('observability.subtitle')}</p>
      </div>

      <Card>
        <p className="card-padded observability-intro">{t('observability.intro')}</p>
      </Card>

      <Card title={t('observability.dashboards')} help={t('observability.dashboardsHint')}>
        <ul className="dashboard-links card-padded">
          {GRAFANA_DASHBOARDS.map((dashboard) => (
            <li key={dashboard.uid}>
              <a className="link-text" href={`${httpUrl(ports.grafana)}/d/${dashboard.uid}`} target="_blank" rel="noopener noreferrer">
                <ExternalIcon size={14} /> {t(`observability.dashboard.${dashboard.key}`)}
              </a>
              <p className="field-hint">{t(`observability.dashboardHint.${dashboard.key}`)}</p>
            </li>
          ))}
        </ul>
      </Card>

      <div className="observability-grid">
        {services.map((service) => (
          <section className="card observability-card" key={service.key}>
            <div className="card-header">
              <div>
                {service.primary ? (
                  <div className="card-kicker">{t('observability.primaryTag')}</div>
                ) : null}
                <h2 className="card-title">{service.name}</h2>
                <p className="card-help">{service.description}</p>
              </div>
            </div>

            <div className="observability-card-body">
              <dl className="detail-grid is-compact">
                <dt>{t('observability.credentials')}</dt>
                <dd>{service.credentials ?? t('observability.noAuth')}</dd>
                <dt>{service.grpcUrl ? t('observability.urlHttp') : t('observability.url')}</dt>
                <dd>
                  <a
                    className="link-text"
                    href={service.url}
                    target="_blank"
                    rel="noopener noreferrer"
                  >
                    {service.url}
                  </a>
                </dd>
                {service.grpcUrl ? (
                  <>
                    <dt>{t('observability.urlGrpc')}</dt>
                    <dd>
                      <code>{service.grpcUrl}</code>
                    </dd>
                  </>
                ) : null}
              </dl>

              <a
                className="button-primary observability-open"
                href={service.url}
                target="_blank"
                rel="noopener noreferrer"
              >
                <ExternalIcon size={16} />
                {t('observability.open')}
              </a>
            </div>
          </section>
        ))}
      </div>
    </section>
  );
}
