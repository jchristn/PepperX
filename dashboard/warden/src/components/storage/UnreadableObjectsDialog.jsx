/**
 * The objects behind "cannot be read": which ones, and whether they can return. Those that are lost come with what to do
 * about them, because nothing repairs them.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { Badge } from '@components/Badges.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { ErrorBanner, LoadingState } from '@components/EmptyState.jsx';
import { Field, FilterGrid } from '@components/FilterBar.jsx';
import Modal from '@components/Modal.jsx';
import TableFrame from '@components/TableFrame.jsx';
import { formatKey } from '@utils/keys.js';
import { wireText } from '@utils/storage.js';
import { When } from './Meters.jsx';

/** An object with a link to its container, or what PepperX keeps there for itself. */
function Subject({ item }) {
  const { t } = useTranslation();
  if (item.Kind !== 'Object') {
    return (
      <span className="cell-stack">
        <span>{wireText(t, 'storage.unreadable.kind', item.Kind)}</span>
        <span className="cell-note mono">{item.Name}</span>
      </span>
    );
  }
  return (
    <span className="cell-stack">
      <span className="mono">{formatKey(item.Key, item.KeyBase64).text}</span>
      <span className="cell-note">
        <Link to={`/data/containers/${encodeURIComponent(item.Container)}`}>{item.Container}</Link>
        {item.IsCurrent ? null : ` · ${t('storage.unreadable.oldVersion')}`}
      </span>
    </span>
  );
}

function UnreadableObjectsDialog({ onClose }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  const [show, setShow] = useState('');
  const [pageNumber, setPageNumber] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [page, setPage] = useState(null);
  const [error, setError] = useState(null);
  const [loading, setLoading] = useState(true);

  const load = useCallback(
    async (isCurrent = () => true) => {
      setLoading(true);
      try {
        const answer = await client.unreadableObjects({ pageSize, skip: (pageNumber - 1) * pageSize, isLost: show || undefined });
        if (!isCurrent()) return;
        setPage(answer);
        setError(null);
      } catch (caught) {
        if (isCurrent()) setError(caught);
      } finally {
        if (isCurrent()) setLoading(false);
      }
    },
    [client, pageNumber, pageSize, show],
  );

  useEffect(() => {
    let current = true;
    void load(() => current);
    return () => {
      current = false;
    };
  }, [load]);

  return (
    <Modal
      open
      onClose={onClose}
      size="large"
      title={t('storage.unreadable.title')}
      subtitle={t('storage.unreadable.subtitle')}
      footer={
        <button type="button" className="button-secondary" onClick={onClose}>
          {t('common.close')}
        </button>
      }
    >
      <p>{t('storage.unreadable.advice')}</p>
      <FilterGrid>
        <Field id="unreadable-show" label={t('storage.unreadable.show')}>
          <select
            id="unreadable-show"
            value={show}
            onChange={(event) => {
              setShow(event.target.value);
              setPageNumber(1);
            }}
          >
            <option value="">{t('storage.unreadable.all')}</option>
            <option value="true">{t('storage.unreadable.lost')}</option>
            <option value="false">{t('storage.unreadable.waiting')}</option>
          </select>
        </Field>
      </FilterGrid>
      <ErrorBanner error={error} onRetry={() => void load()} />
      {!page && loading ? <LoadingState /> : null}
      {page ? (
        <TableFrame
          items={page.items}
          totalRecords={page.totalCount}
          pageNumber={pageNumber}
          pageSize={pageSize}
          onPageChange={setPageNumber}
          onPageSizeChange={(size) => {
            setPageSize(size);
            setPageNumber(1);
          }}
          autoRefresh={false}
          loading={loading}
          rowId={(item) => item.ExtentId}
          emptyMessage={t('storage.unreadable.none')}
          columns={[
            { key: 'object', label: t('storage.unreadable.object'), render: (item) => <Subject item={item} /> },
            {
              key: 'state',
              label: t('storage.unreadable.state'),
              render: (item) => <Badge tone={item.IsLost ? 'danger' : 'warning'}>{t(item.IsLost ? 'storage.unreadable.lost' : 'storage.unreadable.waiting')}</Badge>,
            },
            {
              key: 'shards',
              label: t('storage.unreadable.shards'),
              align: 'right',
              render: (item) => t('storage.unreadable.shardsOf', { readable: item.ReadableShards, needed: item.NeededShards }),
            },
            { key: 'size', label: t('storage.unreadable.size'), align: 'right', render: (item) => formatters.bytes(item.SizeBytes) },
            { key: 'created', label: t('storage.unreadable.written'), render: (item) => <When value={item.CreatedUtc} /> },
            { key: 'extent', label: t('storage.unknownFiles.extent'), render: (item) => <CopyableId value={item.ExtentId} /> },
          ]}
        />
      ) : null}
    </Modal>
  );
}

/** The button that opens the list, for every place that says that something cannot be read. */
export default function UnreadableObjectsButton() {
  const { t } = useTranslation();
  const [isOpen, setIsOpen] = useState(false);
  return (
    <>
      <button type="button" className="link-button" onClick={() => setIsOpen(true)}>
        {t('storage.unreadable.open')}
      </button>
      {isOpen ? <UnreadableObjectsDialog onClose={() => setIsOpen(false)} /> : null}
    </>
  );
}
