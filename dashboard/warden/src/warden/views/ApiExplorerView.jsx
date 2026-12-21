/**
 * API Explorer (W16.5): every operation in Warden's own OpenAPI document (`/openapi.json` on the management port),
 * in a full-width dropdown at the top; beneath it the request (path and query fields, a JSON body, an execute button
 * that carries the session token, and a copyable curl command); beneath that the response, in Headers and Body tabs.
 * Methods that change state ask first.
 */

import React, { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { MethodBadge, StatusBadge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import CopyButton from '@components/CopyButton.jsx';
import { LoadingState } from '@components/EmptyState.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import ResponseTabs from '@components/ResponseTabs.jsx';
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
  // Grouped by tag for the dropdown's optgroups; `operations` is already sorted by tag, then path.
  const groups = useMemo(() => {
    const byTag = new Map();
    for (const operation of operations) {
      if (!byTag.has(operation.tag)) byTag.set(operation.tag, []);
      byTag.get(operation.tag).push(operation);
    }
    return Array.from(byTag, ([tag, ops]) => ({ tag, ops }));
  }, [operations]);
  const selected = operations.find((operation) => operation.id === selectedId) ?? null;
  const pathNames = selected ? [...selected.path.matchAll(/\{([^}]+)\}/g)].map((match) => match[1]) : [];
  const queryParams = selected ? selected.parameters.filter((parameter) => parameter.in === 'query') : [];
  const resolvedPath = selected ? previewPath(selected.path, pathValues) : '';
  const missingPath = pathNames.some((name) => !String(pathValues[name] ?? '').trim());

  const choose = (operation) => {
    if (!operation) {
      setSelectedId(null);
      setResult(null);
      return;
    }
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
      setResult({ id: performance.now(), status: response.status, headers, body: text, contentType: response.headers.get('content-type') || '', ms: performance.now() - started });
    } catch (error) {
      setResult({ id: performance.now(), error });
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
        <>
          <Card title={t('warden.explorer.operations', { count: operations.length })}>
            <div className="explorer-operation-picker">
              <select
                id="explorer-operation"
                className="explorer-operation-select"
                value={selectedId ?? ''}
                aria-label={t('warden.explorer.operation')}
                onChange={(event) => choose(operations.find((operation) => operation.id === event.target.value))}
              >
                <option value="">{t('warden.explorer.pick')}</option>
                {groups.map((group) => (
                  <optgroup key={group.tag} label={group.tag}>
                    {group.ops.map((operation) => (
                      <option key={operation.id} value={operation.id}>
                        {operation.method} {operation.path}
                      </option>
                    ))}
                  </optgroup>
                ))}
              </select>
            </div>
          </Card>

          {selected ? (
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
                {pathNames.length || queryParams.length ? (
                  <div className="explorer-param-grid">
                    {pathNames.map((name) => (
                      <div className="explorer-param" key={`path-${name}`}>
                        <label htmlFor={`path-${name}`} className="explorer-param-label" title={t('warden.explorer.pathParameter')}>
                          <span className="mono">{name}</span>
                          <span className="explorer-param-required" aria-hidden="true">
                            *
                          </span>
                        </label>
                        <input id={`path-${name}`} className="mono" value={pathValues[name] ?? ''} onChange={(event) => setPathValues({ ...pathValues, [name]: event.target.value })} />
                        <div className="explorer-param-hint">{t('warden.explorer.pathParameter')}</div>
                      </div>
                    ))}
                    {queryParams.map((parameter) => {
                      const description = String(parameter.description || '').trim();
                      return (
                        <div className="explorer-param" key={`query-${parameter.name}`}>
                          <label htmlFor={`query-${parameter.name}`} className="explorer-param-label" title={description || parameter.name}>
                            <span className="mono">{parameter.name}</span>
                            {parameter.required ? (
                              <span className="explorer-param-required" aria-hidden="true">
                                *
                              </span>
                            ) : null}
                          </label>
                          <input
                            id={`query-${parameter.name}`}
                            className="mono"
                            placeholder={parameter.schema?.type || ''}
                            value={queryValues[parameter.name] ?? ''}
                            onChange={(event) => setQueryValues({ ...queryValues, [parameter.name]: event.target.value })}
                          />
                          {description ? (
                            <div className="explorer-param-hint" title={description}>
                              {description}
                            </div>
                          ) : null}
                        </div>
                      );
                    })}
                  </div>
                ) : null}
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
                </div>
                <div className="copy-block">
                  <CopyButton value={curl} title={t('warden.explorer.copyCurl')} />
                  <pre className="code-block mono break-all explorer-curl">{curl}</pre>
                </div>
              </div>
            </Card>
          ) : null}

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
                <ResponseTabs
                  key={result.id}
                  headers={result.headers}
                  body={result.body}
                  contentType={result.contentType}
                  emptyBody={t('warden.requests.noBody')}
                  maxHeight={420}
                  idPrefix="explorer-response"
                />
              )}
            </Card>
          ) : null}
        </>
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
