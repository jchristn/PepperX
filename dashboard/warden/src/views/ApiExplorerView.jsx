/**
 * Run any endpoint on the connected node and inspect the exact response.
 *
 * Operations come from the node's own `/openapi.json` rather than a hardcoded list, so the explorer
 * cannot drift out of step with the server it is pointed at. Destructive verbs ask for confirmation
 * first; this is a live node, not a sandbox.
 */

import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import ConfirmModal from '@components/ConfirmModal.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import CopyButton from '@components/CopyButton.jsx';
import BodyViewer, { formatBody } from '@components/BodyViewer.jsx';
import { LoadingState } from '@components/EmptyState.jsx';
import { Field } from '@components/FilterBar.jsx';
import { MethodBadge, StatusBadge } from '@components/Badges.jsx';
import { PlayIcon } from '@components/Icons.jsx';
import { applyAuth, isAuthActive, loadAuth, saveAuth } from '@utils/explorerAuth.js';

const DESTRUCTIVE = new Set(['DELETE', 'PUT', 'POST', 'PATCH']);
const METHOD_ORDER = ['get', 'head', 'post', 'put', 'patch', 'delete'];

/** The dropdown value that switches a container parameter to a typed name. */
export const CUSTOM_CONTAINER = '\u0000custom';

/**
 * Starting bodies for the v0.2.0 routes, so the explorer shows a working request for the command
 * interface, memory, settings, and backups instead of an empty box.
 */
export const EXAMPLE_BODIES = {
  'POST /v1.0/containers/{container}/command': { Command: 'HSET', Arguments: ['field', 'value'] },
  'POST /v1.0/containers/{container}/transaction': {
    Commands: [
      { Key: 'counter', Command: 'INCR', Arguments: [] },
      { Key: 'counter', Command: 'GET', Arguments: [] },
    ],
  },
  'PUT /v1.0/admin/memory': { EvictionPolicy: 'allkeys-lru' },
  'PUT /v1.0/admin/settings': { RespNotifyKeyspaceEvents: 'KEA' },
  'POST /v1.0/backups': { Name: 'nightly', Container: null, RetentionDays: 7 },
  'POST /v1.0/backups/{id}/restore': { TargetContainer: null, ClearTarget: false },
};

/** The example body for an operation as editable JSON text, or an empty string. */
export function exampleBody(operation) {
  if (!operation) return '';
  const example = EXAMPLE_BODIES[`${operation.method} ${operation.path}`];
  return example ? JSON.stringify(example, null, 2) : '';
}

/** Flatten an OpenAPI paths object into a sorted operation list. */
export function toOperations(spec) {
  const operations = [];
  for (const [path, pathItem] of Object.entries(spec?.paths ?? {})) {
    for (const method of METHOD_ORDER) {
      const operation = pathItem?.[method];
      if (!operation) continue;

      operations.push({
        id: `${method}:${path}`,
        method: method.toUpperCase(),
        path,
        summary: operation.summary || operation.description || '',
        tag: operation.tags?.[0] ?? 'Other',
        parameters: operation.parameters ?? [],
        hasBody: Boolean(operation.requestBody),
      });
    }
  }
  return operations.sort((a, b) => a.tag.localeCompare(b.tag) || a.path.localeCompare(b.path));
}

export default function ApiExplorerView() {
  const { t } = useTranslation();
  const { client, endpoint } = useApp();
  const formatters = useFormatters();

  const [spec, setSpec] = useState(null);
  const [loading, setLoading] = useState(true);
  const [specError, setSpecError] = useState(null);

  const [selectedId, setSelectedId] = useState(null);
  const [pathValues, setPathValues] = useState({});
  const [queryValues, setQueryValues] = useState({});
  const [headerText, setHeaderText] = useState('');
  const [bodyText, setBodyText] = useState('');

  const [result, setResult] = useState(null);
  const [running, setRunning] = useState(false);
  const [confirmOpen, setConfirmOpen] = useState(false);
  const [responseTab, setResponseTab] = useState('body');

  const [auth, setAuth] = useState(() => loadAuth());
  const [containers, setContainers] = useState([]);
  const [customParams, setCustomParams] = useState({});

  const updateAuth = (changes) => {
    const next = { ...auth, ...changes };
    setAuth(next);
    saveAuth(next);
  };

  const loadContainers = useCallback(() => {
    if (!client) return;
    client
      .enumerateContainers({ pageSize: 1000 })
      .then((page) => setContainers(page.items.map((item) => item.Name).filter(Boolean).sort()))
      .catch(() => setContainers([]));
  }, [client]);

  useEffect(() => {
    if (!client) return;
    setLoading(true);
    client
      .openApiSpec()
      .then((document) => {
        setSpec(document);
        setSpecError(null);
      })
      .catch((caught) => setSpecError(caught))
      .finally(() => setLoading(false));
  }, [client]);

  const operations = useMemo(() => toOperations(spec), [spec]);
  const selected = operations.find((operation) => operation.id === selectedId) ?? null;

  // Grouped by tag for the dropdown's optgroups. `operations` is already sorted by tag then path.
  const groups = useMemo(() => {
    const byTag = new Map();
    for (const operation of operations) {
      if (!byTag.has(operation.tag)) byTag.set(operation.tag, []);
      byTag.get(operation.tag).push(operation);
    }
    return Array.from(byTag, ([tag, ops]) => ({ tag, ops }));
  }, [operations]);

  const selectOperation = useCallback((operation) => {
    setSelectedId(operation?.id ?? null);
    setPathValues({});
    setCustomParams({});
    setQueryValues({});
    setBodyText(exampleBody(operation));
    setResult(null);
    setResponseTab('body');
    // Refreshed on every selection, so a container created a moment ago is in the dropdown.
    if (operation?.path.includes('{container}')) loadContainers();
  }, [loadContainers]);

  const resolvedPath = selected
    ? selected.path.replace(/\{([^}]+)\}/g, (match, name) => encodeURIComponent(pathValues[name] ?? match))
    : '';

  const parsedHeaders = useMemo(() => {
    const headers = {};
    for (const line of headerText.split('\n')) {
      const index = line.indexOf(':');
      if (index <= 0) continue;
      headers[line.slice(0, index).trim()] = line.slice(index + 1).trim();
    }
    return headers;
  }, [headerText]);

  const execute = async () => {
    if (!selected) return;

    setConfirmOpen(false);
    setRunning(true);
    const started = performance.now();
    try {
      // Headers typed in the Headers box, and query values, win over the credential.
      const withAuth = applyAuth(auth, parsedHeaders, queryValues);
      const response = await client.executeExplorer({
        method: selected.method,
        path: resolvedPath,
        query: withAuth.query,
        headers: withAuth.headers,
        body: bodyText.trim() || undefined,
      });

      const text = await response.text();
      setResult({
        status: response.status,
        durationMs: performance.now() - started,
        headers: Object.fromEntries(response.headers.entries()),
        body: text,
      });
    } catch (caught) {
      setResult({ status: 0, durationMs: performance.now() - started, headers: {}, body: caught.message });
    } finally {
      setRunning(false);
      // Land on the Body tab for each new response; it is what a caller looks at first.
      setResponseTab('body');
    }
  };

  if (loading) return <LoadingState />;

  if (specError) {
    return (
      <div className="page">
        <PageHeader title={t('explorer.title')} subtitle={t('explorer.subtitle')} />
        <Card>
          <p className="card-padded">{t('explorer.specMissing')}</p>
        </Card>
      </div>
    );
  }

  const pathParams = selected?.parameters.filter((parameter) => parameter.in === 'path') ?? [];
  const queryParams = selected?.parameters.filter((parameter) => parameter.in === 'query') ?? [];

  return (
    <div className="page">
      <PageHeader title={t('explorer.title')} subtitle={t('explorer.subtitle')} />

      <Card title={t('explorer.operations')}>
        <div className="explorer-operation-picker">
          <select
            className="explorer-operation-select"
            value={selectedId ?? ''}
            onChange={(event) => selectOperation(operations.find((operation) => operation.id === event.target.value))}
            aria-label={t('explorer.operations')}
          >
            <option value="">{t('explorer.selectOperation')}</option>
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

      <Card
        title={t('explorer.auth.title')}
        help={t('explorer.auth.help')}
        actions={isAuthActive(auth) ? <span className="badge badge-success">{t('explorer.auth.active')}</span> : null}
      >
        <div className="explorer-auth">
          <Field id="explorer-auth-type" label={t('explorer.auth.type')}>
            <select id="explorer-auth-type" value={auth.type} onChange={(event) => updateAuth({ type: event.target.value })}>
              <option value="none">{t('explorer.auth.none')}</option>
              <option value="bearer">{t('explorer.auth.bearer')}</option>
              <option value="basic">{t('explorer.auth.basic')}</option>
              <option value="apiKeyHeader">{t('explorer.auth.apiKeyHeader')}</option>
              <option value="apiKeyQuery">{t('explorer.auth.apiKeyQuery')}</option>
            </select>
          </Field>

          {auth.type === 'bearer' ? (
            <Field id="explorer-auth-token" label={t('explorer.auth.token')}>
              <input
                id="explorer-auth-token"
                type="password"
                autoComplete="off"
                spellCheck={false}
                value={auth.token}
                onChange={(event) => updateAuth({ token: event.target.value })}
              />
            </Field>
          ) : null}

          {auth.type === 'basic' ? (
            <>
              <Field id="explorer-auth-username" label={t('explorer.auth.username')}>
                <input
                  id="explorer-auth-username"
                  type="text"
                  autoComplete="off"
                  spellCheck={false}
                  value={auth.username}
                  onChange={(event) => updateAuth({ username: event.target.value })}
                />
              </Field>
              <Field id="explorer-auth-password" label={t('explorer.auth.password')}>
                <input
                  id="explorer-auth-password"
                  type="password"
                  autoComplete="off"
                  value={auth.password}
                  onChange={(event) => updateAuth({ password: event.target.value })}
                />
              </Field>
            </>
          ) : null}

          {auth.type === 'apiKeyHeader' || auth.type === 'apiKeyQuery' ? (
            <>
              <Field
                id="explorer-auth-key-name"
                label={auth.type === 'apiKeyHeader' ? t('explorer.auth.headerName') : t('explorer.auth.queryName')}
              >
                <input
                  id="explorer-auth-key-name"
                  type="text"
                  autoComplete="off"
                  spellCheck={false}
                  value={auth.keyName}
                  onChange={(event) => updateAuth({ keyName: event.target.value })}
                />
              </Field>
              <Field id="explorer-auth-key-value" label={t('explorer.auth.keyValue')}>
                <input
                  id="explorer-auth-key-value"
                  type="password"
                  autoComplete="off"
                  spellCheck={false}
                  value={auth.keyValue}
                  onChange={(event) => updateAuth({ keyValue: event.target.value })}
                />
              </Field>
            </>
          ) : null}
        </div>
        {auth.type !== 'none' ? <p className="field-hint explorer-auth-note">{t('explorer.auth.stored')}</p> : null}
      </Card>

      {!selected ? null : (
        <>
          <Card
            title={
              <span className="row">
                <MethodBadge method={selected.method} />
                <span className="mono">{selected.path}</span>
              </span>
            }
            help={selected.summary || null}
            actions={
              <button
                type="button"
                className="button-primary"
                disabled={running}
                onClick={() => (DESTRUCTIVE.has(selected.method) ? setConfirmOpen(true) : void execute())}
              >
                <PlayIcon size={14} />
                {running ? t('explorer.executing') : t('explorer.execute')}
              </button>
            }
          >
            {pathParams.length > 0 ? (
              <>
                <h3 className="detail-heading">{t('explorer.pathParams')}</h3>
                {pathParams.map((parameter) =>
                  parameter.name === 'container' && !customParams.container ? (
                    <Field key={parameter.name} id={`path-${parameter.name}`} label={parameter.name} hint={parameter.description}>
                      <select
                        id={`path-${parameter.name}`}
                        value={pathValues.container ?? ''}
                        onChange={(event) => {
                          if (event.target.value === CUSTOM_CONTAINER) {
                            setCustomParams({ ...customParams, container: true });
                            setPathValues({ ...pathValues, container: '' });
                          } else {
                            setPathValues({ ...pathValues, container: event.target.value });
                          }
                        }}
                      >
                        <option value="">{t('explorer.selectContainer')}</option>
                        {containers.map((name) => (
                          <option key={name} value={name}>
                            {name}
                          </option>
                        ))}
                        <option value={CUSTOM_CONTAINER}>{t('explorer.enterContainer')}</option>
                      </select>
                    </Field>
                  ) : (
                    <Field key={parameter.name} id={`path-${parameter.name}`} label={parameter.name} hint={parameter.description}>
                      <div className="row explorer-param-row">
                        <input
                          id={`path-${parameter.name}`}
                          type="text"
                          spellCheck={false}
                          value={pathValues[parameter.name] ?? ''}
                          onChange={(event) => setPathValues({ ...pathValues, [parameter.name]: event.target.value })}
                        />
                        {parameter.name === 'container' ? (
                          <button
                            type="button"
                            className="button-secondary"
                            onClick={() => {
                              setCustomParams({ ...customParams, container: false });
                              setPathValues({ ...pathValues, container: '' });
                            }}
                          >
                            {t('explorer.pickContainer')}
                          </button>
                        ) : null}
                      </div>
                    </Field>
                  ),
                )}
              </>
            ) : null}

            {queryParams.length > 0 ? (
              <>
                <h3 className="detail-heading">{t('explorer.queryParams')}</h3>
                {queryParams.map((parameter) => (
                  <Field key={parameter.name} id={`query-${parameter.name}`} label={parameter.name} hint={parameter.description}>
                    <input
                      id={`query-${parameter.name}`}
                      type="text"
                      spellCheck={false}
                      value={queryValues[parameter.name] ?? ''}
                      onChange={(event) => setQueryValues({ ...queryValues, [parameter.name]: event.target.value })}
                    />
                  </Field>
                ))}
              </>
            ) : null}

            <Field id="explorer-headers" label={t('explorer.headers')} hint="Name: value, one per line">
              <textarea
                id="explorer-headers"
                rows={3}
                value={headerText}
                spellCheck={false}
                onChange={(event) => setHeaderText(event.target.value)}
              />
            </Field>

            {selected.hasBody ? (
              <Field id="explorer-body" label={t('explorer.body')}>
                <div className="body-viewer-toolbar">
                  <button
                    type="button"
                    className="body-viewer-toggle"
                    disabled={!bodyText.trim()}
                    onClick={() => setBodyText(formatBody(bodyText))}
                  >
                    {t('common.prettyPrint')}
                  </button>
                </div>
                <textarea
                  id="explorer-body"
                  rows={8}
                  value={bodyText}
                  spellCheck={false}
                  onChange={(event) => setBodyText(event.target.value)}
                />
              </Field>
            ) : null}

            <div className="explorer-url">
              <span className="field-hint">{t('explorer.resolvedUrl')}</span>
              <code className="break-all">{endpoint + resolvedPath}</code>
              <CopyButton value={endpoint + resolvedPath} />
            </div>
          </Card>

          {result ? (
            <Card
              title={t('explorer.response')}
              actions={
                <span className="row">
                  <StatusBadge status={result.status || '-'} />
                  <span className="muted">{formatters.duration(result.durationMs)}</span>
                </span>
              }
            >
              <div className="tabs" role="tablist">
                {[
                  ['body', t('explorer.responseBody')],
                  ['headers', t('explorer.responseHeaders')],
                  ['metadata', t('explorer.responseMetadata')],
                ].map(([id, label]) => (
                  <button
                    key={id}
                    type="button"
                    role="tab"
                    aria-selected={responseTab === id}
                    className={`tab${responseTab === id ? ' is-active' : ''}`}
                    onClick={() => setResponseTab(id)}
                  >
                    {label}
                  </button>
                ))}
              </div>

              <div className="tab-panel">
                {responseTab === 'body' ? (
                  result.body ? (
                    <BodyViewer
                      body={result.body}
                      contentType={result.headers['content-type'] || ''}
                      maxHeight="460px"
                      emptyMessage={t('requests.noBody')}
                    />
                  ) : (
                    <p className="muted">{t('requests.noBody')}</p>
                  )
                ) : null}

                {responseTab === 'headers' ? (
                  Object.keys(result.headers).length ? (
                    <dl className="detail-grid is-compact">
                      {Object.entries(result.headers).map(([key, value]) => (
                        <React.Fragment key={key}>
                          <dt>{key}</dt>
                          <dd className="mono">{value}</dd>
                        </React.Fragment>
                      ))}
                    </dl>
                  ) : (
                    <p className="muted">{t('common.none')}</p>
                  )
                ) : null}

                {responseTab === 'metadata' ? (
                  <dl className="detail-grid">
                    <dt>{t('requests.status')}</dt>
                    <dd>
                      <StatusBadge status={result.status || '-'} />
                    </dd>
                    <dt>{t('explorer.responseTime')}</dt>
                    <dd>{formatters.duration(result.durationMs)}</dd>
                    <dt>{t('objects.contentType')}</dt>
                    <dd className="mono">{result.headers['content-type'] || '-'}</dd>
                    <dt>{t('objects.size')}</dt>
                    <dd>{formatters.bytes(new Blob([result.body ?? '']).size)}</dd>
                  </dl>
                ) : null}
              </div>
            </Card>
          ) : null}
        </>
      )}

      <ConfirmModal
        open={confirmOpen}
        danger
        title={t('explorer.execute')}
        message={selected ? t('explorer.destructiveConfirm', { method: selected.method, path: resolvedPath }) : ''}
        confirmLabel={t('explorer.execute')}
        onConfirm={execute}
        onCancel={() => setConfirmOpen(false)}
      />
    </div>
  );
}
