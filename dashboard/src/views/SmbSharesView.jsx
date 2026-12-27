/**
 * File sharing > SMB shares (archive/FILE_PROTOCOLS_PLAN.md FP8.2, design/files/UX.md "SMB shares"): the containers, or folders
 * in them, that Windows, macOS, and Linux can connect to over SMB. Filters (container, name prefix) live in the query
 * string, so `/files/shares?container=shop` opens a filtered list; `?add=shop` opens the add dialog for that container.
 * Server paging. Shares can be made while SMB is off (U14): a banner then says which setting turns it on.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useListState from '@hooks/useListState.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import ContainerNameInput from '@components/ContainerNameInput.jsx';
import CopyButton, { CopyableId } from '@components/CopyButton.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import { AlertIcon, PlusIcon, RefreshIcon } from '@components/Icons.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import Modal from '@components/Modal.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import ShareDialog from '@components/smb/ShareDialog.jsx';
import SmbBanners, { SaveWarnings, SettingsLink } from '@components/smb/SmbBanners.jsx';
import { DialogBanner } from '@components/storage/StorageActionDialog.jsx';
import { connectSharePath, folderOf, guestRefusedCount, isAnyAddress, smbListener, uncPath } from '@utils/smb.js';

const HEADING = 'smb-shares-heading';

/** The client networks cell: the first range and "+n", with the full list in the title. */
function NetworksCell({ networks }) {
  const { t } = useTranslation();
  if (!networks?.length) return null;
  const any = networks.some(isAnyAddress);
  return (
    <span className="badge-row" title={networks.join('\n')}>
      <span className="mono" dir="ltr">
        {networks[0]}
      </span>
      {networks.length > 1 ? <span className="muted">{t('shares.moreNetworks', { count: networks.length - 1 })}</span> : null}
      {any ? <Badge tone="warning">{t('shares.anyAddressBadge')}</Badge> : null}
    </span>
  );
}

/** The detail of one share, read from the server so the folder path and the last client are current. */
function ShareDetail({ share, host, port, onClose, onEdit }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!share) return null;
  const unc = uncPath(host, share.Name, port);
  return (
    <Modal
      open
      onClose={onClose}
      size="large"
      title={t('shares.viewTitle', { name: share.Name })}
      headerMeta={<CopyableId value={share.Id} />}
      footer={
        <>
          <Link className="button-secondary" to={connectSharePath(share.Name)}>
            {t('shares.connect')}
          </Link>
          <button type="button" className="button-primary" onClick={() => onEdit(share)}>
            {t('common.edit')}
          </button>
        </>
      }
    >
      <dl className="detail-grid">
        <dt>{t('shares.path')}</dt>
        <dd className="row">
          <code dir="ltr">{unc}</code>
          <CopyButton value={unc} />
        </dd>
        <dt>{t('shares.container')}</dt>
        <dd>{share.ContainerName || <span className="muted">{t('shares.containerGone')}</span>}</dd>
        <dt>{t('shares.folder')}</dt>
        <dd className="mono" dir="ltr">
          {folderOf(share)}
        </dd>
        <dt>{t('shares.clientNetworks')}</dt>
        <dd className="mono" dir="ltr">
          {(share.ClientNetworks ?? []).join(', ')}
        </dd>
        <dt>{t('shares.access')}</dt>
        <dd>{share.ReadOnly ? t('shares.readOnly') : t('shares.readWrite')}</dd>
        <dt>{t('shares.accounts')}</dt>
        <dd>{Array.isArray(share.Accounts) ? formatters.list(share.Accounts) : t('shares.accountsAll')}</dd>
        <dt>{t('shares.guest')}</dt>
        <dd>{t(`shares.guest${share.GuestAccess}`, { defaultValue: share.GuestAccess })}</dd>
        <dt>{t('shares.encryption')}</dt>
        <dd>{t(`shares.encryption${share.Encryption}`, { defaultValue: share.Encryption })}</dd>
        <dt>{t('shares.writeThrough')}</dt>
        <dd>{share.WriteThroughAlways ? t('common.yes') : t('common.no')}</dd>
        <dt>{t('shares.lastClient')}</dt>
        <dd>
          {share.LastClientAddress ? (
            <span title={share.LastClientUtc ? formatters.dateTime(share.LastClientUtc) : undefined}>
              {t('shares.lastClientValue', { address: share.LastClientAddress, when: share.LastClientUtc ? formatters.relative(share.LastClientUtc) : t('common.unknown') })}
            </span>
          ) : (
            <span className="muted">{t('shares.noClientYet')}</span>
          )}
        </dd>
        <dt>{t('shares.createdAt')}</dt>
        <dd>{share.CreatedUtc ? formatters.dateTime(share.CreatedUtc) : null}</dd>
        <dt>{t('shares.updatedAt')}</dt>
        <dd>{share.LastUpdateUtc ? formatters.dateTime(share.LastUpdateUtc) : null}</dd>
      </dl>
    </Modal>
  );
}

export default function SmbSharesView() {
  const { t } = useTranslation();
  const { client, notify, mode, endpoint } = useApp();
  const formatters = useFormatters();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const list = useListState('files.shares', ['container', 'prefix']);
  const { container, prefix } = list.filters;
  const { pageSize, skip } = list.query;

  const [containerDraft, setContainerDraft] = useState(container);
  const [prefixDraft, setPrefixDraft] = useState(prefix);
  const [page, setPage] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [settings, setSettings] = useState(null);
  const [settingsFailed, setSettingsFailed] = useState(false);
  const [dialog, setDialog] = useState(null);
  const [viewing, setViewing] = useState(null);
  const [deleting, setDeleting] = useState(null);
  const [deleteRefusal, setDeleteRefusal] = useState(null);
  const [json, setJson] = useState(null);
  const [lastSaved, setLastSaved] = useState(null);
  const requestRef = useRef(0);

  useEffect(() => setContainerDraft(container), [container]);
  useEffect(() => setPrefixDraft(prefix), [prefix]);

  const loadSettings = useCallback(() => {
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
  }, [client]);

  const load = useCallback(async () => {
    if (!client) return;
    const request = ++requestRef.current;
    setLoading(true);
    setError(null);
    try {
      const next = await client.listSmbShares({ container: container || undefined, prefix: prefix || undefined, pageSize, skip });
      if (request === requestRef.current) setPage(next);
    } catch (caught) {
      if (request !== requestRef.current) return;
      setError(caught);
      setPage(null);
    } finally {
      if (request === requestRef.current) setLoading(false);
    }
  }, [client, container, prefix, pageSize, skip]);

  useEffect(() => {
    void load();
  }, [load]);

  useEffect(() => {
    loadSettings();
  }, [loadSettings]);

  // `?add=<container>` (from a container's menu or the Connect page) opens the add dialog once.
  const addFor = params.get('add');
  useEffect(() => {
    if (addFor === null) return;
    setDialog({ mode: 'add', container: addFor });
    setParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        next.delete('add');
        return next;
      },
      { replace: true },
    );
  }, [addFor, setParams]);

  const refresh = async () => {
    loadSettings();
    await load();
  };

  const { host, port } = smbListener(settings, endpoint);
  const items = page?.items ?? [];
  const guestRefused = guestRefusedCount(items, settings);

  const openView = async (share) => {
    setViewing(share);
    try {
      setViewing(await client.readSmbShare(share.Id));
    } catch {
      // The row's copy is shown; the list's next load says whether it is gone.
    }
  };

  const menuFor = (share) => [
    { key: 'view', label: t('common.view'), onClick: () => void openView(share) },
    { key: 'edit', label: t('common.edit'), onClick: () => setDialog({ mode: 'edit', share }) },
    { key: 'duplicate', label: t('shares.duplicate'), onClick: () => setDialog({ mode: 'duplicate', share }) },
    { key: 'connect', label: t('shares.connect'), onClick: () => navigate(connectSharePath(share.Name)) },
    { key: 'json', label: t('common.viewJson'), onClick: () => setJson(share) },
    {
      key: 'delete',
      label: t('common.delete'),
      variant: 'danger',
      onClick: () => {
        setDeleteRefusal(null);
        setDeleting(share);
      },
    },
  ];

  const filtered = Boolean(container || prefix);
  let emptyMessage = filtered ? t('shares.noMatches') : t('shares.empty');
  if (error) emptyMessage = t('shares.loadFailed');

  const columns = [
    {
      key: 'Name',
      label: t('shares.name'),
      required: true,
      render: (share) => (
        <button type="button" className="link-button" onClick={(event) => { event.stopPropagation(); void openView(share); }}>
          {share.Name}
        </button>
      ),
    },
    { key: 'ContainerName', label: t('shares.container'), render: (share) => share.ContainerName || <span className="muted">{t('shares.containerGone')}</span> },
    { key: 'Path', label: t('shares.folder'), render: (share) => <span className="mono" dir="ltr">{folderOf(share)}</span> },
    { key: 'ClientNetworks', label: t('shares.clientNetworks'), render: (share) => <NetworksCell networks={share.ClientNetworks} /> },
    {
      key: 'ReadOnly',
      label: t('shares.access'),
      render: (share) => (share.ReadOnly ? <Badge tone="neutral">{t('shares.readOnly')}</Badge> : t('shares.readWrite')),
    },
    { key: 'Accounts', label: t('shares.accounts'), render: (share) => (Array.isArray(share.Accounts) ? formatters.list(share.Accounts) : t('shares.accountsAll')) },
    {
      key: 'GuestAccess',
      label: t('shares.guest'),
      render: (share) =>
        share.GuestAccess === 'ReadWrite' ? (
          <Badge tone="warning">{t('shares.guestReadWrite')}</Badge>
        ) : (
          t(`shares.guest${share.GuestAccess}`, { defaultValue: share.GuestAccess })
        ),
    },
    {
      key: 'Encryption',
      label: t('shares.encryption'),
      // Off until turned on, so that the row menu fits at 1280 px.
      defaultHidden: true,
      render: (share) =>
        share.Encryption === 'Off' ? <Badge tone="warning">{t('shares.encryptionOff')}</Badge> : t(`shares.encryption${share.Encryption}`, { defaultValue: share.Encryption }),
    },
    {
      key: 'LastClient',
      label: t('shares.lastClient'),
      render: (share) =>
        share.LastClientAddress ? (
          <span className="cell-stack" title={share.LastClientUtc ? formatters.dateTime(share.LastClientUtc) : undefined}>
            <span className="mono">{share.LastClientAddress}</span>
            {share.LastClientUtc ? <span className="cell-note">{formatters.relative(share.LastClientUtc)}</span> : null}
          </span>
        ) : (
          <span className="muted">{t('shares.never')}</span>
        ),
    },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (share) => <ActionMenu label={t('shares.actionsFor', { name: share.Name })} items={menuFor(share)} />,
    },
  ];

  return (
    <div className="page">
      <PageHeader
        breadcrumb={t('nav.files')}
        title={t('shares.title')}
        subtitle={t('shares.subtitle')}
        actions={
          <>
            <button type="button" className="button-secondary" onClick={() => void refresh()} disabled={loading}>
              <RefreshIcon size={16} />
              {t('common.refresh')}
            </button>
            <button type="button" className="button-primary" onClick={() => setDialog({ mode: 'add', container })} disabled={!client}>
              <PlusIcon size={16} />
              {t('shares.add')}
            </button>
          </>
        }
      />

      <SmbBanners settings={settings} settingsFailed={settingsFailed} mode={mode} offKey="shares.smbOff" />
      {guestRefused > 0 ? (
        <div className="banner banner-warning" role="status">
          <AlertIcon size={16} />
          <span>
            {t('shares.guestBanner', { count: guestRefused })} <SettingsLink />
          </span>
        </div>
      ) : null}

      {lastSaved ? (
        <div className="banner banner-success" role="status">
          <span>
            {t(lastSaved.created ? 'shares.created' : 'shares.saved', { name: lastSaved.share.Name })}{' '}
            <Link to={connectSharePath(lastSaved.share.Name)}>{t('shares.howToConnect')}</Link>
          </span>
          <button type="button" className="button-secondary" onClick={() => setLastSaved(null)}>
            {t('shares.dismiss')}
          </button>
        </div>
      ) : null}
      {lastSaved ? <SaveWarnings warnings={lastSaved.share.Warnings} /> : null}

      <ErrorBanner error={error} onRetry={() => void load()} />

      <Card
        title={t('shares.title')}
        titleId={HEADING}
        actions={
          <div className="inline-filters">
            <label htmlFor="shares-filter-container">
              <span>{t('shares.container')}</span>
              <ContainerNameInput
                id="shares-filter-container"
                aria-label={t('shares.container')}
                placeholder={t('shares.any')}
                value={containerDraft}
                onChange={setContainerDraft}
                onCommit={(name) => {
                  if (name !== container) list.setFilters({ container: name });
                }}
              />
            </label>
            <label htmlFor="shares-filter-prefix">
              <span>{t('shares.name')}</span>
              <input
                id="shares-filter-prefix"
                type="search"
                spellCheck={false}
                placeholder={t('shares.prefixPlaceholder')}
                value={prefixDraft}
                onChange={(event) => setPrefixDraft(event.target.value)}
                onBlur={() => {
                  if (prefixDraft.trim() !== prefix) list.setFilters({ prefix: prefixDraft.trim() });
                }}
                onKeyDown={(event) => {
                  if (event.key === 'Enter') list.setFilters({ prefix: prefixDraft.trim() });
                }}
              />
            </label>
          </div>
        }
      >
        <TableFrame
          {...list.frame}
          columnsKey="files.shares"
          columns={columns}
          items={items}
          totalRecords={page?.totalCount}
          loading={loading && !page}
          onRefresh={() => void refresh()}
          emptyMessage={emptyMessage}
          rowId={(share) => share.Id}
          onRowClick={(share) => setDialog({ mode: 'edit', share })}
          bulkDelete={{
            deleteOne: (share) => client.deleteSmbShare(share.Id),
            rowLabel: (share) => share.Name,
            onDone: () => load(),
          }}
        />
        {!loading && !error && !filtered && items.length === 0 ? (
          <div className="card-padded">
            <button type="button" className="button-primary" onClick={() => setDialog({ mode: 'add', container: '' })}>
              <PlusIcon size={16} />
              {t('shares.add')}
            </button>
          </div>
        ) : null}
      </Card>

      <ShareDialog
        mode={dialog?.mode ?? null}
        share={dialog?.share ?? null}
        container={dialog?.container ?? ''}
        settings={settings}
        onClose={() => setDialog(null)}
        onSaved={(share, savedMode) => {
          notify(t(savedMode === 'edit' ? 'shares.saved' : 'shares.created', { name: share.Name }), 'success');
          setLastSaved({ share, created: savedMode !== 'edit' });
          setDialog(null);
          void load();
        }}
      />
      <ShareDetail
        share={viewing}
        host={host}
        port={port}
        onClose={() => setViewing(null)}
        onEdit={(share) => {
          setViewing(null);
          setDialog({ mode: 'edit', share });
        }}
      />
      <ConfirmModal
        open={Boolean(deleting)}
        danger
        title={t('shares.deleteTitle', { name: deleting?.Name })}
        message={t('shares.deleteText')}
        confirmLabel={t('common.delete')}
        describedBy={deleteRefusal ? 'share-delete-refusal' : undefined}
        onCancel={() => setDeleting(null)}
        onConfirm={async () => {
          try {
            await client.deleteSmbShare(deleting.Id);
          } catch (caught) {
            setDeleteRefusal(caught.isNetworkError ? t('errors.unreachable') : caught.message);
            return;
          }
          notify(t('shares.deleted', { name: deleting.Name }), 'success');
          setDeleting(null);
          await load();
        }}
      >
        {deleteRefusal ? <DialogBanner id="share-delete-refusal">{deleteRefusal}</DialogBanner> : null}
      </ConfirmModal>
      <JsonViewerModal open={Boolean(json)} onClose={() => setJson(null)} type={t('shares.share')} id={json?.Id} value={json} />
    </div>
  );
}
