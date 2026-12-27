/**
 * File sharing > SMB accounts (archive/FILE_PROTOCOLS_PLAN.md F9, design/files/UX.md "SMB accounts"): user names and passwords
 * for SMB on this controller. Accounts made here (source `Api`, shown as Dashboard) can be edited, given a password, and
 * deleted; accounts from `Smb.Accounts` (source `Settings`) are read-only here, because they are defined in pepperx.json
 * and the environment. Filters (name prefix, source) live in the query string; `?add=1` opens the add dialog.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useListState from '@hooks/useListState.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import { PlusIcon, RefreshIcon } from '@components/Icons.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import Modal from '@components/Modal.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import { AccountDialog, GeneratedPasswordDialog, PasswordDialog } from '@components/smb/AccountDialogs.jsx';
import SmbBanners from '@components/smb/SmbBanners.jsx';
import { DialogBanner } from '@components/storage/StorageActionDialog.jsx';
import { SMB_ACCOUNT_SOURCES, isSettingsAccount, minPasswordLength } from '@utils/smb.js';

const HEADING = 'smb-accounts-heading';

/** "Dashboard" or "Settings". */
function sourceLabel(t, source) {
  return source === 'Settings' ? t('smbAccounts.sourceSettings') : t('smbAccounts.sourceDashboard');
}

function PasswordCell({ account }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!account.HasPassword) return <Badge tone="warning">{t('smbAccounts.passwordNotSet')}</Badge>;
  if (isSettingsAccount(account) || !account.PasswordSetUtc) return t('smbAccounts.passwordSetUnknown');
  return <span title={formatters.dateTime(account.PasswordSetUtc)}>{t('smbAccounts.passwordSet', { when: formatters.relative(account.PasswordSetUtc) })}</span>;
}

function AccountDetail({ account, onClose }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!account) return null;
  return (
    <Modal open onClose={onClose} title={t('smbAccounts.viewTitle', { name: account.Name })} headerMeta={<Badge tone={isSettingsAccount(account) ? 'neutral' : 'info'}>{sourceLabel(t, account.Source)}</Badge>}>
      {isSettingsAccount(account) ? (
        <div className="banner banner-info" role="note">
          <span>{t('smbAccounts.settingsAccount')}</span>
        </div>
      ) : null}
      <dl className="detail-grid">
        <dt>{t('smbAccounts.name')}</dt>
        <dd className="mono">{account.Name}</dd>
        <dt>{t('smbAccounts.uid')}</dt>
        <dd className="mono">{String(account.Uid)}</dd>
        <dt>{t('smbAccounts.gid')}</dt>
        <dd className="mono">{String(account.Gid)}</dd>
        <dt>{t('smbAccounts.groups')}</dt>
        <dd className="mono">{account.Groups?.length ? account.Groups.map(String).join(', ') : <span className="muted">{t('common.none')}</span>}</dd>
        <dt>{t('smbAccounts.password')}</dt>
        <dd>
          <PasswordCell account={account} />
        </dd>
        <dt>{t('smbAccounts.source')}</dt>
        <dd>{sourceLabel(t, account.Source)}</dd>
        <dt>{t('smbAccounts.createdAt')}</dt>
        <dd>{account.CreatedUtc ? formatters.dateTime(account.CreatedUtc) : null}</dd>
      </dl>
    </Modal>
  );
}

export default function SmbAccountsView() {
  const { t } = useTranslation();
  const { client, notify, mode } = useApp();
  const [params, setParams] = useSearchParams();
  const list = useListState('files.accounts', ['prefix', 'source']);
  const { prefix } = list.filters;
  const source = SMB_ACCOUNT_SOURCES.includes(list.filters.source) ? list.filters.source : '';
  const { pageSize, skip } = list.query;

  const [prefixDraft, setPrefixDraft] = useState(prefix);
  const [page, setPage] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [settings, setSettings] = useState(null);
  const [settingsFailed, setSettingsFailed] = useState(false);
  const [dialog, setDialog] = useState(null);
  const [passwordFor, setPasswordFor] = useState(null);
  const [generated, setGenerated] = useState(null);
  const [viewing, setViewing] = useState(null);
  const [deleting, setDeleting] = useState(null);
  const [deleteRefusal, setDeleteRefusal] = useState(null);
  const [json, setJson] = useState(null);
  const requestRef = useRef(0);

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
      const next = await client.listSmbAccounts({ prefix: prefix || undefined, source: source || undefined, pageSize, skip });
      if (request === requestRef.current) setPage(next);
    } catch (caught) {
      if (request !== requestRef.current) return;
      setError(caught);
      setPage(null);
    } finally {
      if (request === requestRef.current) setLoading(false);
    }
  }, [client, prefix, source, pageSize, skip]);

  useEffect(() => {
    void load();
  }, [load]);

  useEffect(() => {
    loadSettings();
  }, [loadSettings]);

  const addParam = params.get('add');
  useEffect(() => {
    if (addParam === null) return;
    setDialog({ mode: 'add' });
    setParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        next.delete('add');
        return next;
      },
      { replace: true },
    );
  }, [addParam, setParams]);

  const refresh = async () => {
    loadSettings();
    await load();
  };

  const minLength = minPasswordLength(settings);
  const items = page?.items ?? [];

  const menuFor = (account) => {
    const readOnly = isSettingsAccount(account);
    return [
      { key: 'view', label: t('common.view'), onClick: () => setViewing(account) },
      { key: 'edit', label: t('common.edit'), hidden: readOnly, onClick: () => setDialog({ mode: 'edit', account }) },
      { key: 'password', label: t('smbAccounts.setPassword'), hidden: readOnly, onClick: () => setPasswordFor(account) },
      { key: 'duplicate', label: t('smbAccounts.duplicate'), hidden: readOnly, onClick: () => setDialog({ mode: 'duplicate', account }) },
      { key: 'json', label: t('common.viewJson'), onClick: () => setJson(account) },
      {
        key: 'delete',
        label: t('common.delete'),
        variant: 'danger',
        hidden: readOnly,
        onClick: () => {
          setDeleteRefusal(null);
          setDeleting(account);
        },
      },
    ];
  };

  const filtered = Boolean(prefix || source);
  let emptyMessage = filtered ? t('smbAccounts.noMatches') : t('smbAccounts.empty');
  if (error) emptyMessage = t('smbAccounts.loadFailed');

  const columns = [
    {
      key: 'Name',
      label: t('smbAccounts.name'),
      required: true,
      render: (account) => (
        <span className="badge-row">
          <span className="mono">{account.Name}</span>
          {isSettingsAccount(account) ? <Badge tone="neutral">{t('smbAccounts.sourceSettings')}</Badge> : null}
        </span>
      ),
    },
    { key: 'Uid', label: t('smbAccounts.uid'), align: 'right', render: (account) => <span className="mono">{String(account.Uid)}</span> },
    { key: 'Gid', label: t('smbAccounts.gid'), align: 'right', render: (account) => <span className="mono">{String(account.Gid)}</span> },
    { key: 'Groups', label: t('smbAccounts.groups'), render: (account) => <span className="mono">{(account.Groups ?? []).map(String).join(', ')}</span> },
    { key: 'Password', label: t('smbAccounts.password'), render: (account) => <PasswordCell account={account} /> },
    {
      key: 'Source',
      label: t('smbAccounts.source'),
      render: (account) => (isSettingsAccount(account) ? <span className="muted">{sourceLabel(t, account.Source)}</span> : sourceLabel(t, account.Source)),
    },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (account) => <ActionMenu label={t('smbAccounts.actionsFor', { name: account.Name })} items={menuFor(account)} />,
    },
  ];

  return (
    <div className="page">
      <PageHeader
        breadcrumb={t('nav.files')}
        title={t('smbAccounts.title')}
        subtitle={t('smbAccounts.subtitle')}
        actions={
          <>
            <button type="button" className="button-secondary" onClick={() => void refresh()} disabled={loading}>
              <RefreshIcon size={16} />
              {t('common.refresh')}
            </button>
            <button type="button" className="button-primary" onClick={() => setDialog({ mode: 'add' })} disabled={!client}>
              <PlusIcon size={16} />
              {t('smbAccounts.add')}
            </button>
          </>
        }
      />

      <p className="field-hint">{t('smbAccounts.explain')}</p>

      <SmbBanners settings={settings} settingsFailed={settingsFailed} mode={mode} offKey="smbAccounts.smbOff" />
      <ErrorBanner error={error} onRetry={() => void load()} />

      <Card
        title={t('smbAccounts.title')}
        titleId={HEADING}
        actions={
          <div className="inline-filters">
            <label htmlFor="accounts-filter-prefix">
              <span>{t('smbAccounts.name')}</span>
              <input
                id="accounts-filter-prefix"
                type="search"
                spellCheck={false}
                placeholder={t('smbAccounts.prefixPlaceholder')}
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
            <label htmlFor="accounts-filter-source">
              <span>{t('smbAccounts.source')}</span>
              <select id="accounts-filter-source" value={source} onChange={(event) => list.setFilters({ source: event.target.value })}>
                <option value="">{t('smbAccounts.any')}</option>
                {SMB_ACCOUNT_SOURCES.map((value) => (
                  <option key={value} value={value}>
                    {sourceLabel(t, value)}
                  </option>
                ))}
              </select>
            </label>
          </div>
        }
      >
        <TableFrame
          {...list.frame}
          columnsKey="files.accounts"
          columns={columns}
          items={items}
          totalRecords={page?.totalCount}
          loading={loading && !page}
          onRefresh={() => void refresh()}
          emptyMessage={emptyMessage}
          rowId={(account) => account.Name}
          onRowClick={(account) => (isSettingsAccount(account) ? setViewing(account) : setDialog({ mode: 'edit', account }))}
          bulkDelete={{
            deleteOne: (account) => client.deleteSmbAccount(account.Name),
            rowLabel: (account) => account.Name,
            disabledReason: (account) => (isSettingsAccount(account) ? t('smbAccounts.settingsAccount') : null),
            onDone: () => load(),
          }}
        />
      </Card>

      <AccountDialog
        mode={dialog?.mode ?? null}
        account={dialog?.account ?? null}
        minLength={minLength}
        onClose={() => setDialog(null)}
        onSaved={(account, result, generateError) => {
          const created = dialog?.mode !== 'edit';
          setDialog(null);
          if (generateError) notify(t('smbAccounts.generateFailed', { name: account.Name, error: generateError.message }), 'warning');
          else notify(t(created ? 'smbAccounts.created' : 'smbAccounts.saved', { name: account.Name }), 'success');
          if (result?.Password) setGenerated(result);
          void load();
        }}
      />
      <PasswordDialog
        account={passwordFor}
        minLength={minLength}
        onClose={() => setPasswordFor(null)}
        onSaved={(result) => {
          setPasswordFor(null);
          notify(t('smbAccounts.passwordSaved', { name: result.Name }), 'success');
          if (result.Password) setGenerated(result);
          void load();
        }}
      />
      <GeneratedPasswordDialog result={generated} onClose={() => setGenerated(null)} />
      <AccountDetail account={viewing} onClose={() => setViewing(null)} />
      <ConfirmModal
        open={Boolean(deleting)}
        danger
        title={t('smbAccounts.deleteTitle', { name: deleting?.Name })}
        message={t('smbAccounts.deleteText', { name: deleting?.Name })}
        confirmLabel={t('common.delete')}
        describedBy={deleteRefusal ? 'account-delete-refusal' : undefined}
        onCancel={() => setDeleting(null)}
        onConfirm={async () => {
          try {
            await client.deleteSmbAccount(deleting.Name);
          } catch (caught) {
            setDeleteRefusal(caught.isNetworkError ? t('errors.unreachable') : caught.message);
            return;
          }
          notify(t('smbAccounts.deleted', { name: deleting.Name }), 'success');
          setDeleting(null);
          await load();
        }}
      >
        {deleteRefusal ? <DialogBanner id="account-delete-refusal">{deleteRefusal}</DialogBanner> : null}
      </ConfirmModal>
      <JsonViewerModal open={Boolean(json)} onClose={() => setJson(null)} type={t('smbAccounts.account')} id={json?.Name} value={json} />
    </div>
  );
}
