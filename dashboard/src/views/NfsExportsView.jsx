/**
 * File sharing > NFS exports (design/files/UX.md, "NFS exports"): the containers, or folders in them, that NFS clients
 * on the chosen networks can mount, from `/v1.0/admin/nfs/exports`.
 *
 * Server paging with continuation tokens; filters by container and by name prefix, both in the URL (`?container=`,
 * `?prefix=`) so other pages can link to a filtered list. Exports can be made while NFS is off (U14): a banner then says
 * that the listener is off, which setting turns it on, and that a restart is needed. On a Memory controller a banner
 * says the exports are lost at the next restart.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import EmptyState, { ErrorBanner } from '@components/EmptyState.jsx';
import DataTable from '@components/DataTable.jsx';
import ActionMenu from '@components/ActionMenu.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import ContainerNameInput from '@components/ContainerNameInput.jsx';
import Modal from '@components/Modal.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { Badge } from '@components/Badges.jsx';
import { AlertIcon, PlusIcon, RefreshIcon } from '@components/Icons.jsx';
import { PAGE_SIZES } from '@components/TablePagination.jsx';
import { DialogBanner } from '@components/storage/StorageActionDialog.jsx';
import NfsExportDialog from '@components/files/NfsExportDialog.jsx';
import { NFS_SETTINGS_PATH, anyAddressFamilies, folderLabel, nfsConnectPath, nfsState } from '@utils/nfsExports.js';
import { containerTabPath } from '@utils/snapshots.js';

const LIST_HEADING = 'nfs-exports-list';

/** The client networks of a row: the first, and a "+n" button that shows the rest. */
function NetworkCell({ networks }) {
  const { t } = useTranslation();
  const [expanded, setExpanded] = useState(false);
  const list = networks ?? [];
  const families = anyAddressFamilies(list);
  const visible = expanded ? list : list.slice(0, 1);
  const more = list.length - visible.length;
  return (
    <span className="network-list">
      {visible.map((network) => (
        <span key={network} className="mono" dir="ltr">
          {network}
        </span>
      ))}
      {more > 0 ? (
        <button
          type="button"
          className="link-button"
          aria-expanded={expanded}
          title={list.join(', ')}
          aria-label={t('exports.moreNetworks', { count: more })}
          onClick={(event) => {
            event.stopPropagation();
            setExpanded(true);
          }}
        >
          {`+${more}`}
        </button>
      ) : null}
      {families.length > 0 ? (
        <Badge tone="warning" title={families.map((family) => t('exports.anyAddressWarning', { family })).join(' ')}>
          {t('exports.anyAddressBadge')}
        </Badge>
      ) : null}
    </span>
  );
}

/** The banners above the list: NFS off or waiting for a restart, the settings unreadable, Memory mode. */
function StateBanners({ settings, settingsFailed, mode }) {
  const { t } = useTranslation();
  const state = settingsFailed ? 'unknown' : settings ? nfsState(settings) : null;
  return (
    <>
      {state === 'off' ? (
        <div className="banner banner-warning" role="status">
          <AlertIcon size={16} />
          <span>
            {t('exports.nfsOff')} <Link to={NFS_SETTINGS_PATH}>{t('exports.openSettings')}</Link> ({t('exports.restartNeeded')})
          </span>
        </div>
      ) : null}
      {state === 'pending' ? (
        <div className="banner banner-warning" role="status">
          <AlertIcon size={16} />
          <span>
            {t('exports.nfsRestartPending')} <Link to={NFS_SETTINGS_PATH}>{t('exports.openSettings')}</Link>
          </span>
        </div>
      ) : null}
      {state === 'unknown' ? (
        <div className="banner banner-info" role="status">
          <AlertIcon size={16} />
          <span>{t('exports.settingsUnknown')}</span>
        </div>
      ) : null}
      {mode === 'Memory' ? (
        <div className="banner banner-info" role="status">
          <AlertIcon size={16} />
          <span>{t('exports.memoryNote')}</span>
        </div>
      ) : null}
    </>
  );
}

/** Everything about one export, read only, with Edit at the bottom. */
function ExportDetail({ record, onClose, onEdit }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!record) return null;
  const squashKey = { Root: 'exports.squashRootShort', All: 'exports.squashAllShort', None: 'exports.squashNoneShort' }[record.Squash];
  return (
    <Modal
      open
      onClose={onClose}
      title={t('exports.viewTitle', { name: `/${record.Name}` })}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose}>
            {t('common.close')}
          </button>
          <button type="button" className="button-primary" onClick={onEdit}>
            {t('common.edit')}
          </button>
        </>
      }
    >
      <dl className="detail-grid">
        <dt>{t('exports.name')}</dt>
        <dd className="mono" dir="ltr">{`/${record.Name}`}</dd>
        <dt>{t('exports.id')}</dt>
        <dd>
          <CopyableId value={record.Id} />
        </dd>
        <dt>{t('exports.container')}</dt>
        <dd>{record.ContainerName}</dd>
        <dt>{t('exports.folder')}</dt>
        <dd className="mono export-folder" dir="ltr">
          {folderLabel(record.Path)}
        </dd>
        <dt>{t('exports.clientNetworks')}</dt>
        <dd>
          <NetworkCell networks={record.ClientNetworks} />
        </dd>
        <dt>{t('exports.access')}</dt>
        <dd>{record.ReadOnly ? t('exports.readOnly') : t('exports.readWrite')}</dd>
        <dt>{t('exports.squash')}</dt>
        <dd>{squashKey ? t(squashKey) : record.Squash}</dd>
        <dt>{t('exports.anonymousUid')}</dt>
        <dd>{String(record.AnonymousUid ?? '')}</dd>
        <dt>{t('exports.anonymousGid')}</dt>
        <dd>{String(record.AnonymousGid ?? '')}</dd>
        <dt>{t('exports.security')}</dt>
        <dd>{record.RequireTls ? t('exports.requireTls') : t('common.no')}</dd>
        <dt>{t('exports.lastClient')}</dt>
        <dd>
          {record.LastClientAddress ? (
            <>
              <span className="mono" dir="ltr">
                {record.LastClientAddress}
              </span>
              {record.LastClientUtc ? <span className="muted"> {formatters.relative(record.LastClientUtc)}</span> : null}
            </>
          ) : (
            <span className="muted">{t('exports.noClientYet')}</span>
          )}
        </dd>
        {record.CreatedUtc ? (
          <>
            <dt>{t('exports.createdUtc')}</dt>
            <dd>{formatters.dateTime(record.CreatedUtc)}</dd>
          </>
        ) : null}
        {record.LastUpdateUtc ? (
          <>
            <dt>{t('exports.lastUpdateUtc')}</dt>
            <dd>{formatters.dateTime(record.LastUpdateUtc)}</dd>
          </>
        ) : null}
      </dl>
    </Modal>
  );
}

export default function NfsExportsView() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const { client, notify, mode } = useApp();
  const formatters = useFormatters();

  const container = searchParams.get('container') ?? '';
  const prefix = searchParams.get('prefix') ?? '';

  const [containerDraft, setContainerDraft] = useState(container);
  const [prefixDraft, setPrefixDraft] = useState(prefix);
  const [pageSize, setPageSize] = useState(25);
  const [tokens, setTokens] = useState([null]);
  const [page, setPage] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [settings, setSettings] = useState(null);
  const [settingsFailed, setSettingsFailed] = useState(false);
  const [dialog, setDialog] = useState(null);
  const [viewing, setViewing] = useState(null);
  const [deleting, setDeleting] = useState(null);
  const [refusal, setRefusal] = useState(null);
  const [jsonTarget, setJsonTarget] = useState(null);
  const [lastSaved, setLastSaved] = useState(null);

  const currentToken = tokens[tokens.length - 1];
  // Only the newest request may fill the table: a filter change can overtake a page still on its way.
  const requestRef = useRef(0);

  useEffect(() => {
    setContainerDraft(container);
    setPrefixDraft(prefix);
    setTokens([null]);
  }, [container, prefix]);

  const loadSettings = useCallback(async () => {
    if (!client) return;
    try {
      setSettings(await client.serverSettings());
      setSettingsFailed(false);
    } catch {
      setSettings(null);
      setSettingsFailed(true);
    }
  }, [client]);

  const load = useCallback(async () => {
    if (!client) return;
    const request = ++requestRef.current;
    setLoading(true);
    setError(null);
    try {
      const next = await client.listNfsExports({
        container: container || undefined,
        prefix: prefix || undefined,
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
  }, [client, container, prefix, pageSize, currentToken]);

  useEffect(() => {
    void load();
  }, [load]);

  useEffect(() => {
    void loadSettings();
  }, [loadSettings]);

  // `?add=<container>` (from a container's menu, the Connect page, or a new container) opens the add dialog once.
  const addFor = searchParams.get('add');
  useEffect(() => {
    if (addFor === null) return;
    setDialog({ mode: 'add', record: null, container: addFor });
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        next.delete('add');
        return next;
      },
      { replace: true },
    );
  }, [addFor, setSearchParams]);

  const refresh = () => {
    void load();
    void loadSettings();
  };

  const setFilter = (name, value) => {
    const next = new URLSearchParams(searchParams);
    if (value) next.set(name, value);
    else next.delete(name);
    setSearchParams(next, { replace: true });
  };

  const openAdd = () => setDialog({ mode: 'add', record: null });
  const openEdit = (record) => setDialog({ mode: 'edit', record });

  const filtered = Boolean(container) || Boolean(prefix);
  const items = page?.items ?? [];
  const isEmpty = !loading && !error && page && items.length === 0 && !filtered && tokens.length <= 1;
  let emptyMessage = filtered ? t('exports.noMatches') : t('exports.empty');
  if (error) emptyMessage = t('errors.loadFailed');

  const squashShort = (value) => {
    const key = { Root: 'exports.squashRootShort', All: 'exports.squashAllShort', None: 'exports.squashNoneShort' }[value];
    return key ? t(key) : value;
  };

  const columns = [
    {
      key: 'Name',
      label: t('exports.name'),
      required: true,
      render: (item) => (
        <span className="badge-row">
          <span className="mono" dir="ltr">{`/${item.Name}`}</span>
          {item.RequireTls ? <Badge tone="info">{t('exports.tlsBadge')}</Badge> : null}
        </span>
      ),
    },
    {
      key: 'ContainerName',
      label: t('exports.container'),
      render: (item) => (
        <Link to={containerTabPath(item.ContainerName)} onClick={(event) => event.stopPropagation()}>
          {item.ContainerName}
        </Link>
      ),
    },
    {
      key: 'Path',
      label: t('exports.folder'),
      render: (item) => (
        <span className="mono export-folder" dir="ltr">
          {folderLabel(item.Path)}
        </span>
      ),
    },
    { key: 'ClientNetworks', label: t('exports.clientNetworks'), render: (item) => <NetworkCell networks={item.ClientNetworks} /> },
    {
      key: 'ReadOnly',
      label: t('exports.access'),
      render: (item) => (item.ReadOnly ? <Badge tone="neutral">{t('exports.readOnly')}</Badge> : t('exports.readWrite')),
    },
    {
      key: 'Squash',
      label: t('exports.squash'),
      render: (item) => (item.Squash === 'None' ? <Badge tone="warning">{squashShort(item.Squash)}</Badge> : squashShort(item.Squash)),
    },
    {
      key: 'LastClient',
      label: t('exports.lastClient'),
      render: (item) =>
        item.LastClientAddress ? (
          <span className="cell-stack">
            <span className="mono" dir="ltr">
              {item.LastClientAddress}
            </span>
            {item.LastClientUtc ? (
              <span className="cell-note" title={formatters.dateTime(item.LastClientUtc)}>
                {formatters.relative(item.LastClientUtc)}
              </span>
            ) : null}
          </span>
        ) : (
          <span className="muted">{t('exports.noClientYet')}</span>
        ),
    },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (item) => (
        <ActionMenu
          label={t('exports.actionsFor', { name: `/${item.Name}` })}
          items={[
            { key: 'view', label: t('common.view'), onClick: () => setViewing(item) },
            { key: 'edit', label: t('common.edit'), onClick: () => openEdit(item) },
            { key: 'duplicate', label: t('exports.duplicate'), onClick: () => setDialog({ mode: 'duplicate', record: item }) },
            { key: 'connect', label: t('exports.connect'), onClick: () => navigate(nfsConnectPath(item.Name)) },
            { key: 'json', label: t('common.viewJson'), onClick: () => setJsonTarget(item) },
            {
              key: 'delete',
              label: t('common.delete'),
              variant: 'danger',
              onClick: () => {
                setRefusal(null);
                setDeleting(item);
              },
            },
          ]}
        />
      ),
    },
  ];

  const addButton = (
    <button type="button" className="button-primary" onClick={openAdd} disabled={!client}>
      <PlusIcon size={16} />
      {t('exports.add')}
    </button>
  );

  return (
    <div className="page">
      <PageHeader
        breadcrumb={t('nav.files')}
        title={t('exports.title')}
        subtitle={t('exports.subtitle')}
        actions={
          <>
            <button type="button" className="button-secondary" onClick={refresh} disabled={loading}>
              <RefreshIcon size={16} />
              {t('common.refresh')}
            </button>
            {addButton}
          </>
        }
      />

      <StateBanners settings={settings} settingsFailed={settingsFailed} mode={mode} />

      {/* The toast says that it was saved; this stays, with the next step. */}
      {lastSaved ? (
        <div className="banner banner-success" role="status">
          <span>
            <span className="mono" dir="ltr">{`/${lastSaved}`}</span> <Link to={nfsConnectPath(lastSaved)}>{t('shares.howToConnect')}</Link>
          </span>
          <button type="button" className="button-secondary" onClick={() => setLastSaved(null)}>
            {t('shares.dismiss')}
          </button>
        </div>
      ) : null}

      <ErrorBanner error={error} onRetry={() => void load()} />

      {isEmpty ? (
        <Card>
          <EmptyState title={t('exports.empty')} action={addButton} />
        </Card>
      ) : (
        <Card
          title={t('exports.title')}
          titleId={LIST_HEADING}
          actions={
            <div className="inline-filters">
              <label htmlFor="nfs-exports-filter-container">
                <span>{t('exports.container')}</span>
                <ContainerNameInput
                  id="nfs-exports-filter-container"
                  aria-label={t('exports.container')}
                  placeholder={t('exports.any')}
                  value={containerDraft}
                  onChange={setContainerDraft}
                  onCommit={(name) => {
                    if (name !== container) setFilter('container', name);
                  }}
                />
              </label>
              <label htmlFor="nfs-exports-filter-prefix">
                <span>{t('exports.name')}</span>
                <input
                  id="nfs-exports-filter-prefix"
                  type="search"
                  className="mono"
                  spellCheck={false}
                  autoComplete="off"
                  value={prefixDraft}
                  onChange={(event) => setPrefixDraft(event.target.value)}
                  onBlur={() => {
                    const value = prefixDraft.trim().replace(/^\/+/, '');
                    if (value !== prefix) setFilter('prefix', value);
                  }}
                  onKeyDown={(event) => {
                    if (event.key !== 'Enter') return;
                    const value = prefixDraft.trim().replace(/^\/+/, '');
                    if (value !== prefix) setFilter('prefix', value);
                  }}
                />
              </label>
              <label htmlFor="nfs-exports-page-size">
                <span>{t('query.pageSize')}</span>
                <select
                  id="nfs-exports-page-size"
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
            columnsKey="nfs-exports"
            columns={columns}
            items={items}
            loading={loading && !page}
            emptyMessage={emptyMessage}
            rowId={(item) => item.Id}
            onRowClick={(item) => openEdit(item)}
            selectionKey={`${container}|${prefix}|${pageSize}|${currentToken ?? ''}`}
            bulkDelete={{
              deleteOne: (item) => client.deleteNfsExport(item.Id),
              rowLabel: (item) => `/${item.Name}`,
              confirmMessage: (count) => t('exports.bulkDeleteTitle', { count }),
              confirmDetail: () => t('exports.deleteText'),
              successMessage: (count) => t('exports.bulkDeleted', { count }),
              onDone: () => load(),
            }}
          />
          <div className="table-pagination">
            <span className="table-pagination-summary">{page ? t('exports.count', { count: page.totalCount }) : null}</span>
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
      )}

      <NfsExportDialog
        open={Boolean(dialog)}
        mode={dialog?.mode ?? 'add'}
        record={dialog?.record ?? null}
        container={dialog?.container || container}
        settings={settings}
        onClose={() => setDialog(null)}
        onSaved={(saved) => {
          setLastSaved(saved?.Name ?? null);
          return load();
        }}
      />

      <ExportDetail
        record={viewing}
        onClose={() => setViewing(null)}
        onEdit={() => {
          const record = viewing;
          setViewing(null);
          openEdit(record);
        }}
      />

      <ConfirmModal
        open={Boolean(deleting)}
        danger
        title={t('exports.deleteTitle', { name: deleting?.Name ?? '' })}
        message={t('exports.deleteText')}
        confirmLabel={t('common.delete')}
        describedBy={refusal ? 'delete-export-refusal' : undefined}
        onCancel={() => setDeleting(null)}
        onConfirm={async () => {
          try {
            await client.deleteNfsExport(deleting.Id);
          } catch (caught) {
            setRefusal(caught);
            return;
          }
          notify(t('exports.deleted', { name: deleting.Name }), 'success');
          setDeleting(null);
          await load();
        }}
      >
        {refusal ? <DialogBanner id="delete-export-refusal">{refusal.isNetworkError ? t('errors.unreachable') : refusal.message}</DialogBanner> : null}
      </ConfirmModal>

      <JsonViewerModal open={Boolean(jsonTarget)} onClose={() => setJsonTarget(null)} type={t('exports.typeLabel')} id={jsonTarget?.Id} value={jsonTarget} />
    </div>
  );
}
