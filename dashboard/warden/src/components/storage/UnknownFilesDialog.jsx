/**
 * Files on storage nodes that the database does not know, and the only way to delete them.
 *
 * After a database restore such files can be data, so that comes first, with the way to bring them back. The server
 * never deletes them by itself, and it refuses without a confirmation; the refusal carries what would be deleted, which
 * is shown for the typed confirmation.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { CopyableId } from '@components/CopyButton.jsx';
import { ErrorBanner, LoadingState } from '@components/EmptyState.jsx';
import { Field, FilterGrid } from '@components/FilterBar.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import TableFrame from '@components/TableFrame.jsx';
import { errorText } from '@utils/storage.js';
import { When } from './Meters.jsx';
import { DialogBanner } from './StorageActionDialog.jsx';
import { orElse } from './loaders.js';

/** Typed in every language, so that instructions and habits carry over. */
const WORD = 'delete';
const DEFAULT_HOURS = 48;
const MAX_HOURS = 87600;
const TYPING_PAUSE_MS = 400;

export default function UnknownFilesDialog({ open, nodes, volumes, labelOf, onClose, onStarted }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const [minHours, setMinHours] = useState(24);
  const [nodeId, setNodeId] = useState('');
  const [hours, setHours] = useState(String(DEFAULT_HOURS));
  const [pageNumber, setPageNumber] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  // The last answer, with the choice that it belongs to; null until there is one.
  const [found, setFound] = useState(null);
  const [error, setError] = useState(null);
  const [refusal, setRefusal] = useState(null);
  const [loading, setLoading] = useState(false);
  const [typed, setTyped] = useState('');
  const [busy, setBusy] = useState(false);

  const olderThan = Number(hours);
  const choice = `${nodeId}/${olderThan}`;
  const lastRequest = useRef(0);
  const isValid = hours !== '' && Number.isInteger(olderThan) && olderThan >= minHours && olderThan <= MAX_HOURS;

  useEffect(() => {
    if (!open) return;
    setNodeId('');
    setHours(String(DEFAULT_HOURS));
    setPageNumber(1);
    setFound(null);
    setError(null);
    setTyped('');
    setRefusal(null);
    void orElse(client.distributedSettings()).then((settings) => {
      if (!settings?.orphanGraceSeconds) return;
      const least = Math.ceil(settings.orphanGraceSeconds / 3600);
      setMinHours(least);
      setHours((previous) => String(Math.max(least, Number(previous) || 0)));
    });
  }, [open, client]);

  const load = useCallback(async () => {
    lastRequest.current += 1;
    const request = lastRequest.current;
    setLoading(true);
    try {
      const [page, refused] = await Promise.all([
        client.orphanShards({
          pageSize,
          skip: (pageNumber - 1) * pageSize,
          storageNodeId: nodeId,
          createdBeforeUtc: new Date(Date.now() - olderThan * 3600000).toISOString(),
          ordering: 'CreatedAscending',
        }),
        // Without a confirmation this deletes nothing: it answers the numbers that a purge with these values would have.
        client.purgeOrphans({ storageNodeId: nodeId, olderThanHours: olderThan }).then(
          () => null,
          (caught) => (caught.errorType === 'DataLossConfirmationRequired' ? caught.context : null),
        ),
      ]);
      if (request !== lastRequest.current) return;
      setFound({ choice, page, matching: refused });
      setError(null);
    } catch (caught) {
      if (request === lastRequest.current) setError(caught);
    } finally {
      if (request === lastRequest.current) setLoading(false);
    }
  }, [client, pageNumber, pageSize, nodeId, olderThan, choice]);

  useEffect(() => {
    if (!open || !isValid) return undefined;
    // A short pause, so that typing 168 does not ask for 1 and 16.
    const timer = window.setTimeout(() => void load(), TYPING_PAUSE_MS);
    return () => window.clearTimeout(timer);
  }, [open, isValid, load]);

  const page = found?.page;
  const matching = found?.matching;
  const files = matching?.Files ?? page?.totalCount ?? 0;
  // Nothing is deleted that the numbers on screen do not cover.
  const isShown = found?.choice === choice;
  const isSearching = !isShown && isValid && !error;
  let summary = null;
  if (isSearching) summary = t('storage.unknownFiles.searching');
  else if (isShown && matching) summary = t('storage.unknownFiles.message', { count: matching.Files, bytes: formatters.bytes(matching.Bytes) });
  else if (isShown) summary = t('storage.unknownFiles.matching', { count: files });
  const canDelete = isValid && isShown && typed === WORD && files > 0 && !busy && !loading;

  const submit = async () => {
    if (!canDelete) return;
    setBusy(true);
    setRefusal(null);
    try {
      const job = await client.purgeOrphans({ storageNodeId: nodeId, olderThanHours: olderThan, confirm: true });
      notify(t('storage.unknownFiles.started'), 'success');
      onStarted(job);
    } catch (caught) {
      setRefusal(caught);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onClose}
      size="large"
      title={t('storage.unknownFiles.title')}
      subtitle={t('storage.unknownFiles.subtitle')}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-danger" onClick={() => void submit()} disabled={!canDelete} aria-describedby={refusal ? 'unknown-files-refusal' : undefined}>
            {busy ? t('common.loading') : t('storage.unknownFiles.confirm')}
          </KeepFocusButton>
        </>
      }
    >
      {refusal ? (
        <DialogBanner id="unknown-files-refusal">{errorText(t, refusal, { conflict: t('storage.unknownFiles.running') })}</DialogBanner>
      ) : null}
      <DialogBanner tone="warning">
        <p>{t('storage.unknownFiles.restored')}</p>
        <Link to="/node/capacity">{t('storage.unknownFiles.openCapacity')}</Link>
      </DialogBanner>
      <p>{t('storage.unknownFiles.leftover')}</p>
      <FilterGrid>
        <Field id="unknown-files-node" label={t('storage.unknownFiles.storageNode')}>
          <select
            id="unknown-files-node"
            value={nodeId}
            onChange={(event) => {
              setNodeId(event.target.value);
              setPageNumber(1);
            }}
          >
            <option value="">{t('storage.unknownFiles.allNodes')}</option>
            {nodes.map((node) => (
              <option key={node.Id} value={node.Id}>
                {labelOf(node.Id)}
              </option>
            ))}
          </select>
        </Field>
        <Field
          id="unknown-files-hours"
          label={t('storage.unknownFiles.olderThan')}
          hint={t('storage.unknownFiles.olderThanHint', { min: minHours })}
          error={isValid ? null : t('storage.unknownFiles.olderThanHint', { min: minHours })}
        >
          <input
            id="unknown-files-hours"
            type="number"
            min={minHours}
            max={MAX_HOURS}
            value={hours}
            onChange={(event) => {
              setHours(event.target.value);
              setPageNumber(1);
            }}
          />
        </Field>
      </FilterGrid>
      <ErrorBanner error={error} onRetry={() => void load()} />
      <p role="status">{summary}</p>
      {!page && isSearching ? <LoadingState /> : null}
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
          loading={loading || isSearching}
          rowId={(item) => `${item.VolumeId}/${item.ExtentId}/${item.ShardIndex}/${item.Generation}`}
          emptyMessage={t('common.none')}
          columns={[
            { key: 'node', label: t('storage.unknownFiles.storageNode'), render: (item) => labelOf(item.StorageNodeId) },
            { key: 'volume', label: t('storage.unknownFiles.volume'), render: (item) => <span className="mono volume-path">{volumes.get(item.VolumeId)?.Path ?? item.VolumeId}</span> },
            { key: 'extent', label: t('storage.unknownFiles.extent'), render: (item) => <CopyableId value={item.ExtentId} /> },
            { key: 'size', label: t('storage.unknownFiles.size'), align: 'right', render: (item) => formatters.bytes(item.SizeBytes) },
            { key: 'written', label: t('storage.unknownFiles.lastWrite'), render: (item) => <When value={item.LastWriteUtc} /> },
          ]}
        />
      ) : null}
      {files > 0 ? (
        <div className="form-field">
          <label htmlFor="unknown-files-word" className="as-typed">{t('storage.unknownFiles.type', { word: WORD })}</label>
          <input
            id="unknown-files-word"
            type="text"
            value={typed}
            autoComplete="off"
            spellCheck={false}
            onChange={(event) => setTyped(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter') void submit();
            }}
          />
        </div>
      ) : null}
    </Modal>
  );
}
