/**
 * S3 connection details and copy-paste snippets (S22.4): the endpoints (path-style, and virtual-hosted for each base
 * domain the tenant can use), then the AWS CLI, boto3, the AWS SDK for JavaScript v3, and AWSSDK.S3, each with
 * everyday calls, a presigned URL, and a presigned POST. Used by the Connect page and by the tenant and credential
 * dialogs, which pass what they know (the access key, the tenant's base domain).
 *
 * The secret key is never shown: Warden shows it once, when the credential is created or rotated, and the snippets
 * read it from `AWS_SECRET_ACCESS_KEY`.
 */

import React, { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import CopyButton from '@components/CopyButton.jsx';
import Modal from '@components/Modal.jsx';
import { wardenConfig } from '../config.js';
import {
  DEFAULT_REGION,
  S3_CLIENTS,
  S3_DOC_ANCHORS,
  S3_TOPICS,
  SAMPLE_BUCKET,
  SAMPLE_KEY,
  clientEndpoint,
  normalizeDomain,
  s3DocsUrl,
  s3Snippets,
  virtualHostEndpoint,
} from '../s3.js';

/** The base domains a tenant's credentials can use: the tenant's own first, then the shared ones, without repeats. */
export function availableDomains(tenantDomain, sharedDomains = []) {
  const seen = new Set();
  const domains = [];
  const add = (domain, source) => {
    const normalized = normalizeDomain(domain);
    if (!normalized || seen.has(normalized)) return;
    seen.add(normalized);
    domains.push({ domain: normalized, source });
  };
  add(tenantDomain, 'tenant');
  (sharedDomains || []).forEach((domain) => add(domain, 'shared'));
  return domains;
}

/** A link to a section of `docs/S3_API.md`. */
export function S3DocsLink({ anchor, children }) {
  const { repositoryUrl } = wardenConfig();
  return (
    <a href={s3DocsUrl(repositoryUrl, anchor)} target="_blank" rel="noreferrer">
      {children}
    </a>
  );
}

/** The endpoint list: path-style, then one virtual-hosted endpoint per base domain, each with its copy control. */
export function S3Endpoints({ s3Url, domains, bucket }) {
  const { t } = useTranslation();
  const pathStyle = clientEndpoint(s3Url, 'path');
  return (
    <dl className="detail-grid">
      <dt>{t('warden.s3.pathStyle')}</dt>
      <dd className="row">
        <code className="break-all">{`${pathStyle}/${bucket}`}</code>
        <CopyButton value={pathStyle} />
      </dd>
      {domains.length ? (
        domains.map(({ domain, source }) => {
          const endpoint = virtualHostEndpoint(s3Url, domain, bucket);
          return (
            <React.Fragment key={domain}>
              <dt>{t(source === 'tenant' ? 'warden.s3.virtualTenant' : 'warden.s3.virtualShared')}</dt>
              <dd className="row">
                <code className="break-all">{endpoint}</code>
                <CopyButton value={endpoint} />
              </dd>
            </React.Fragment>
          );
        })
      ) : (
        <>
          <dt>{t('warden.s3.virtualHosted')}</dt>
          <dd className="muted">{t('warden.s3.noBaseDomain')}</dd>
        </>
      )}
    </dl>
  );
}

/**
 * The connection details in a dialog, for a tenant row (its `s3BaseDomain`) or a credential row (its access key). A
 * system administrator's dialog also reads the shared base domains and the region from the settings; a read that
 * fails, or a caller who may not read settings, leaves the tenant's own domain and path-style.
 */
export function S3ConnectDialog({ api, allows, title, accessKey = '', tenantDomain = '', onClose }) {
  const { t } = useTranslation();
  const [s3Settings, setS3Settings] = useState(undefined);
  const globalAdmin = allows('globalAdmin');
  useEffect(() => {
    let cancelled = false;
    if (!globalAdmin) {
      setS3Settings(null);
      return undefined;
    }
    api
      .settings()
      .then((settings) => !cancelled && setS3Settings(settings?.dataPlane?.s3Protocol || null))
      .catch(() => !cancelled && setS3Settings(null));
    return () => {
      cancelled = true;
    };
  }, [api, globalAdmin]);
  return (
    <Modal
      open
      onClose={onClose}
      title={title}
      size="large"
      footer={
        <button type="button" className="button-secondary" onClick={onClose}>
          {t('warden.common.close')}
        </button>
      }
    >
      {s3Settings === undefined ? null : (
        <S3Connect
          idPrefix="s3-dialog"
          accessKey={accessKey}
          tenantDomain={tenantDomain}
          sharedDomains={s3Settings?.baseDomains || []}
          region={s3Settings?.regions?.[0] || DEFAULT_REGION}
        />
      )}
    </Modal>
  );
}

export default function S3Connect({ accessKey = '', tenantDomain = '', sharedDomains = [], region = DEFAULT_REGION, idPrefix = 's3-connect' }) {
  const { t } = useTranslation();
  const { s3Url } = wardenConfig();
  const domains = useMemo(() => availableDomains(tenantDomain, sharedDomains), [tenantDomain, sharedDomains]);
  const [form, setForm] = useState({ accessKey, region: region || DEFAULT_REGION, bucket: SAMPLE_BUCKET, key: SAMPLE_KEY, style: 'path', domain: '' });
  const [client, setClient] = useState(S3_CLIENTS[0]);

  const domain = form.domain || domains[0]?.domain || '';
  const style = form.style === 'virtual' && domain ? 'virtual' : 'path';
  const snippets = s3Snippets({ s3Url, style, baseDomain: domain, region: form.region, accessKey: form.accessKey.trim(), bucket: form.bucket.trim(), key: form.key.trim() });
  const update = (name) => (event) => setForm((previous) => ({ ...previous, [name]: event.target.value }));
  const id = (name) => `${idPrefix}-${name}`;

  return (
    <div className="stack">
      <S3Endpoints s3Url={s3Url} domains={domains} bucket={form.bucket.trim() || SAMPLE_BUCKET} />
      <p className="field-hint">
        {t('warden.s3.credentialHint')} <S3DocsLink anchor={S3_DOC_ANCHORS.throughWarden}>{t('warden.s3.docsLink')}</S3DocsLink>
      </p>

      <div className="form-grid">
        <div className="form-field">
          <label htmlFor={id('access-key')}>{t('warden.fields.accessKey')}</label>
          <input id={id('access-key')} className="mono" value={form.accessKey} placeholder={t('warden.s3.accessKeyPlaceholder')} autoComplete="off" onChange={update('accessKey')} />
        </div>
        <div className="form-field">
          <label htmlFor={id('region')}>{t('warden.fields.region')}</label>
          <input id={id('region')} className="mono" value={form.region} onChange={update('region')} />
        </div>
        <div className="form-field">
          <label htmlFor={id('bucket')}>{t('warden.s3.bucket')}</label>
          <input id={id('bucket')} className="mono" value={form.bucket} onChange={update('bucket')} />
        </div>
        <div className="form-field">
          <label htmlFor={id('key')}>{t('warden.s3.key')}</label>
          <input id={id('key')} className="mono" value={form.key} onChange={update('key')} />
        </div>
        <div className="form-field">
          <label htmlFor={id('style')}>{t('warden.s3.addressing')}</label>
          <select id={id('style')} value={style} onChange={update('style')}>
            <option value="path">{t('warden.s3.pathStyle')}</option>
            <option value="virtual" disabled={!domains.length}>
              {t('warden.s3.virtualHosted')}
            </option>
          </select>
        </div>
        {style === 'virtual' && domains.length > 1 ? (
          <div className="form-field">
            <label htmlFor={id('domain')}>{t('warden.s3.baseDomain')}</label>
            <select id={id('domain')} className="mono" value={domain} onChange={update('domain')}>
              {domains.map((entry) => (
                <option key={entry.domain} value={entry.domain}>
                  {entry.domain}
                </option>
              ))}
            </select>
          </div>
        ) : null}
      </div>
      {style === 'virtual' ? (
        <p className="field-hint">
          {t('warden.s3.virtualHint', { domain })} <S3DocsLink anchor={S3_DOC_ANCHORS.virtualHosted}>{t('warden.s3.docsLink')}</S3DocsLink>
        </p>
      ) : null}

      <div className="tabs" role="tablist" aria-label={t('warden.s3.clients')}>
        {S3_CLIENTS.map((name) => (
          <button key={name} type="button" role="tab" aria-selected={client === name} className={`tab${client === name ? ' is-active' : ''}`} onClick={() => setClient(name)}>
            {t(`warden.s3.client.${name}`)}
          </button>
        ))}
      </div>
      <div className="tab-panel" role="tabpanel">
        {S3_TOPICS.map((topic) => (
          <section key={topic} className="snippet">
            <div className="snippet-head">
              <h3 className="detail-heading">{t(`warden.s3.topic.${topic}`)}</h3>
              <CopyButton value={snippets[client][topic]} />
            </div>
            <pre className="value-pre">
              <code>{snippets[client][topic]}</code>
            </pre>
          </section>
        ))}
        <p className="field-hint">
          <S3DocsLink anchor={S3_DOC_ANCHORS.presigned}>{t('warden.s3.topic.presignedUrl')}</S3DocsLink>
          {' · '}
          <S3DocsLink anchor={S3_DOC_ANCHORS.postUploads}>{t('warden.s3.topic.presignedPost')}</S3DocsLink>
        </p>
      </div>
    </div>
  );
}
