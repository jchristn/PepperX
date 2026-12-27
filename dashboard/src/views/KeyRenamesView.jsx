/**
 * Renamed keys (F20, design/files/UX.md U13): the keys the 0.7.0 upgrade renamed so every key is also a valid file
 * path. Clients that still use an old key get 404, so the people who must fix client code need a list they can hand
 * over: this page, with a CSV download (`Accept: text/csv` on `GET /v1.0/admin/key-renames`).
 *
 * Two routes use it: File sharing > Renamed keys (`/files/key-renames`, filter by container and rule, `?container=`
 * and `?rule=` in the URL so other pages can link to a filtered list) and a container's own Renamed keys tab
 * (`/data/containers/:container/key-renames`), where the container is fixed. Server paging with continuation tokens.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import DataTable from '@components/DataTable.jsx';
import ActionMenu from '@components/ActionMenu.jsx';
import ContainerNameInput from '@components/ContainerNameInput.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import { copyToClipboard } from '@components/CopyButton.jsx';
import { Badge } from '@components/Badges.jsx';
import { DownloadIcon, RefreshIcon } from '@components/Icons.jsx';
import { PAGE_SIZES } from '@components/TablePagination.jsx';
import ContainerTabs from '@components/snapshots/ContainerTabs.jsx';
import { KEY_RENAME_RULES } from '@utils/api.js';
import { downloadBlob } from '@utils/chartExport.js';
import { containerTabPath } from '@utils/snapshots.js';
import { filesPath } from '@utils/files.js';
import { containerKeyRenamesPath, csvFileName, oldKeyOf, ruleLabel } from '@utils/keyRenames.js';

const LIST_HEADING = 'key-renames-list';

/** A key in monospace, left to right whatever the language; a key that was not text carries a (Binary) badge. */
function KeyText({ text, binary = false }) {
  const { t } = useTranslation();
  return (
    <span className="key-label">
      <span className="mono" dir="ltr">
        {text}
      </span>
      {binary ? (
        <>
          {' '}
          <Badge tone="info" title={t('keys.binaryHint')}>
            {t('keys.binary')}
          </Badge>
        </>
      ) : null}
    </span>
  );
}

export default function KeyRenamesView() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { container: routeContainer } = useParams();
  const [searchParams, setSearchParams] = useSearchParams();
  const { client, notify } = useApp();
  const formatters = useFormatters();

  const fixed = routeContainer !== undefined;
  const linkedRule = searchParams.get('rule') ?? '';
  const container = fixed ? routeContainer : searchParams.get('container') ?? '';
  const rule = KEY_RENAME_RULES.includes(linkedRule) ? linkedRule : '';

  const [containerDraft, setContainerDraft] = useState(container);
  const [pageSize, setPageSize] = useState(25);
  const [tokens, setTokens] = useState([null]);
  const [page, setPage] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [downloading, setDownloading] = useState(false);
  const [jsonTarget, setJsonTarget] = useState(null);

  const currentToken = tokens[tokens.length - 1];
  // Only the newest request may fill the table: a filter change can overtake a page still on its way.
  const requestRef = useRef(0);

  // A link or back and forward change the filter: the field follows, and paging starts again.
  useEffect(() => {
    setContainerDraft(container);
    setTokens([null]);
  }, [container, rule]);

  const load = useCallback(async () => {
    if (!client) return;
    const request = ++requestRef.current;
    setLoading(true);
    setError(null);
    try {
      const next = await client.listKeyRenames({
        container: container || undefined,
        rule: rule || undefined,
        maxResults: pageSize,
        continuationToken: currentToken ?? undefined,
      });
      if (request === requestRef.current) setPage(next);
    } catch (caught) {
      if (request !== requestRef.current) return;
      setError(caught);
      setPage(null);
    } finally {
      if (request === requestRef.current) setLoading(false);
    }
  }, [client, container, rule, pageSize, currentToken]);

  useEffect(() => {
    void load();
  }, [load]);

  const setFilter = (name, value) => {
    const next = new URLSearchParams(searchParams);
    if (value) next.set(name, value);
    else next.delete(name);
    setSearchParams(next, { replace: true });
  };

  const download = async () => {
    setDownloading(true);
    try {
      const csv = await client.exportKeyRenamesCsv({ container: container || undefined, rule: rule || undefined });
      downloadBlob(new Blob([csv], { type: 'text/csv;charset=utf-8' }), csvFileName(container || null));
    } catch (caught) {
      notify(t('keyRenames.downloadFailed', { error: caught.message }), 'danger');
    } finally {
      setDownloading(false);
    }
  };

  const copy = async (text) => {
    if (await copyToClipboard(text)) notify(t('common.copied'), 'success');
  };

  const containerOf = (item) => item.ContainerName || '';
  const openObject = (item) => navigate(`${containerTabPath(containerOf(item))}?key=${encodeURIComponent(item.NewKey)}`);

  const filtered = Boolean(rule) || (!fixed && Boolean(container));
  let emptyMessage = filtered ? t('keyRenames.noMatches') : t('keyRenames.empty');
  if (error) emptyMessage = t('keyRenames.loadFailed');

  const columns = [
    ...(fixed
      ? []
      : [
          {
            key: 'ContainerName',
            label: t('keyRenames.container'),
            render: (item) =>
              item.ContainerName ? (
                <Link to={containerKeyRenamesPath(item.ContainerName)} onClick={(event) => event.stopPropagation()}>
                  {item.ContainerName}
                </Link>
              ) : (
                <span className="muted" title={t('keyRenames.containerGone')}>
                  <span className="mono">{item.ContainerId}</span>
                </span>
              ),
          },
        ]),
    {
      key: 'OldKey',
      label: t('keyRenames.oldKey'),
      required: true,
      render: (item) => {
        const shown = oldKeyOf(item);
        return <KeyText text={shown.text} binary={shown.kind === 'binary'} />;
      },
    },
    { key: 'NewKey', label: t('keyRenames.newKey'), required: true, render: (item) => <KeyText text={item.NewKey} /> },
    { key: 'Rule', label: t('keyRenames.rule'), render: (item) => ruleLabel(t, item.Rule) },
    {
      key: 'RenamedUtc',
      label: t('keyRenames.renamed'),
      render: (item) => (item.RenamedUtc ? <span title={formatters.dateTime(item.RenamedUtc)}>{formatters.relative(item.RenamedUtc)}</span> : null),
    },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (item) => (
        <ActionMenu
          label={t('keyRenames.actionsFor', { key: item.NewKey })}
          items={[
            { key: 'copy-old', label: t('keyRenames.copyOld'), onClick: () => void copy(oldKeyOf(item).text) },
            { key: 'copy-new', label: t('keyRenames.copyNew'), onClick: () => void copy(item.NewKey) },
            {
              key: 'open',
              label: t('keyRenames.openObject'),
              onClick: () => openObject(item),
              disabled: !item.ContainerName,
              reason: item.ContainerName ? undefined : t('keyRenames.containerGone'),
            },
            {
              key: 'files',
              label: t('files.openInFiles'),
              onClick: () => navigate(filesPath(containerOf(item), item.NewKey)),
              disabled: !item.ContainerName,
              reason: item.ContainerName ? undefined : t('keyRenames.containerGone'),
            },
            { key: 'json', label: t('common.viewJson'), onClick: () => setJsonTarget(item) },
          ]}
        />
      ),
    },
  ];

  return (
    <div className="page">
      <PageHeader
        breadcrumb={fixed ? <Link to="/data/containers">{t('nav.containers')}</Link> : t('nav.files')}
        title={fixed ? t('keyRenames.containerTitle', { container }) : t('keyRenames.title')}
        subtitle={t('keyRenames.subtitle')}
        actions={
          <>
            <button type="button" className="button-secondary" onClick={() => void load()} disabled={loading}>
              <RefreshIcon size={16} />
              {t('common.refresh')}
            </button>
            <button type="button" className="button-primary" onClick={() => void download()} disabled={downloading || !client}>
              <DownloadIcon size={16} />
              {t('keyRenames.download')}
            </button>
          </>
        }
      />
      {fixed ? <ContainerTabs container={container} showKeyRenames /> : null}

      <p className="field-hint">{t('keyRenames.explain')}</p>

      <ErrorBanner error={error} onRetry={() => void load()} />

      <Card
        title={t('keyRenames.title')}
        titleId={LIST_HEADING}
        actions={
          <div className="inline-filters">
            {fixed ? null : (
              <label htmlFor="key-renames-filter-container">
                <span>{t('keyRenames.container')}</span>
                <ContainerNameInput
                  id="key-renames-filter-container"
                  aria-label={t('keyRenames.container')}
                  placeholder={t('keyRenames.any')}
                  value={containerDraft}
                  onChange={setContainerDraft}
                  onCommit={(name) => {
                    if (name !== container) setFilter('container', name);
                  }}
                />
              </label>
            )}
            <label htmlFor="key-renames-filter-rule">
              <span>{t('keyRenames.rule')}</span>
              <select id="key-renames-filter-rule" value={rule} onChange={(event) => setFilter('rule', event.target.value)}>
                <option value="">{t('keyRenames.any')}</option>
                {KEY_RENAME_RULES.map((value) => (
                  <option key={value} value={value}>
                    {ruleLabel(t, value)}
                  </option>
                ))}
              </select>
            </label>
            <label htmlFor="key-renames-page-size">
              <span>{t('query.pageSize')}</span>
              <select
                id="key-renames-page-size"
                value={pageSize}
                onChange={(event) => {
                  setPageSize(Number(event.target.value));
                  setTokens([null]);
                }}
              >
                {PAGE_SIZES.map((size) => (
                  <option key={size} value={size}>
                    {size}
                  </option>
                ))}
              </select>
            </label>
          </div>
        }
      >
        <DataTable
          columnsKey={fixed ? 'container-key-renames' : 'key-renames'}
          columns={columns}
          items={page?.items ?? []}
          loading={loading && !page}
          emptyMessage={emptyMessage}
          rowId={(item) => item.Id}
          onRowClick={(item) => setJsonTarget(item)}
        />
        <div className="table-pagination">
          <span className="table-pagination-summary">{page ? t('keyRenames.total', { count: page.totalCount }) : null}</span>
          <div className="table-pagination-controls">
            <button type="button" className="button-secondary" disabled={loading || tokens.length <= 1} onClick={() => setTokens((previous) => previous.slice(0, -1))}>
              {t('query.previous')}
            </button>
            <button
              type="button"
              className="button-secondary"
              disabled={loading || !page || page.endOfResults || !page.continuationToken}
              onClick={() => setTokens((previous) => [...previous, page.continuationToken])}
            >
              {t('query.next')}
            </button>
          </div>
        </div>
      </Card>

      <JsonViewerModal open={Boolean(jsonTarget)} onClose={() => setJsonTarget(null)} type={t('keyRenames.renamedKey')} id={jsonTarget?.Id} value={jsonTarget} />
    </div>
  );
}
