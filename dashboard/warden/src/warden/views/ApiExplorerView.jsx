/**
 * API Explorer (W16.5): every operation in Warden's own OpenAPI document (`/openapi.json` on the management port,
 * exists), with path and query fields, a JSON body, an execute button that carries the session token, the
 * response, and a copyable curl command. Methods that change state ask first.
 */

import React, { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { MethodBadge, StatusBadge } from '@components/Badges.jsx';
import BodyViewer from '@components/BodyViewer.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import CopyButton from '@components/CopyButton.jsx';
import { LoadingState } from '@components/EmptyState.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import { toOperations } from '@views/ApiExplorerView.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { useAuth } from '../auth/AuthContext.jsx';
import { FailureState } from '../components/UnavailableState.jsx';

/** Fill `{name}` path segments, leaving any not yet typed as written so the curl preview stays readable. */
export function previewPath(template, values = {}) {
  return template.replace(/\{([^}]+)\}/g, (whole, name) => (String(values[name] ?? '').trim() ? encodeURIComponent(String(values[name]).trim()) : whole));
}

const CHANGES_STATE = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);

/** Quote one shell word for a POSIX shell. */
const shellQuote = (value) => `'${String(value).replace(/'/g, `'\\''`)}'`;

/** A curl command for a request. The token is a placeholder unless `includeToken` is set. */
export function curlFor({ baseUrl, method, path, query = {}, body = '', token = null, includeToken = false }) {
  const search = new URLSearchParams(Object.entries(query).filter(([, value]) => value !== '' && value !== undefined)).toString();
  const parts = ['curl', '-X', method, shellQuote(`${baseUrl}${path}${search ? `?${search}` : ''}`)];
  if (token || !includeToken) parts.push('-H', shellQuote(`Authorization: Bearer ${includeToken && token ? token : '$WARDEN_TOKEN'}`));
  if (body && body.trim()) parts.push('-H', shellQuote('Content-Type: application/json'), '--data', shellQuote(body));
  return parts.join(' ');
}

export default function ApiExplorerView() {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { api, managementUrl } = useAuth();
  const [spec, setSpec] = useState(null);
  const [specError, setSpecError] = useState(null);
  const [filter, setFilter] = useState('');
  const [selectedId, setSelectedId] = useState(null);
  const [pathValues, setPathValues] = useState({});
  const [queryValues, setQueryValues] = useState({});
  const [body, setBody] = useState('');
  const [running, setRunning] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const [result, setResult] = useState(null);

  useEffect(() => {
    let alive = true;
    api
      .openApi()
      .then((document) => alive && setSpec(document))
      .catch((error) => alive && setSpecError(error));
    return () => {
      alive = false;
    };
  }, [api]);

  const operations = useMemo(() => toOperations(spec), [spec]);
  const visible = operations.filter((operation) => !filter || `${operation.method} ${operation.path} ${operation.summary}`.toLowerCase().includes(filter.toLowerCase()));
  const selected = operations.find((operation) => operation.id === selectedId) ?? null;
  const pathNames = selected ? [...selected.path.matchAll(/\{([^}]+)\}/g)].map((match) => match[1]) : [];
  const queryNames = selected ? selected.parameters.filter((parameter) => parameter.in === 'query').map((parameter) => parameter.name) : [];
  const resolvedPath = selected ? previewPath(selected.path, pathValues) : '';
  const missingPath = pathNames.some((name) => !String(pathValues[name] ?? '').trim());

  const choose = (operation) => {
    setSelectedId(operation.id);
    setPathValues({});
    setQueryValues({});
    setBody(operation.hasBody ? '{\n  \n}' : '');
    setResult(null);
  };

  const execute = async () => {
    setConfirming(false);
    setRunning(true);
    const started = performance.now();
    try {
      const query = Object.fromEntries(Object.entries(queryValues).filter(([, value]) => value !== ''));
      const response = await api.executeRaw({ method: selected.method, path: resolvedPath, query, body: selected.hasBody ? body : undefined });
      const text = await response.text();
      const headers = {};
      response.headers.forEach((value, name) => {
        headers[name] = value;
      });
      setResult({ status: response.status, headers, body: text, contentType: response.headers.get('content-type') || '', ms: performance.now() - started });
    } catch (error) {
      setResult({ error });
    } finally {
      setRunning(false);
    }
  };

  const curl = selected ? curlFor({ baseUrl: managementUrl, method: selected.method, path: resolvedPath, query: queryValues, body: selected.hasBody ? body : '' }) : '';

  return (
    <div className="page">
      <PageHeader title={t('warden.nav.explorer')} subtitle={t('warden.pages.explorer.summary')} />
      {specError ? <FailureState error={specError} /> : null}
      {!spec && !specError ? <LoadingState /> : null}
      {spec ? (
        <div className="explorer-layout">
          <Card title={t('warden.explorer.operations', { count: operations.length })}>
            <label className="visually-hidden" htmlFor="explorer-filter">
              {t('warden.explorer.filter')}
            </label>
            <input id="explorer-filter" type="search" value={filter} placeholder={t('warden.explorer.filter')} onChange={(event) => setFilter(event.target.value)} />
            <ul className="explorer-list">
              {visible.map((operation) => (
                <li key={operation.id}>
                  <button type="button" className={`explorer-operation${operation.id === selectedId ? ' is-active' : ''}`} onClick={() => choose(operation)}>
                    <MethodBadge method={operation.method} />
                    <span className="mono">{operation.path}</span>
                  </button>
                </li>
              ))}
            </ul>
          </Card>

          <div className="stack">
            {!selected ? (
              <Card>
                <p className="muted">{t('warden.explorer.pick')}</p>
              </Card>
            ) : (
              <Card
                title={
                  <span className="row">
                    <MethodBadge method={selected.method} />
                    <span className="mono">{selected.path}</span>
                  </span>
                }
                help={selected.summary || null}
              >
                <div className="stack">
                  {pathNames.map((name) => (
                    <div className="form-field" key={`path-${name}`}>
                      <label htmlFor={`path-${name}`}>
                        {name} <span className="warden-required">{t('warden.explorer.pathParameter')}</span>
                      </label>
                      <input id={`path-${name}`} className="mono" value={pathValues[name] ?? ''} onChange={(event) => setPathValues({ ...pathValues, [name]: event.target.value })} />
                    </div>
                  ))}
                  {queryNames.map((name) => (
                    <div className="form-field" key={`query-${name}`}>
                      <label htmlFor={`query-${name}`}>{name}</label>
                      <input id={`query-${name}`} className="mono" value={queryValues[name] ?? ''} onChange={(event) => setQueryValues({ ...queryValues, [name]: event.target.value })} />
                    </div>
                  ))}
                  {selected.hasBody ? (
                    <div className="form-field">
                      <label htmlFor="explorer-body">{t('warden.explorer.body')}</label>
                      <textarea id="explorer-body" className="mono" rows={8} value={body} onChange={(event) => setBody(event.target.value)} />
                    </div>
                  ) : null}
                  <div className="row">
                    <button
                      type="button"
                      className="button-primary"
                      disabled={running || missingPath}
                      onClick={() => (CHANGES_STATE.has(selected.method) ? setConfirming(true) : void execute())}
                    >
                      {running ? t('warden.explorer.running') : t('warden.explorer.execute')}
                    </button>
                    <CopyButton value={curl} title={t('warden.explorer.copyCurl')} />
                    <span className="muted text-sm">{t('warden.explorer.copyCurl')}</span>
                  </div>
                  <pre className="code-block mono break-all">{curl}</pre>
                </div>
              </Card>
            )}

            {result ? (
              <Card
                title={t('warden.explorer.response')}
                actions={
                  result.status !== undefined ? (
                    <span className="row">
                      <StatusBadge status={result.status} />
                      <span className="muted text-sm">{formatters.latency(result.ms)}</span>
                    </span>
                  ) : null
                }
              >
                {result.error ? (
                  <FailureState error={result.error} />
                ) : (
                  <div className="stack">
                    <BodyViewer body={result.body} contentType={result.contentType} emptyMessage={t('warden.requests.noBody')} maxHeight={420} />
                    <dl className="detail-grid is-compact">
                      {Object.entries(result.headers).map(([name, value]) => (
                        <React.Fragment key={name}>
                          <dt className="mono">{name}</dt>
                          <dd className="mono break-all">{value}</dd>
                        </React.Fragment>
                      ))}
                    </dl>
                  </div>
                )}
              </Card>
            ) : null}
          </div>
        </div>
      ) : null}

      <ConfirmModal
        open={confirming}
        danger={selected?.method === 'DELETE'}
        title={t('warden.explorer.confirmTitle')}
        message={t('warden.explorer.confirmMessage', { method: selected?.method || '', path: resolvedPath })}
        confirmLabel={t('warden.explorer.execute')}
        onCancel={() => setConfirming(false)}
        onConfirm={() => void execute()}
      />
    </div>
  );
}
