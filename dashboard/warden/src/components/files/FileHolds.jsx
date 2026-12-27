/**
 * Open files and locks (archive/FILE_PROTOCOLS_PLAN.md FP16.6): the files that NFS and SMB clients have open and the byte ranges
 * they lock, the oldest first, with the release of one or of everything a client holds. Filters (kind, protocol,
 * container) live in the query string. The page around it says where the list comes from: this file is the same in the
 * node's and Warden's dashboard.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import useListState from '@hooks/useListState.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import { RefreshIcon } from '@components/Icons.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import ReleaseHoldsDialog from '@components/files/ReleaseHoldsDialog.jsx';
import { HOLD_KINDS, HOLD_PROTOCOLS, clientLabel, fileLabel, hasOwnClientId, holdDetails, protocolName } from '@utils/fileHolds.js';

const HEADING = 'file-holds-heading';

/**
 * @param {object} props
 * @param {{ list: (query: object) => Promise<{ items: object[], totalCount: number }>, release: (request: object) => Promise<object> }|null} props.source
 *   `list` takes `kind`, `protocol`, `clientId`, `container`, `pageSize`, and `skip`; `release` takes a
 *   `FileHoldReleaseRequest`. Both answer in the node's form (`utils/fileHolds.js`). Keep it the same between renders.
 * @param {string|null} props.breadcrumb
 * @param {(error: Error, retry: () => void) => React.ReactNode} props.renderError
 */
export default function FileHolds({ source, breadcrumb = null, renderError = (error, retry) => <ErrorBanner error={error} onRetry={retry} /> }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const list = useListState('files.holds', ['kind', 'protocol', 'container']);
  const { container } = list.filters;
  const kind = HOLD_KINDS.includes(list.filters.kind) ? list.filters.kind : '';
  const protocol = HOLD_PROTOCOLS.includes(list.filters.protocol) ? list.filters.protocol : '';
  const { pageSize, skip } = list.query;

  const [containerDraft, setContainerDraft] = useState(container);
  const [page, setPage] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [target, setTarget] = useState(null);
  const [json, setJson] = useState(null);
  const requestRef = useRef(0);

  useEffect(() => setContainerDraft(container), [container]);

  const load = useCallback(async () => {
    if (!source) return;
    const request = ++requestRef.current;
    setLoading(true);
    setError(null);
    try {
      const next = await source.list({ kind: kind || undefined, protocol: protocol || undefined, container: container || undefined, pageSize, skip });
      if (request === requestRef.current) setPage(next);
    } catch (caught) {
      if (request !== requestRef.current) return;
      setError(caught);
      setPage(null);
    } finally {
      if (request === requestRef.current) setLoading(false);
    }
  }, [source, kind, protocol, container, pageSize, skip]);

  useEffect(() => {
    void load();
  }, [load]);

  // The row whose menu opened the dialog may be gone, and the focus with it.
  const wasOpen = useRef(false);
  useEffect(() => {
    if (wasOpen.current && !target && document.activeElement === document.body) document.getElementById(HEADING)?.focus();
    wasOpen.current = Boolean(target);
  }, [target]);

  const applyContainer = () => {
    if (containerDraft.trim() !== container) list.setFilters({ container: containerDraft.trim() });
  };

  let emptyMessage = kind || protocol || container ? t('fileHolds.noMatches') : t('fileHolds.empty');
  if (error) emptyMessage = t('fileHolds.loadFailed');

  const columns = [
    {
      key: 'Client',
      label: t('fileHolds.client'),
      tooltip: t('fileHolds.clientHint'),
      required: true,
      render: (hold) => (
        <div className="cell-stack">
          {hold.ClientName ? <strong className="break-all">{hold.ClientName}</strong> : <span className="muted">{t('fileHolds.notKnown')}</span>}
          {hasOwnClientId(hold) ? <CopyableId value={hold.ClientId} truncate={18} title={t('fileHolds.copyClientId')} /> : <span className="muted">{t('fileHolds.noClientId')}</span>}
          {hold.InstanceLive === false ? (
            <span>
              <Badge tone="warning" title={t('fileHolds.serverGoneHint')}>
                {t('fileHolds.serverGone')}
              </Badge>
            </span>
          ) : null}
        </div>
      ),
    },
    { key: 'Protocol', label: t('fileHolds.protocol'), render: (hold) => protocolName(hold) },
    {
      key: 'Kind',
      label: t('fileHolds.kind'),
      render: (hold) => (
        <span className="badge-row">
          {t(`fileHolds.kinds.${hold.Kind}`)}
          {hold.Detached ? (
            <Badge tone="warning" title={t('fileHolds.detachedHint')}>
              {t('fileHolds.detached')}
            </Badge>
          ) : null}
        </span>
      ),
    },
    { key: 'File', label: t('fileHolds.file'), required: true, render: (hold) => <span className="mono break-all hold-file">{fileLabel(t, hold)}</span> },
    {
      key: 'Details',
      label: t('fileHolds.details'),
      render: (hold) => (
        <div className="cell-stack">
          {holdDetails(t, formatters, hold).map((line, index) => (
            // Rounded numbers can make two lines the same.
            // eslint-disable-next-line react/no-array-index-key
            <span key={index}>{line}</span>
          ))}
        </div>
      ),
    },
    {
      key: 'Node',
      label: t('fileHolds.node'),
      defaultHidden: true,
      render: (hold) => (
        <div className="cell-stack">
          <span title={hold.InstanceId}>
            <CopyableId value={hold.NodeId} truncate={18} />
          </span>
          {hold.InstanceId?.startsWith('warden-') ? <span className="muted">{t('fileHolds.throughWarden')}</span> : null}
        </div>
      ),
    },
    { key: 'Age', label: t('fileHolds.age'), render: (hold) => <span title={formatters.dateTime(hold.SinceUtc)}>{formatters.approximate((hold.AgeSeconds ?? 0) * 1000)}</span> },
    {
      key: 'LastSeen',
      label: t('fileHolds.lastSeen'),
      tooltip: t('fileHolds.lastSeenHint'),
      render: (hold) =>
        hold.LastSeenUtc ? (
          <span title={formatters.dateTime(hold.LastSeenUtc)}>{formatters.relative(hold.LastSeenUtc)}</span>
        ) : (
          <span className="muted" title={t('fileHolds.lastSeenHint')}>
            {t('fileHolds.notKnown')}
          </span>
        ),
    },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (hold) => (
        <ActionMenu
          label={t('fileHolds.actionsFor', { client: clientLabel(hold), file: fileLabel(t, hold) })}
          items={[
            { key: 'json', label: t('common.viewJson'), onClick: () => setJson(hold) },
            { key: 'release', label: t('fileHolds.release'), variant: 'danger', onClick: () => setTarget({ hold, wholeClient: false }) },
            {
              key: 'releaseClient',
              label: t('fileHolds.releaseClient'),
              variant: 'danger',
              disabled: !hasOwnClientId(hold),
              reason: t('fileHolds.releaseOneByOne'),
              onClick: () => setTarget({ hold, wholeClient: true }),
            },
          ]}
        />
      ),
    },
  ];

  const select = (name, value, label, options) => (
    <label htmlFor={`holds-filter-${name}`}>
      <span>{label}</span>
      <select id={`holds-filter-${name}`} value={value} onChange={(event) => list.setFilters({ [name]: event.target.value })}>
        <option value="">{t('fileHolds.any')}</option>
        {options.map(([option, text]) => (
          <option key={option} value={option}>
            {text}
          </option>
        ))}
      </select>
    </label>
  );

  return (
    <div className="page">
      <PageHeader
        breadcrumb={breadcrumb}
        title={t('fileHolds.title')}
        subtitle={t('fileHolds.subtitle')}
        actions={
          <button type="button" className="button-secondary" onClick={() => void load()} disabled={loading}>
            <RefreshIcon size={16} />
            {t('common.refresh')}
          </button>
        }
      />

      <p className="field-hint">{t('fileHolds.explain')}</p>

      {error ? renderError(error, () => void load()) : null}

      <Card
        title={t('fileHolds.title')}
        titleId={HEADING}
        actions={
          <div className="inline-filters">
            {select('kind', kind, t('fileHolds.kind'), HOLD_KINDS.map((value) => [value, t(`fileHolds.kinds.${value}`)]))}
            {select('protocol', protocol, t('fileHolds.protocol'), HOLD_PROTOCOLS.map((value) => [value, value.toUpperCase()]))}
            <label htmlFor="holds-filter-container">
              <span>{t('fileHolds.container')}</span>
              <input
                id="holds-filter-container"
                type="search"
                spellCheck={false}
                placeholder={t('fileHolds.containerPlaceholder')}
                value={containerDraft}
                onChange={(event) => setContainerDraft(event.target.value)}
                onBlur={applyContainer}
                onKeyDown={(event) => {
                  if (event.key === 'Enter') applyContainer();
                }}
              />
            </label>
          </div>
        }
      >
        <TableFrame
          {...list.frame}
          columnsKey="files.holds"
          columns={columns}
          items={page?.items ?? []}
          totalRecords={page?.totalCount}
          loading={loading && !page}
          onRefresh={() => void load()}
          emptyMessage={emptyMessage}
          rowId={(hold) => hold.Id}
        />
      </Card>

      {target ? <ReleaseHoldsDialog target={target} source={source} onAttempted={() => void load()} onClose={() => setTarget(null)} /> : null}
      <JsonViewerModal open={Boolean(json)} onClose={() => setJson(null)} type={t('fileHolds.hold')} id={json?.Id} value={json} />
    </div>
  );
}
