/**
 * Objects inside one container: browse, filter, upload, inspect, and delete.
 *
 * Mounts two ways from one component. At `containers/:container` the container is the route param:
 * the drill-down from the container list. At `/objects` it is a discrete page with a container
 * dropdown, and the choice is mirrored in `?container=` so a refresh or a shared link lands on the
 * same container. Either way the object-management UI below is identical.
 *
 * Metadata editing rewrites the object with its existing payload, because extents are immutable:
 * there is no in-place metadata update to expose, and pretending otherwise would misrepresent what
 * the store does.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { MISSING_VALUE } from '../i18n/formatters.js';
import ActionMenu from '@components/ActionMenu.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { ContainerConnectModal } from '@components/ContainerConnect.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import { EditMetadataModal, ExpiryValue } from '@components/ObjectModals.jsx';
import ObjectValueModal from '@components/values/ObjectValueModal.jsx';
import EnvelopeEditor from '@components/values/EnvelopeEditor.jsx';
import CommandConsole from '@components/values/CommandConsole.jsx';
import Collapsible from '@components/Collapsible.jsx';
import { Badge } from '@components/Badges.jsx';
import { useValueTypeLabel } from '@components/DataTypePanels.jsx';
import { downloadName, saveObject } from '@utils/download.js';
import { VALUE_TYPES } from '@utils/valueTypes.js';
import { fileRef, filesPath } from '@utils/files.js';
import { emptyKeyGate, formatKeyRef, isEmptyKey, keyId, objectKeyOf } from '@utils/keys.js';
import KeyLabel from '@components/KeyLabel.jsx';
import Modal from '@components/Modal.jsx';
import PageHeader, { Card, Metric } from '@components/PageHeader.jsx';
import ContainerTabs from '@components/snapshots/ContainerTabs.jsx';
import TableFrame from '@components/TableFrame.jsx';
import EmptyState, { ErrorBanner } from '@components/EmptyState.jsx';
import { ChipInput, Field, FilterActions, FilterGrid, TagEditor, cleanTags } from '@components/FilterBar.jsx';
import { ContainerIcon, PlusIcon, UploadIcon } from '@components/Icons.jsx';
import { ContainerUrls, ObjectUrlModal, useS3Base } from '@components/ObjectUrls.jsx';
import { restContainerUrl, restObjectUrl, s3ContainerUrl, s3ObjectUrl } from '@utils/objectUrls.js';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import { persistedPageSize } from '@components/TablePagination.jsx';
import { ObjectVersionsModal, VersionListing, useVersionPermissions, versionHistoryGate } from '@components/Versioning.jsx';
import { isVersioned } from '@utils/api.js';
import { writeExpiryOptions } from '@utils/expiry.js';
import { ObjectAttributesFields } from '@components/ObjectAttributes.jsx';
import { DEFAULT_MAX_USER_METADATA_BYTES, buildContentHeaders, buildUserMetadata } from '@utils/objectAttributes.js';

const EMPTY_ATTRIBUTES = { contentDisposition: '', cacheControl: '', contentEncoding: '', contentLanguage: '', expiresHeader: '', metadata: [] };

const EMPTY_FILTERS = { prefix: '', labels: [], tags: {}, valueType: '' };

/** A dropped file's bytes. `Blob.arrayBuffer` where the browser has it, otherwise a `FileReader`. */
export function readFileBytes(file) {
  if (typeof file.arrayBuffer === 'function') return file.arrayBuffer().then((buffer) => new Uint8Array(buffer));
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(new Uint8Array(reader.result));
    reader.onerror = () => reject(reader.error);
    reader.readAsArrayBuffer(file);
  });
}

export default function ObjectsView() {
  const { t } = useTranslation();
  // Two entry points share this view: the `containers/:container` drill-down (route param) and the
  // discrete `/objects` page (dropdown-driven, reflected in `?container=`).
  const { container: routeContainer } = useParams();
  const [searchParams, setSearchParams] = useSearchParams();
  const discrete = routeContainer === undefined;
  const container = discrete ? searchParams.get('container') || '' : routeContainer;

  const { client, notify, mayDelete } = useApp();
  const navigate = useNavigate();
  const formatters = useFormatters();
  const typeLabel = useValueTypeLabel();
  const versionPermissions = useVersionPermissions();

  // `?valueType=` presets the type filter (the Home and Capacity tiles link here with it) and `?key=`
  // opens that key's viewer (the top-keys table links here with it).
  const linkedType = VALUE_TYPES.includes(searchParams.get('valueType')) ? searchParams.get('valueType') : '';
  // A linked key is `?key=` (text, `""` included) or `?keyBase64=` for a binary key (D39).
  const linkedKeyBase64 = searchParams.get('keyBase64');
  const linkedKey = linkedKeyBase64 !== null ? null : searchParams.get('key');
  // `?prefix=` presets the prefix filter: a folder of the Files tab links here with it.
  const linkedPrefix = searchParams.get('prefix') ?? '';

  const [filters, setFilters] = useState(() => ({ ...EMPTY_FILTERS, valueType: linkedType, prefix: linkedPrefix }));
  const [page, setPage] = useState({ items: [], totalCount: 0 });
  const [pageNumber, setPageNumber] = useState(1);
  const [pageSize, setPageSize] = useState(() => persistedPageSize('objects', 25));
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);

  // The container list feeds the discrete dropdown; statistics drive the KPI cards. Both are
  // supplementary; a failure leaves the object management below fully usable.
  const [containers, setContainers] = useState([]);
  const [stats, setStats] = useState(null);

  const [uploadOpen, setUploadOpen] = useState(false);
  const [detail, setDetail] = useState(null);
  const [detailTab, setDetailTab] = useState(null);
  const [jsonTarget, setJsonTarget] = useState(null);
  const [editTarget, setEditTarget] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);
  const [urlTarget, setUrlTarget] = useState(null);
  const [connectOpen, setConnectOpen] = useState(false);
  const s3Base = useS3Base();

  // Drag and drop: files dropped on the page are uploaded into the container, each under its file name.
  const [dragging, setDragging] = useState(false);
  const [dropProgress, setDropProgress] = useState(null);
  const dragDepth = useRef(0);

  // Versioning (S3_VERSIONING_PLAN.md V14): the container record says whether it keeps versions; "Show versions"
  // swaps the object table for the version listing, and `versionsTarget` is the key whose history is open.
  const [containerRecord, setContainerRecord] = useState(null);
  const [showVersions, setShowVersions] = useState(false);
  const [appliedPrefix, setAppliedPrefix] = useState(linkedPrefix);
  const [versionsTarget, setVersionsTarget] = useState(null);
  const versioned = isVersioned(containerRecord) && versionPermissions.read;

  const load = useCallback(
    async (nextFilters = filters, nextPageNumber = pageNumber, nextPageSize = pageSize) => {
      if (!client || !container) return;
      setLoading(true);
      setError(null);
      try {
        const result = await client.enumerateObjects(container, {
          ...nextFilters,
          tags: cleanTags(nextFilters.tags),
          valueTypes: nextFilters.valueType ? [nextFilters.valueType] : undefined,
          pageSize: nextPageSize,
          skip: (nextPageNumber - 1) * nextPageSize,
          ordering: 'CreatedDescending',
        });
        setPage(result);
      } catch (caught) {
        setError(caught);
      } finally {
        setLoading(false);
      }
    },
    [client, container, filters, pageNumber, pageSize],
  );

  useEffect(() => {
    if (!client || !discrete) return;
    client
      .enumerateContainers({ pageSize: 100 })
      .then((result) => setContainers(result.items))
      .catch(() => setContainers([]));
  }, [client, discrete]);

  useEffect(() => {
    if (!client) return;
    client.statistics().then(setStats).catch(() => setStats(null));
  }, [client]);

  const selectContainer = (name) => {
    const next = new URLSearchParams(searchParams);
    if (name) next.set('container', name);
    else next.delete('container');
    // A preset filter was for the container it came with.
    next.delete('prefix');
    setSearchParams(next, { replace: true });
  };

  useEffect(() => {
    setShowVersions(false);
    setAppliedPrefix(linkedPrefix);
    setVersionsTarget(null);
    if (!client || !container) {
      setContainerRecord(null);
      return;
    }
    let alive = true;
    // A failure (or a client without the route) leaves the page as for an unversioned container.
    Promise.resolve()
      .then(() => client.readContainer(container))
      .then((record) => alive && setContainerRecord(record))
      .catch(() => alive && setContainerRecord(null));
    return () => {
      alive = false;
    };
  }, [client, container, linkedPrefix]);

  useEffect(() => {
    setFilters({ ...EMPTY_FILTERS, valueType: linkedType, prefix: linkedPrefix });
    setPageNumber(1);
    // Reload from scratch when the container changes; the filter state above is intentionally reset.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [container, linkedPrefix]);

  // Open the linked key once its container is known. Its metadata carries the value type.
  useEffect(() => {
    if (!client || !container || (linkedKey === null && linkedKeyBase64 === null)) return;
    if (linkedKey === '') {
      // The empty key has no object route (D40); open its console with what the link knows.
      setDetailTab('console');
      setDetail({ Key: '' });
      return;
    }
    client
      .readObjectMetadata(container, linkedKey !== null ? linkedKey : { Key: null, KeyBase64: linkedKeyBase64 })
      .then(setDetail)
      .catch((caught) => notify(caught.message, 'danger'));
  }, [client, container, linkedKey, linkedKeyBase64, notify]);

  const [editorTarget, setEditorTarget] = useState(null);

  useEffect(() => {
    void load(filters, pageNumber, pageSize);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [client, container, pageNumber, pageSize]);

  const openDetail = async (item) => {
    // Object routes refuse the empty key (D40); its row opens on the console tab instead.
    if (isEmptyKey(objectKeyOf(item))) {
      openEmptyKeyConsole(item);
      return;
    }
    try {
      const full = await client.readObjectMetadata(container, objectKeyOf(item));
      setDetail(full);
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const openEmptyKeyConsole = (item) => {
    setDetailTab('console');
    setDetail(item);
  };

  // After an expiry change, re-read the object so the detail shows the new expiry. A 404 means the
  // object expired on the spot (a TTL or date in the past) or was already gone, so the view closes.
  const refreshDetail = async (key) => {
    try {
      setDetail(await client.readObjectMetadata(container, key));
    } catch (caught) {
      setDetail(null);
      if (caught.status !== 404) notify(caught.message, 'danger');
    }
    await load();
  };

  // View JSON needs the full metadata, including the freeform Object the list query omits.
  const openJson = async (item) => {
    try {
      setJsonTarget(await client.readObjectMetadata(container, objectKeyOf(item)));
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  // Edit must load the full metadata first. The enumeration row omits the freeform Object, so
  // editing from it and saving would clear an object that actually exists.
  const openEdit = async (item) => {
    try {
      setEditTarget(await client.readObjectMetadata(container, objectKeyOf(item)));
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  // The editor replaces the whole value, so it starts from a full read (every member), not a page.
  const openValueEditor = async (item) => {
    try {
      const value = await client.readValue(container, objectKeyOf(item), { valueType: item.ValueType });
      if (value.kind !== 'envelope') return;
      if (value.envelope?.Truncated) {
        notify(t('editor.tooLarge'), 'warning');
        return;
      }
      setEditorTarget({ key: objectKeyOf(item), envelope: value.envelope });
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const closeDetail = () => {
    setDetail(null);
    setDetailTab(null);
    if (linkedKey !== null || linkedKeyBase64 !== null) {
      const next = new URLSearchParams(searchParams);
      next.delete('key');
      next.delete('keyBase64');
      setSearchParams(next, { replace: true });
    }
  };

  const submitDelete = async () => {
    try {
      await client.deleteObject(container, objectKeyOf(deleteTarget));
      setDeleteTarget(null);
      notify(t('common.delete'), 'success');
      await load();
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const uploadDropped = async (files) => {
    if (!files.length || !container || dropProgress) return;
    const failed = [];
    setDropProgress({ done: 0, total: files.length });
    for (let index = 0; index < files.length; index += 1) {
      const file = files[index];
      try {
        const bytes = await readFileBytes(file);
        await client.writeObject(container, file.name, bytes, { contentType: file.type || 'application/octet-stream' });
      } catch (caught) {
        failed.push(`${file.name}: ${caught?.message || t('table.bulkUnknownError')}`);
      }
      setDropProgress({ done: index + 1, total: files.length });
    }
    setDropProgress(null);
    const uploaded = files.length - failed.length;
    if (uploaded) notify(t('objects.dropUploaded', { count: uploaded, container }), failed.length ? 'warning' : 'success');
    if (failed.length) notify(t('objects.dropFailed', { count: failed.length, list: failed.join('; ') }), 'danger');
    setPageNumber(1);
    await load(filters, 1, pageSize);
  };

  const hasFiles = (event) => Array.from(event.dataTransfer?.types ?? []).includes('Files');
  const dropHandlers = container
    ? {
        onDragEnter: (event) => {
          if (!hasFiles(event)) return;
          event.preventDefault();
          dragDepth.current += 1;
          setDragging(true);
        },
        onDragOver: (event) => {
          if (!hasFiles(event)) return;
          event.preventDefault();
          event.dataTransfer.dropEffect = 'copy';
        },
        onDragLeave: (event) => {
          if (!hasFiles(event)) return;
          dragDepth.current = Math.max(0, dragDepth.current - 1);
          if (dragDepth.current === 0) setDragging(false);
        },
        onDrop: (event) => {
          if (!hasFiles(event)) return;
          event.preventDefault();
          dragDepth.current = 0;
          setDragging(false);
          void uploadDropped(Array.from(event.dataTransfer.files ?? []));
        },
      }
    : {};

  const columns = [
    { key: 'Key', label: t('objects.key'), render: (item) => <KeyLabel item={item} className="mono link-text" /> },
    {
      key: 'ValueType',
      label: t('objects.valueType'),
      render: (item) => <Badge tone={item.ValueType && item.ValueType !== 'String' ? 'info' : 'neutral'}>{typeLabel(item.ValueType || 'String')}</Badge>,
    },
    {
      key: 'MemberCount',
      label: t('objects.members'),
      tooltip: t('objects.membersTooltip'),
      defaultHidden: true,
      align: 'right',
      render: (item) =>
        item.ValueType && item.ValueType !== 'String' ? formatters.number(item.MemberCount) : <span className="muted">{MISSING_VALUE}</span>,
    },
    {
      key: 'SizeBytes',
      label: t('objects.size'),
      align: 'right',
      render: (item) => formatters.bytes(item.SizeBytes),
    },
    { key: 'ContentType', label: t('objects.contentType'), defaultHidden: true, render: (item) => item.ContentType || <span className="muted">—</span> },
    {
      key: 'Labels',
      label: t('objects.labels'),
      defaultHidden: true,
      render: (item) =>
        item.Labels?.length ? (
          <span className="chip-list">
            {item.Labels.slice(0, 3).map((label) => (
              <span className="chip is-static" key={label}>
                {label}
              </span>
            ))}
            {item.Labels.length > 3 ? <span className="muted">+{item.Labels.length - 3}</span> : null}
          </span>
        ) : (
          <span className="muted">{t('common.none')}</span>
        ),
    },
    {
      key: 'CreatedUtc',
      label: t('objects.created'),
      render: (item) => <span title={formatters.dateTime(item.CreatedUtc)}>{formatters.relative(item.CreatedUtc)}</span>,
    },
    {
      key: 'ExpiresUtc',
      label: t('expiry.label'),
      defaultHidden: true,
      render: (item) => <ExpiryValue value={item.ExpiresUtc} compact />,
    },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (item) => {
        // The empty key cannot be addressed by object routes (D40): those actions are disabled and the
        // console, which can send "Key": "", is offered instead.
        const gate = emptyKeyGate(objectKeyOf(item), t);
        return (
          <ActionMenu
            items={[
              ...(isEmptyKey(objectKeyOf(item))
                ? [{ key: 'console', label: t('keys.openConsole'), onClick: () => openEmptyKeyConsole(item) }]
                : []),
              { key: 'view', label: t('common.view'), onClick: () => void openDetail(item), ...gate },
              ...(item.ValueType && item.ValueType !== 'String'
                ? [{ key: 'editValue', label: t('editor.editValue'), onClick: () => void openValueEditor(item), ...gate }]
                : []),
              { key: 'edit', label: t('common.edit'), onClick: () => void openEdit(item), ...gate },
              { key: 'json', label: t('common.viewJson'), onClick: () => void openJson(item), ...gate },
              { key: 'files', label: t('files.openInFiles'), onClick: () => navigate(filesPath(container, fileRef(objectKeyOf(item)))), ...gate },
              {
                key: 'versions',
                label: t('versioning.versions'),
                hidden: !versioned,
                onClick: () => setVersionsTarget(objectKeyOf(item)),
                ...versionHistoryGate(objectKeyOf(item), t),
              },
              {
                key: 'download',
                label: t('objects.downloadPayload'),
                onClick: () =>
                  void saveObject(
                    client,
                    client.objectUrl(container, objectKeyOf(item)),
                    downloadName(objectKeyOf(item), { isEnvelope: Boolean(item.ValueType) && item.ValueType !== 'String' }),
                    item.SizeBytes,
                  ).catch((caught) => notify(t('objects.downloadFailed', { message: caught.message }), 'danger')),
                ...gate,
              },
              {
                key: 'restUrl',
                label: t('objectUrls.getRest'),
                title: t('objectUrls.getRestTooltip'),
                onClick: () =>
                  setUrlTarget({ kind: 'rest', name: formatKeyRef(objectKeyOf(item)).text, url: restObjectUrl(client, container, objectKeyOf(item)) }),
                ...gate,
              },
              (() => {
                const url = s3ObjectUrl(s3Base, container, objectKeyOf(item));
                return {
                  key: 's3Url',
                  label: t('objectUrls.getS3'),
                  title: t('objectUrls.getS3Tooltip'),
                  disabled: !url,
                  reason: url ? undefined : s3Base ? t('objectUrls.noS3Key') : t('objectUrls.noS3Listener'),
                  onClick: () => setUrlTarget({ kind: 's3', name: formatKeyRef(objectKeyOf(item)).text, url }),
                };
              })(),
              { key: 'delete', label: t('common.delete'), variant: 'danger', onClick: () => setDeleteTarget(item), ...gate },
            ]}
          />
        );
      },
    },
  ];

  // The selected container's rollup comes from the statistics envelope, which carries a per-container
  // object count and size: cheaper and more complete than re-reading the container here.
  const containerStats = container ? (stats?.Containers ?? []).find((entry) => entry.Name === container) : null;

  return (
    <div className={`page objects-page${dragging ? ' is-dragging' : ''}`} {...dropHandlers}>
      {dragging ? (
        <div className="drop-overlay" aria-hidden="true">
          <UploadIcon size={28} />
          <span>{t('objects.dropHere', { container })}</span>
        </div>
      ) : null}
      <PageHeader
        breadcrumb={discrete ? null : <Link to="/data/containers">{t('nav.containers')}</Link>}
        title={discrete ? t('objects.pageTitle') : t('objects.title', { container })}
        subtitle={t('objects.subtitle')}
        actions={
          container ? (
            <>
              {versioned ? (
                <label className="checkbox-row" htmlFor="objects-show-versions">
                  <input
                    id="objects-show-versions"
                    type="checkbox"
                    checked={showVersions}
                    onChange={(event) => setShowVersions(event.target.checked)}
                  />
                  <span>{t('versioning.showVersions')}</span>
                </label>
              ) : null}
              <button type="button" className="button-secondary" onClick={() => setConnectOpen(true)}>
                {t('clients.howToConnect')}
              </button>
              <button type="button" className="button-secondary" onClick={() => setEditorTarget({ key: null, envelope: null })}>
                <PlusIcon size={16} />
                {t('editor.newValue')}
              </button>
              <button type="button" className="button-primary" onClick={() => setUploadOpen(true)} title={t('objects.uploadTooltip')}>
                <UploadIcon size={16} />
                {t('objects.upload')}
              </button>
            </>
          ) : null
        }
      />

      <ContainerConnectModal container={connectOpen ? container : null} respIndex={containerRecord?.RespDatabaseIndex} onClose={() => setConnectOpen(false)} />

      {discrete ? null : <ContainerTabs container={container} />}

      <ErrorBanner error={error} onRetry={() => void load()} />

      {container ? (
        <div className="objects-drop-hint">
          <ContainerUrls restUrl={restContainerUrl(client, container)} s3Url={s3ContainerUrl(s3Base, container)} />
          <span className="muted" title={t('objects.dropHintTooltip')}>
            {dropProgress ? t('objects.dropProgress', { done: dropProgress.done, total: dropProgress.total }) : t('objects.dropHint')}
          </span>
        </div>
      ) : null}

      {container ? (
        <div className="metric-grid">
          <Metric label={t('objects.kpiObjects')} value={formatters.number(containerStats?.ObjectCount ?? page.totalCount)} />
          <Metric label={t('objects.kpiSize')} value={containerStats ? formatters.bytes(containerStats.TotalBytes) : '—'} />
          <Metric label={t('objects.kpiContainers')} value={stats ? formatters.number(stats.ContainerCount) : '—'} />
          <Metric label={t('objects.kpiStored')} value={stats ? formatters.bytes(stats.TotalBytes) : '—'} />
        </div>
      ) : (
        <div className="metric-grid">
          <Metric label={t('objects.kpiContainers')} value={stats ? formatters.number(stats.ContainerCount) : '—'} />
          <Metric label={t('objects.kpiObjects')} value={stats ? formatters.number(stats.ObjectCount) : '—'} />
          <Metric label={t('objects.kpiStored')} value={stats ? formatters.bytes(stats.TotalBytes) : '—'} />
          <Metric label={t('capacity.storageFree')} value={stats ? formatters.bytes(stats.StorageFreeBytes) : '—'} />
        </div>
      )}

      {discrete ? (
        <Card>
          <Field id="objects-container" label={t('objects.selectContainer')}>
            <select id="objects-container" value={container} onChange={(event) => selectContainer(event.target.value)}>
              <option value="">{t('objects.selectContainerPlaceholder')}</option>
              {containers.map((entry) => (
                <option key={entry.Id} value={entry.Name}>
                  {entry.Name}
                </option>
              ))}
            </select>
          </Field>
        </Card>
      ) : null}

      {!container ? (
        <EmptyState
          icon={<ContainerIcon size={22} />}
          title={t('objects.selectPrompt')}
          message={t('objects.selectPromptHint')}
        />
      ) : (
        <>
          <Card
            title={t('common.filters')}
            actions={
              <FilterActions
                disabled={loading}
                onApply={() => {
                  setPageNumber(1);
                  setAppliedPrefix(filters.prefix);
                  void load(filters, 1, pageSize);
                }}
                onClear={() => {
                  setFilters(EMPTY_FILTERS);
                  setPageNumber(1);
                  setAppliedPrefix('');
                  void load(EMPTY_FILTERS, 1, pageSize);
                }}
              />
            }
          >
            <FilterGrid wide>
              <Field id="filter-prefix" label={t('objects.filterPrefix')}>
                <input
                  id="filter-prefix"
                  type="text"
                  value={filters.prefix}
                  spellCheck={false}
                  onChange={(event) => setFilters({ ...filters, prefix: event.target.value })}
                />
              </Field>
              <Field id="filter-type" label={t('objects.filterType')}>
                <select
                  id="filter-type"
                  value={filters.valueType}
                  onChange={(event) => {
                    // A type is a single choice, so it applies at once rather than waiting for Apply.
                    const next = { ...filters, valueType: event.target.value };
                    setFilters(next);
                    setPageNumber(1);
                    void load(next, 1, pageSize);
                  }}
                >
                  <option value="">{t('valueTypes.all')}</option>
                  {VALUE_TYPES.map((type) => (
                    <option key={type} value={type}>
                      {typeLabel(type)}
                    </option>
                  ))}
                </select>
              </Field>
              <Field id="filter-labels" label={t('objects.filterLabels')}>
                <ChipInput
                  id="filter-labels"
                  values={filters.labels}
                  onChange={(labels) => setFilters({ ...filters, labels })}
                  placeholder={t('objects.labelsPlaceholder')}
                />
              </Field>
              <Field id="filter-tags" label={t('objects.filterTags')}>
                <TagEditor
                  tags={filters.tags}
                  onChange={(tags) => setFilters({ ...filters, tags })}
                  keyLabel={t('containers.tagKey')}
                  valueLabel={t('containers.tagValue')}
                  addLabel={t('containers.addTag')}
                />
              </Field>
            </FilterGrid>
          </Card>

          <Card>
            <Collapsible title={t('console.title')} meta={t('console.containerMeta', { container })} defaultOpen={false}>
              <CommandConsole container={container} onExecuted={() => void load()} />
            </Collapsible>
          </Card>

          {versioned && showVersions ? (
            <VersionListing
              container={container}
              prefix={appliedPrefix}
              onOpenHistory={(key) => setVersionsTarget(key)}
              onChanged={() => load()}
            />
          ) : (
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
              onRefresh={() => void load()}
              loading={loading}
              storageKey="objects"
              emptyMessage={filters.prefix || filters.labels.length || filters.valueType ? t('objects.noMatches') : t('objects.empty')}
              rowId={(item) => keyId(objectKeyOf(item))}
              onRowClick={(item) => void openDetail(item)}
              selectionKey={`${container}|${JSON.stringify(filters)}`}
              bulkDelete={{
                enabled: mayDelete ? mayDelete('Object') : true,
                deleteOne: (item) => client.deleteObject(container, objectKeyOf(item)),
                rowLabel: (item) => formatKeyRef(objectKeyOf(item)).text,
                // The empty key cannot be addressed by object routes (D40), so it cannot be deleted from here either.
                disabledReason: (item) => (isEmptyKey(objectKeyOf(item)) ? t('keys.emptyActionHint') : null),
                onDone: () => load(),
              }}
            />
          )}
        </>
      )}

      <ObjectUrlModal target={urlTarget} onClose={() => setUrlTarget(null)} />

      <UploadModal
        open={uploadOpen}
        container={container}
        onClose={() => setUploadOpen(false)}
        onUploaded={async () => {
          setUploadOpen(false);
          setPageNumber(1);
          await load(filters, 1, pageSize);
        }}
      />

      <ObjectValueModal
        detail={detail}
        container={container}
        initialTab={detailTab}
        onClose={closeDetail}
        onDelete={(item) => {
          closeDetail();
          setDeleteTarget(item);
        }}
        onEditValue={(item) => void openValueEditor(item)}
        onExpiryChanged={() => refreshDetail(objectKeyOf(detail))}
        onChanged={() => void load()}
      />

      <ObjectVersionsModal
        container={container}
        objectKey={versionsTarget}
        onClose={() => setVersionsTarget(null)}
        onChanged={() => load()}
      />

      <EnvelopeEditor
        open={Boolean(editorTarget)}
        container={container}
        objectKey={editorTarget?.key ?? null}
        envelope={editorTarget?.envelope ?? null}
        onClose={() => setEditorTarget(null)}
        onSaved={async (savedKey) => {
          setEditorTarget(null);
          await load();
          if (detail && keyId(objectKeyOf(detail)) === keyId(savedKey)) await refreshDetail(savedKey);
        }}
      />

      <EditMetadataModal
        target={editTarget}
        container={container}
        onClose={() => setEditTarget(null)}
        onSaved={async () => {
          setEditTarget(null);
          await load();
        }}
      />

      <JsonViewerModal
        open={Boolean(jsonTarget)}
        onClose={() => setJsonTarget(null)}
        type={t('common.typeObject')}
        id={jsonTarget ? formatKeyRef(objectKeyOf(jsonTarget)).text : undefined}
        value={jsonTarget}
      />

      <ConfirmModal
        open={Boolean(deleteTarget)}
        danger
        title={t('common.delete')}
        message={deleteTarget ? t('objects.deleteConfirm', { key: formatKeyRef(objectKeyOf(deleteTarget)).text }) : ''}
        detail={isVersioned(containerRecord) ? t('versioning.deleteLeavesMarker') : null}
        confirmLabel={t('common.delete')}
        onConfirm={submitDelete}
        onCancel={() => setDeleteTarget(null)}
      />
    </div>
  );
}

/**
 * Upload form: payload plus the three metadata forms the store supports, and (folded by default) the S3 fields a
 * client can set on an object: the content headers and user metadata (S23.2).
 */
export function UploadModal({ open, container, onClose, onUploaded }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();

  const [key, setKey] = useState('');
  const [file, setFile] = useState(null);
  const [contentType, setContentType] = useState('');
  const [labels, setLabels] = useState([]);
  const [tags, setTags] = useState({});
  const [metadataText, setMetadataText] = useState('');
  const [jsonError, setJsonError] = useState(null);
  // 'default' sends no expiry header so the container's default TTL (if any) applies.
  const [expiryMode, setExpiryMode] = useState('default');
  const [ttlSeconds, setTtlSeconds] = useState('');
  const [ttlError, setTtlError] = useState(null);
  const [busy, setBusy] = useState(false);
  // S23.2: content headers and user metadata, sent as the REST fields of S07.
  const [attributes, setAttributes] = useState(EMPTY_ATTRIBUTES);
  const [maxMetadataBytes, setMaxMetadataBytes] = useState(DEFAULT_MAX_USER_METADATA_BYTES);

  const headerCheck = buildContentHeaders(attributes);
  const metadataCheck = buildUserMetadata(attributes.metadata, maxMetadataBytes);
  const attributeErrors = Object.keys(headerCheck.errors).length + Object.keys(metadataCheck.errors).length;

  useEffect(() => {
    if (!open) return;
    setAttributes(EMPTY_ATTRIBUTES);
    // The node's own limit, when it reports one; the server checks it again either way.
    client
      ?.serverSettings?.()
      .then((settings) => {
        const limit = settings?.S3?.MaxUserMetadataBytes;
        if (Number.isInteger(limit)) setMaxMetadataBytes(limit);
      })
      .catch(() => {});
    setExpiryMode('default');
    setTtlSeconds('');
    setTtlError(null);
    setKey('');
    setFile(null);
    setContentType('');
    setLabels([]);
    setTags({});
    setMetadataText('');
    setJsonError(null);
  }, [open, client]);

  const submit = async () => {
    if (attributeErrors > 0) return;
    let metadataObject;
    if (metadataText.trim()) {
      try {
        metadataObject = JSON.parse(metadataText);
      } catch {
        setJsonError(t('objects.metadataObjectInvalid'));
        return;
      }
    }

    const expiry = writeExpiryOptions(expiryMode, ttlSeconds);
    if (expiry.error) {
      setTtlError(t(expiry.error));
      return;
    }

    setBusy(true);
    try {
      const bytes = file ? new Uint8Array(await file.arrayBuffer()) : new Uint8Array(0);
      await client.writeObject(container, key.trim(), bytes, {
        contentType: contentType || file?.type || 'application/octet-stream',
        labels,
        tags: cleanTags(tags),
        metadataObject,
        ...expiry.options,
        ...headerCheck.headers,
        userMetadata: metadataCheck.metadata,
      });
      notify(t('objects.upload'), 'success');
      await onUploaded();
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onClose}
      title={t('objects.uploadTitle', { container })}
      size="large"
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={submit} disabled={busy || !key.trim() || attributeErrors > 0}>
            {busy ? t('common.loading') : t('objects.upload')}
          </KeepFocusButton>
        </>
      }
    >
      <Field id="upload-key" label={t('objects.key')} hint={t('objects.keyHelp')}>
        <input
          id="upload-key"
          type="text"
          value={key}
          spellCheck={false}
          placeholder={t('objects.keyPlaceholder')}
          onChange={(event) => setKey(event.target.value)}
        />
      </Field>

      <Field id="upload-file" label={t('objects.file')}>
        <input
          id="upload-file"
          type="file"
          onChange={(event) => {
            const selected = event.target.files?.[0] ?? null;
            setFile(selected);
            // Offer the browser's guess, but leave it editable.
            if (selected && !contentType) setContentType(selected.type || '');
            if (selected && !key.trim()) setKey(selected.name);
          }}
        />
      </Field>

      <Field id="upload-content-type" label={t('objects.contentType')}>
        <input
          id="upload-content-type"
          type="text"
          value={contentType}
          spellCheck={false}
          placeholder="application/octet-stream"
          onChange={(event) => setContentType(event.target.value)}
        />
      </Field>

      <Field id="upload-expiry" label={t('expiry.writeLabel')} hint={t('expiry.writeHint')}>
        <select
          id="upload-expiry"
          value={expiryMode}
          onChange={(event) => {
            setExpiryMode(event.target.value);
            setTtlError(null);
          }}
        >
          <option value="default">{t('expiry.writeDefault')}</option>
          <option value="ttl">{t('expiry.writeTtl')}</option>
          <option value="never">{t('expiry.writeNever')}</option>
        </select>
      </Field>

      {expiryMode === 'ttl' ? (
        <Field id="upload-ttl" label={t('expiry.ttlSeconds')} hint={t('expiry.writeTtlHint')} error={ttlError}>
          <input
            id="upload-ttl"
            type="number"
            min="1"
            step="1"
            value={ttlSeconds}
            onChange={(event) => {
              setTtlSeconds(event.target.value);
              setTtlError(null);
            }}
          />
        </Field>
      ) : null}

      <Field id="upload-labels" label={t('objects.labels')}>
        <ChipInput id="upload-labels" values={labels} onChange={setLabels} placeholder={t('objects.labelsPlaceholder')} />
      </Field>

      <Field id="upload-tags" label={t('containers.tags')}>
        <TagEditor
          tags={tags}
          onChange={setTags}
          keyLabel={t('containers.tagKey')}
          valueLabel={t('containers.tagValue')}
          addLabel={t('containers.addTag')}
        />
      </Field>

      <Field id="upload-object" label={t('objects.metadataObject')} error={jsonError}>
        <textarea
          id="upload-object"
          rows={6}
          value={metadataText}
          spellCheck={false}
          placeholder={'{\n  "source": "ingest"\n}'}
          onChange={(event) => {
            setMetadataText(event.target.value);
            setJsonError(null);
          }}
        />
      </Field>

      <Collapsible
        title={t('objectAttributes.uploadSection')}
        meta={attributeErrors > 0 ? t('objectAttributes.errorCount', { count: attributeErrors }) : null}
        defaultOpen={false}
      >
        <ObjectAttributesFields
          idPrefix="upload"
          values={attributes}
          onChange={setAttributes}
          headerErrors={headerCheck.errors}
          metadataErrors={metadataCheck.errors}
          bytes={metadataCheck.bytes}
          maxBytes={maxMetadataBytes}
        />
      </Collapsible>
    </Modal>
  );
}
