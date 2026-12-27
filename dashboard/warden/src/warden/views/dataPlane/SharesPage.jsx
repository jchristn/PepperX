/**
 * Data > Shares (FP15.3): the active tenant's containers as clients see them, an NFS export `host:/container` and an SMB
 * share `\\host\container`. Through Warden every container is offered while the tenant has the protocol on, unless it was
 * withdrawn or made read-only in its details (FP29.2), so there is nothing to create here: the page says whether each
 * protocol is on and usable, lists the addresses to copy, and links to the commands (Connect) and, for a tenant
 * administrator, to the settings (Access > File protocols).
 *
 * The list is the data plane's, a page at a time, so it holds only the containers the caller may read.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import CopyButton from '@components/CopyButton.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import { persistedPageSize } from '@components/TablePagination.jsx';
import { useApp } from '@context/AppContext.jsx';
import { filesPath } from '@utils/files.js';
import { useAuth } from '../../auth/AuthContext.jsx';
import { dataPlanePage } from '../../components/DataPlane.jsx';
import { fileAccessOf, isWithdrawn } from '../../fileAccess.js';
import { connectSystem, mountHosts, nfsAddress, publicPort, smbAddress, smbHosts } from '../../fileProtocols.js';
import { pathFor } from '../../navigation.js';

/**
 * What a protocol is for this tenant: `off`, `listenerOff` (the tenant has it on, Warden does not listen), `on`, or
 * `unknown` when that could not be read.
 */
export function protocolState(answer, protocol) {
  if (!answer) return 'unknown';
  if (!answer[protocol]?.enabled) return 'off';
  return answer[protocol].listening ? 'on' : 'listenerOff';
}

const TONES = { off: 'info', listenerOff: 'warning', on: 'success', unknown: 'info' };

function Address({ value }) {
  return (
    <span className="file-row-name">
      <code className="mono break-all" dir="ltr">
        {value}
      </code>
      <CopyButton value={value} />
    </span>
  );
}

export function WardenSharesView() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { client, mayDo } = useApp();
  const { api, tenantId, allows } = useAuth();
  const [settings, setSettings] = useState({ loaded: false, answer: null });
  const [page, setPage] = useState({ items: [], totalCount: 0 });
  const [access, setAccess] = useState({});
  const [pageNumber, setPageNumber] = useState(1);
  const [pageSize, setPageSize] = useState(() => persistedPageSize('shares', 25));
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);

  const loadSettings = useCallback(
    () =>
      api.fileProtocolsConnect(tenantId).then(
        (answer) => setSettings({ loaded: true, answer }),
        () => setSettings({ loaded: true, answer: null }),
      ),
    [api, tenantId],
  );
  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const next = await client.enumerateContainers({ pageSize, skip: (pageNumber - 1) * pageSize, ordering: 'KeyAscending' });
      setAccess(await fileAccessOf(api, tenantId, next.items));
      setPage(next);
    } catch (caught) {
      setError(caught);
    }
    setLoading(false);
  }, [api, tenantId, client, pageNumber, pageSize]);

  useEffect(() => {
    void loadSettings();
  }, [loadSettings]);
  useEffect(() => {
    void load();
  }, [load]);

  const { answer } = settings;
  const nfs = protocolState(answer, 'nfs');
  const smb = protocolState(answer, 'smb');
  const system = connectSystem(answer);
  const nfsHost = mountHosts(system, api.baseUrl)[0];
  const smbHost = smbHosts(system, api.baseUrl)[0];
  const connect = (name) => `${pathFor('connect')}?container=${encodeURIComponent(name)}`;
  const addressOr = (state, item, protocol, value) => {
    if (state === 'off') return <span className="muted">{t('warden.shares.notOffered')}</span>;
    if (isWithdrawn(access[item.Id], protocol)) return <span className="muted">{t('warden.shares.withdrawn')}</span>;
    return <Address value={value} />;
  };

  const columns = [
    {
      key: 'Name',
      label: t('warden.shares.container'),
      required: true,
      render: (item) => (
        <>
          <Link to={connect(item.Name)} onClick={(event) => event.stopPropagation()}>
            <strong>{item.Name}</strong>
          </Link>{' '}
          {access[item.Id]?.readOnly ? <Badge tone="info">{t('warden.shares.readOnly')}</Badge> : null}
        </>
      ),
    },
    { key: 'Nfs', label: t('warden.shares.nfsExport'), render: (item) => addressOr(nfs, item, 'nfs', nfsAddress(nfsHost, item.Name, publicPort('nfs', system))) },
    { key: 'Smb', label: t('warden.shares.smbShare'), render: (item) => addressOr(smb, item, 'smb', smbAddress(smbHost, item.Name, publicPort('smb', system))) },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (item) => (
        <ActionMenu
          label={t('containers.actionsFor', { name: item.Name })}
          items={[
            { key: 'connect', label: t('warden.shares.howToConnect'), onClick: () => navigate(connect(item.Name)) },
            { key: 'files', label: t('containers.browseFiles'), hidden: !mayDo('Object', 'Read'), onClick: () => navigate(filesPath(item.Name)) },
          ]}
        />
      ),
    },
  ];

  return (
    <div className="page">
      <PageHeader
        title={t('warden.nav.shares')}
        subtitle={t('warden.shares.summary')}
        actions={
          allows('tenantAdmin') ? (
            <Link className="button-secondary" to={pathFor('fileProtocols')}>
              {t('warden.shares.changeSettings')}
            </Link>
          ) : null
        }
      />
      {settings.loaded
        ? [
            ['nfs', nfs, 'NFS'],
            ['smb', smb, 'SMB'],
          ].map(([key, state, protocol]) => (
            <div key={key} className={`banner banner-${TONES[state]}`} role="status">
              <span>{t(`warden.shares.state.${state}`, { protocol })}</span>
            </div>
          ))
        : null}
      <ErrorBanner error={error} onRetry={() => void load()} />
      <Card>
        <TableFrame
          columns={columns}
          items={page.items}
          totalRecords={page.totalCount}
          pageNumber={pageNumber}
          pageSize={pageSize}
          onPageChange={setPageNumber}
          onPageSizeChange={(size) => {
            setPageSize(size);
            setPageNumber(1);
          }}
          onRefresh={() => {
            void load();
            void loadSettings();
          }}
          loading={loading || !settings.loaded}
          storageKey="shares"
          emptyMessage={t('warden.shares.empty')}
          rowId={(item) => item.Id}
          onRowClick={(item) => navigate(connect(item.Name))}
        />
      </Card>
    </div>
  );
}

export default dataPlanePage(WardenSharesView);
