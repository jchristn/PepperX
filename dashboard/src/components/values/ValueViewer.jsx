/**
 * The value viewer (M16-05): reads one key and shows it with the viewer for its type, paged for the
 * types the server pages, with a text or base64 toggle (binary-safe) and copy-as-envelope.
 *
 * Paging uses the server's member `offset` and `count`, so a million-member hash costs one page.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { PAGED_TYPES, base64ToText, bytesToBase64, envelopeForWrite, textToBase64, utf8OrNull } from '@utils/valueTypes.js';
import CopyButton from '../CopyButton.jsx';
import EmptyState, { ErrorBanner, LoadingState } from '../EmptyState.jsx';
import TablePagination from '../TablePagination.jsx';
import { ColumnsSlotContext } from '../ColumnsControl.jsx';
import { Badge } from '../Badges.jsx';
import { RefreshIcon } from '../Icons.jsx';
import { useValueTypeLabel } from '../DataTypePanels.jsx';
import { HashViewer, ListViewer, SetViewer, SortedSetViewer, StreamViewer, StringViewer } from './CollectionViewers.jsx';
import JsonTree from './JsonTree.jsx';
import { CountMinViewer, FilterViewer, TDigestViewer, TopKViewer } from './SketchViewers.jsx';
import TimeSeriesViewer from './TimeSeriesViewer.jsx';
import VectorSetViewer from './VectorSetViewer.jsx';

/**
 * Build the function that turns one stored string (or byte array) into what the viewer shows, given
 * the envelope's encoding and the operator's base64 choice. Returns `{ text, binary }`; `binary` marks a
 * value shown as base64 because its bytes are not UTF-8.
 */
export function makeShow(encoding, asBase64) {
  return (value) => {
    if (value instanceof Uint8Array) {
      if (asBase64) return { text: bytesToBase64(value), binary: false };
      const text = utf8OrNull(value);
      return text === null ? { text: bytesToBase64(value), binary: true } : { text, binary: false };
    }
    const string = value === null || value === undefined ? '' : String(value);
    if (encoding === 'Base64') {
      if (asBase64) return { text: string, binary: false };
      const text = base64ToText(string);
      return text === null ? { text: string, binary: true } : { text, binary: false };
    }
    return asBase64 ? { text: textToBase64(string), binary: false } : { text: string, binary: false };
  };
}

/** Types whose viewers ask the live key questions through commands (BF.EXISTS, TS.RANGE, VSIM, ...). */
const LIVE_COMMAND_TYPES = new Set(['BloomFilter', 'CuckooFilter', 'CountMinSketch', 'TopK', 'TimeSeries', 'VectorSet']);

/**
 * `read(options)`, when given, replaces the live read (a snapshot's copy of the key, `ApiClient.readSnapshotValue`).
 * Such a value is a still picture: the types whose viewers send commands to the live key are shown as their JSON
 * envelope instead, and a string is not asked for its HyperLogLog count.
 */
export default function ValueViewer({ container, objectKey, valueType = null, onLoaded = null, read = null }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  const typeLabel = useValueTypeLabel();

  const [pageNumber, setPageNumber] = useState(1);
  const [pageSize, setPageSize] = useState(50);
  const [asBase64, setAsBase64] = useState(false);
  const [columnsSlot, setColumnsSlot] = useState(null);
  const [data, setData] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);

  const paged = valueType ? PAGED_TYPES.has(valueType) : true;

  const load = useCallback(async () => {
    if (!client || !container || objectKey === null || objectKey === undefined) return;
    setLoading(true);
    setError(null);
    try {
      const offset = (pageNumber - 1) * pageSize;
      const options = paged ? { offset, count: pageSize, valueType } : { valueType };
      const result = read ? await read(options) : await client.readValue(container, objectKey, options);
      setData(result);
      onLoaded?.(result);
    } catch (caught) {
      setError(caught);
      setData(null);
    } finally {
      setLoading(false);
    }
    // onLoaded is a notification callback; re-reading because its identity changed would loop.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [client, container, objectKey, pageNumber, pageSize, valueType, paged, read]);

  useEffect(() => {
    void load();
  }, [load]);

  useEffect(() => {
    setPageNumber(1);
  }, [container, objectKey]);

  if (loading && !data) return <LoadingState />;
  if (error) {
    return error.status === 404 ? (
      <EmptyState title={t('viewer.gone')} message={t('viewer.goneHint')} />
    ) : (
      <ErrorBanner error={error} onRetry={() => void load()} />
    );
  }
  if (!data) return null;

  const envelope = data.kind === 'envelope' ? data.envelope : null;
  const type = data.valueType ?? envelope?.Type ?? 'String';
  const show = makeShow(envelope?.Encoding ?? 'Utf8', asBase64);
  const offset = (pageNumber - 1) * pageSize;
  const total = envelope?.Count ?? data.memberCount ?? 0;
  const isPaged = Boolean(envelope) && PAGED_TYPES.has(type);
  const props = { envelope, show, offset, container, objectKey };

  let body;
  switch (read && LIVE_COMMAND_TYPES.has(type) ? 'Snapshot' : type) {
    case 'Snapshot':
      body = <JsonTree value={envelope?.Value ?? envelope} />;
      break;
    case 'String':
      body = <StringViewer value={data} show={show} container={container} objectKey={objectKey} live={!read} />;
      break;
    case 'Hash':
      body = <HashViewer {...props} />;
      break;
    case 'List':
      body = <ListViewer {...props} />;
      break;
    case 'Set':
      body = <SetViewer {...props} />;
      break;
    case 'SortedSet':
      body = <SortedSetViewer {...props} />;
      break;
    case 'Stream':
      body = <StreamViewer {...props} />;
      break;
    case 'Json':
      body = <JsonTree value={envelope.Value} />;
      break;
    case 'BloomFilter':
    case 'CuckooFilter':
      body = <FilterViewer {...props} />;
      break;
    case 'CountMinSketch':
      body = <CountMinViewer {...props} />;
      break;
    case 'TopK':
      body = <TopKViewer {...props} />;
      break;
    case 'TDigest':
      body = <TDigestViewer {...props} />;
      break;
    case 'TimeSeries':
      body = <TimeSeriesViewer {...props} />;
      break;
    case 'VectorSet':
      body = <VectorSetViewer {...props} />;
      break;
    default:
      body = <pre className="value-pre">{JSON.stringify(envelope, null, 2)}</pre>;
  }

  const copyText = envelope ? JSON.stringify(envelopeForWrite(envelope), null, 2) : null;

  return (
    <div className="value-viewer">
      <div className="viewer-toolbar">
        <Badge tone="info">{typeLabel(type)}</Badge>
        {envelope ? <span className="muted">{t('viewer.memberTotal', { count: total, formatted: formatters.number(total) })}</span> : null}
        {data.version !== null && data.version !== undefined ? (
          <span className="muted">{t('viewer.version', { version: data.version })}</span>
        ) : null}
        {envelope?.Truncated ? <Badge tone="warning">{t('viewer.truncated')}</Badge> : null}
        <span className="viewer-toolbar-spacer" />
        <label className="checkbox-row" htmlFor="viewer-base64">
          <input id="viewer-base64" type="checkbox" checked={asBase64} onChange={(event) => setAsBase64(event.target.checked)} />
          <span>{t('viewer.base64')}</span>
        </label>
        {copyText ? (
          <CopyButton value={copyText} title={t('viewer.copyEnvelope')} />
        ) : null}
        <button type="button" className="button-secondary" onClick={() => void load()} disabled={loading} title={t('common.refresh')}>
          <RefreshIcon size={14} />
          {t('common.refresh')}
        </button>
      </div>

      {envelope?.Encoding === 'Base64' && !asBase64 ? <p className="field-hint">{t('viewer.binaryEnvelope')}</p> : null}

      {isPaged ? (
        <TablePagination
          totalRecords={total}
          pageNumber={pageNumber}
          pageSize={pageSize}
          onPageChange={setPageNumber}
          onPageSizeChange={(size) => {
            setPageSize(size);
            setPageNumber(1);
          }}
          onRefresh={() => void load()}
          autoRefresh={false}
          disabled={loading}
          columnsSlotRef={setColumnsSlot}
        />
      ) : null}

      <ColumnsSlotContext.Provider value={isPaged ? columnsSlot : null}>
        <div className="viewer-body">{body}</div>
      </ColumnsSlotContext.Provider>
    </div>
  );
}
