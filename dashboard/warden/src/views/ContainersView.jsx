/**
 * Container list, creation, tag editing, and deletion.
 *
 * Deleting a non-empty container destroys every object inside it, so that path requires typing the
 * container name: the one place in the console where a confirm button alone is not enough.
 */

import React, { useCallback, useContext, useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import ActionMenu from '@components/ActionMenu.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import DataTable from '@components/DataTable.jsx';
import Modal from '@components/Modal.jsx';
import PageHeader, { Metric } from '@components/PageHeader.jsx';
import TableFrame from '@components/TableFrame.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import { JsonViewerModal } from '@components/JsonViewer.jsx';
import { Field, TagEditor, cleanTags } from '@components/FilterBar.jsx';
import { PlusIcon } from '@components/Icons.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import { ContainerVersioningSection, VersioningBadge } from '@components/Versioning.jsx';
import { ContainerFilesDetails, ContainerFilesFields } from '@components/files/ContainerFiles.jsx';
import { persistedPageSize } from '@components/TablePagination.jsx';
import ProtectionFields, {
  ProtectionCell,
  ProtectionDetails,
  hasProtectionChoice,
  reprotectOffer,
  showsProtection,
  useProtectionChoices,
} from '@components/storage/ContainerProtection.jsx';
import { filesDraft, filesRequest, isFilesDraftValid } from '@utils/containerFiles.js';
import { containerPath } from '@utils/containerPaths.js';
import { filesPath } from '@utils/files.js';
import { errorText } from '@utils/storage.js';
import AuthContext from '../warden/auth/AuthContext.jsx';
import ContainerConnect, { ContainerConnectModal } from '../warden/components/ContainerConnect.jsx';
import FileAccess from '../warden/components/FileAccess.jsx';
import { fileAccessChanges } from '../warden/fileAccess.js';
import { pathFor } from '../warden/navigation.js';
import { CloneModal, CreateSnapshotModal } from '../warden/views/dataPlane/SnapshotModals.jsx';
import {
  MAX_DEFAULT_TTL_SECONDS,
  defaultTtlToDraft,
  defaultTtlToRequest,
  validateDefaultTtlDraft,
} from '@utils/expiry.js';

/** Mirrors the server's container naming rule, so bad names fail before a round trip. */
const NAME_PATTERN = /^[a-z0-9][a-z0-9-]{1,61}[a-z0-9]$/;

/** The Connect page with a container filled in: how to open it over NFS and SMB. */
const connectPath = (name) => `${pathFor('connect')}?container=${encodeURIComponent(name)}`;

/**
 * The server's own container-cache defaults, mirrored here so the create modal shows exactly what an
 * omitted `Cache` object would produce on the server.
 */
const CACHE_DEFAULTS = {
  Enabled: true,
  Policy: 'LRU',
  MaxObjects: 1000,
  MaxMemoryBytes: 256 * 1024 * 1024,
  EvictCount: 10,
  MaxCacheableObjectBytes: 1048576,
};

const CACHE_POLICIES = ['LRU', 'FIFO'];

// RESP addresses databases by integer only, 0..DatabaseCount-1 (16 by default), so the index is a
// bounded choice rather than free text. "None" (an empty draft) leaves the container unreachable over RESP.
const RESP_DATABASE_INDICES = Array.from({ length: 16 }, (_, i) => i);

const NO_PROTECTION = { PolicyId: null, Volatile: false, Reprotect: true };

/** Pull cache settings out of a response (or container) into editable form state. */
function cacheToDraft(cache) {
  return {
    Enabled: cache?.Enabled ?? CACHE_DEFAULTS.Enabled,
    Policy: cache?.Policy || CACHE_DEFAULTS.Policy,
    MaxObjects: cache?.MaxObjects ?? CACHE_DEFAULTS.MaxObjects,
    MaxMemoryBytes: cache?.MaxMemoryBytes ?? CACHE_DEFAULTS.MaxMemoryBytes,
    EvictCount: cache?.EvictCount ?? CACHE_DEFAULTS.EvictCount,
    MaxCacheableObjectBytes: cache?.MaxCacheableObjectBytes ?? CACHE_DEFAULTS.MaxCacheableObjectBytes,
  };
}

/** Turn form state into the numeric request body the server expects. */
function draftToCacheRequest(draft) {
  return {
    Enabled: Boolean(draft.Enabled),
    Policy: draft.Policy,
    MaxObjects: Number(draft.MaxObjects),
    MaxMemoryBytes: Number(draft.MaxMemoryBytes),
    EvictCount: Number(draft.EvictCount),
    MaxCacheableObjectBytes: Number(draft.MaxCacheableObjectBytes),
  };
}

/** Light client-side validation, mirroring the server's rules so obvious mistakes fail fast. */
function validateCacheDraft(draft, t) {
  if (!draft.Enabled) return null;
  const maxObjects = Number(draft.MaxObjects);
  const evict = Number(draft.EvictCount);
  const memory = Number(draft.MaxMemoryBytes);
  const objectSize = Number(draft.MaxCacheableObjectBytes);

  if (!Number.isInteger(maxObjects) || maxObjects < 1) return t('cache.validationMaxObjects');
  if (!Number.isInteger(evict) || evict < 1) return t('cache.validationEvictCount');
  if (evict > maxObjects) return t('cache.validationEvictTooLarge');
  if (!Number.isInteger(memory) || memory < 0) return t('cache.validationMemory');
  if (!Number.isInteger(objectSize) || objectSize < 0) return t('cache.validationObjectSize');
  return null;
}

/**
 * Normalize a RESP-index input string: blank/whitespace means "clear" (null), otherwise the numeric
 * value the server expects. Kept separate from validation so callers can build the request body.
 */
function respIndexToRequest(value) {
  const trimmed = String(value ?? '').trim();
  if (trimmed === '') return null;
  return Number(trimmed);
}

/** Turn a container's RESP index into editable input state (null becomes an empty string). */
function respIndexToDraft(index) {
  return index === undefined || index === null ? '' : String(index);
}

/** Validate a RESP-index draft: blank clears it, otherwise it must be a whole number >= 0. */
function validateRespIndexDraft(value, t) {
  const trimmed = String(value ?? '').trim();
  if (trimmed === '') return null;
  const parsed = Number(trimmed);
  if (!Number.isInteger(parsed) || parsed < 0) return t('resp.negative');
  return null;
}

/**
 * Normalize a multipart-expiry input string: blank/whitespace means "inherit the system default"
 * (null), otherwise the numeric day count the server expects. Kept separate from validation so
 * callers can build the request body.
 */
function expiryToRequest(value) {
  const trimmed = String(value ?? '').trim();
  if (trimmed === '') return null;
  return Number(trimmed);
}

/** Turn a container's multipart-expiry override into editable input state (null becomes an empty string). */
function expiryToDraft(days) {
  return days === undefined || days === null ? '' : String(days);
}

/** Validate a multipart-expiry draft: blank inherits the default, otherwise it must be a whole number 1..365. */
function validateExpiryDraft(value, t) {
  const trimmed = String(value ?? '').trim();
  if (trimmed === '') return null;
  const parsed = Number(trimmed);
  if (!Number.isInteger(parsed) || parsed < 1 || parsed > 365) return t('multipartExpiry.range');
  return null;
}

/**
 * The editable cache-settings fields, shared by the create modal and the detail modal's edit mode.
 *
 * The toggle gates the rest: when caching is off the numeric knobs are irrelevant, so they collapse.
 */
function CacheSettingsFields({ idPrefix, draft, onChange }) {
  const { t } = useTranslation();
  const set = (field, value) => onChange({ ...draft, [field]: value });

  return (
    <>
      <Field id={`${idPrefix}-enabled`} label={t('cache.enable')} hint={t('cache.enableHint')}>
        <label className="checkbox-row" htmlFor={`${idPrefix}-enabled-input`}>
          <input
            id={`${idPrefix}-enabled-input`}
            type="checkbox"
            checked={draft.Enabled}
            onChange={(event) => set('Enabled', event.target.checked)}
          />
          <span>{draft.Enabled ? t('common.yes') : t('common.no')}</span>
        </label>
      </Field>

      {draft.Enabled ? (
        <div className="settings-form">
          <Field id={`${idPrefix}-policy`} label={t('cache.policy')}>
            <select id={`${idPrefix}-policy`} value={draft.Policy} onChange={(event) => set('Policy', event.target.value)}>
              {CACHE_POLICIES.map((policy) => (
                <option key={policy} value={policy}>
                  {t(policy === 'LRU' ? 'cache.policyLru' : 'cache.policyFifo')}
                </option>
              ))}
            </select>
          </Field>

          <Field id={`${idPrefix}-max-objects`} label={t('cache.maxObjects')} hint={t('cache.maxObjectsHint')}>
            <input
              id={`${idPrefix}-max-objects`}
              type="number"
              min="1"
              value={draft.MaxObjects}
              onChange={(event) => set('MaxObjects', event.target.value)}
            />
          </Field>

          <Field id={`${idPrefix}-evict`} label={t('cache.evictCount')} hint={t('cache.evictCountHint')}>
            <input
              id={`${idPrefix}-evict`}
              type="number"
              min="1"
              value={draft.EvictCount}
              onChange={(event) => set('EvictCount', event.target.value)}
            />
          </Field>

          <Field id={`${idPrefix}-max-memory`} label={t('cache.maxMemory')} hint={t('cache.maxMemoryHint')}>
            <input
              id={`${idPrefix}-max-memory`}
              type="number"
              min="0"
              value={draft.MaxMemoryBytes}
              onChange={(event) => set('MaxMemoryBytes', event.target.value)}
            />
          </Field>

          <Field id={`${idPrefix}-max-object-size`} label={t('cache.maxObjectSize')} hint={t('cache.maxObjectSizeHint')}>
            <input
              id={`${idPrefix}-max-object-size`}
              type="number"
              min="0"
              value={draft.MaxCacheableObjectBytes}
              onChange={(event) => set('MaxCacheableObjectBytes', event.target.value)}
            />
          </Field>
        </div>
      ) : null}
    </>
  );
}

/**
 * The editable RESP (Redis) database-index field, shared by the create modal and the detail modal's
 * edit mode. Blank clears the index; any whole number >= 0 claims it (uniqueness is enforced server-side).
 */
function RespIndexField({ idPrefix, value, onChange, error }) {
  const { t } = useTranslation();
  return (
    <Field id={`${idPrefix}-resp-index`} label={t('resp.label')} hint={t('resp.hint')} error={error}>
      <select
        id={`${idPrefix}-resp-index`}
        value={value}
        onChange={(event) => onChange(event.target.value)}
      >
        <option value="">{t('resp.none')}</option>
        {RESP_DATABASE_INDICES.map((index) => (
          <option key={index} value={String(index)}>
            {index}
          </option>
        ))}
      </select>
    </Field>
  );
}

/**
 * The editable multipart-upload expiry field, shared by the create modal and the detail modal's edit
 * mode. Blank inherits the system-wide default; a whole number 1..365 overrides it with that many days.
 */
function MultipartExpiryField({ idPrefix, value, onChange, error }) {
  const { t } = useTranslation();
  return (
    <Field
      id={`${idPrefix}-multipart-expiry`}
      label={t('multipartExpiry.label')}
      hint={t('multipartExpiry.hint')}
      error={error}
    >
      <input
        id={`${idPrefix}-multipart-expiry`}
        type="number"
        min="1"
        max="365"
        value={value}
        placeholder={t('multipartExpiry.placeholder')}
        onChange={(event) => onChange(event.target.value)}
      />
    </Field>
  );
}

/**
 * The editable default object TTL field, shared by the create modal and the detail modal's edit mode.
 * Blank (or 0) means no default; a whole number of seconds gives writes without their own expiry that
 * lifetime. Only writes made after the change are affected.
 */
function DefaultTtlField({ idPrefix, value, onChange, error }) {
  const { t } = useTranslation();
  return (
    <Field id={`${idPrefix}-default-ttl`} label={t('defaultTtl.label')} hint={t('defaultTtl.hint')} error={error}>
      <input
        id={`${idPrefix}-default-ttl`}
        type="number"
        min="0"
        max={MAX_DEFAULT_TTL_SECONDS}
        step="1"
        value={value}
        placeholder={t('defaultTtl.placeholder')}
        onChange={(event) => onChange(event.target.value)}
      />
    </Field>
  );
}

/** Read-only rendering of a container's default TTL: the seconds plus a friendly unit, or "None". */
function DefaultTtlValue({ seconds }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (seconds === undefined || seconds === null || seconds === 0) return t('defaultTtl.notSet');
  return t('defaultTtl.value', { seconds: formatters.number(seconds), friendly: formatters.ttl(seconds) });
}

/**
 * The container cache is a read cache in front of extent files. A Memory-mode node serves every read
 * from memory already, so there is nothing for it to do; this explains that in place of its settings.
 */
export function CacheMemoryNote() {
  const { t } = useTranslation();
  return (
    <p className="banner banner-info" role="note">
      {t('cache.memoryMode')}
    </p>
  );
}

export default function ContainersView() {
  const { t } = useTranslation();
  const { client, notify, mode, mayDelete, mayDo } = useApp();
  // A Warden data plane says whether the caller may delete containers; a PepperX node lets anyone with access.
  const canDelete = mayDelete ? mayDelete('Container') : true;
  const canCreate = mayDo ? mayDo('Container', 'Create') : true;
  const canUpdate = mayDo ? mayDo('Container', 'Update') : true;
  const canReadObjects = mayDo ? mayDo('Object', 'Read') : true;
  const canReadSnapshots = mayDo ? mayDo('Snapshot', 'Read') : true;
  const canSnapshot = mayDo ? mayDo('Snapshot', 'Create') : true;
  const formatters = useFormatters();
  const navigate = useNavigate();

  const [page, setPage] = useState({ items: [], totalCount: 0 });
  const [pageNumber, setPageNumber] = useState(1);
  const [pageSize, setPageSize] = useState(() => persistedPageSize('containers', 25));
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);

  // Cluster-wide rollup for the KPI cards. Supplementary to the table; a failure here leaves the
  // list fully usable, so the cards fall back to an em dash rather than surfacing an error.
  const [stats, setStats] = useState(null);

  const [createOpen, setCreateOpen] = useState(false);
  const [newName, setNewName] = useState('');
  const [newTags, setNewTags] = useState({});
  const [newCache, setNewCache] = useState(cacheToDraft(CACHE_DEFAULTS));
  const [newRespIndex, setNewRespIndex] = useState('');
  const [newMultipartExpiry, setNewMultipartExpiry] = useState('');
  const [newDefaultTtl, setNewDefaultTtl] = useState('');
  const [newProtection, setNewProtection] = useState(NO_PROTECTION);
  const [newFiles, setNewFiles] = useState(() => filesDraft());
  const [filesError, setFilesError] = useState(null);
  const [created, setCreated] = useState(null);
  const [nodeSettings, setNodeSettings] = useState(null);
  const [policyError, setPolicyError] = useState(null);
  const [nameError, setNameError] = useState(null);
  const [cacheError, setCacheError] = useState(null);
  const [respError, setRespError] = useState(null);
  const [expiryError, setExpiryError] = useState(null);
  const [ttlError, setTtlError] = useState(null);
  const [saving, setSaving] = useState(false);

  // One modal renders both View and Edit; `detailMode` decides whether the tags are editable.
  const [detailTarget, setDetailTarget] = useState(null);
  const [detailMode, setDetailMode] = useState('view');
  const [detailSection, setDetailSection] = useState('connect');
  const choices = useProtectionChoices();
  const [jsonTarget, setJsonTarget] = useState(null);
  const [connectTarget, setConnectTarget] = useState(null);
  const [deleteTarget, setDeleteTarget] = useState(null);
  const [snapshotSource, setSnapshotSource] = useState('');
  const [cloneSource, setCloneSource] = useState(null);

  const load = useCallback(
    async (nextPageNumber = pageNumber, nextPageSize = pageSize) => {
      if (!client) return;
      setLoading(true);
      setError(null);
      try {
        const result = await client.enumerateContainers({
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
    [client, pageNumber, pageSize],
  );

  useEffect(() => {
    void load(pageNumber, pageSize);
  }, [load, pageNumber, pageSize]);

  const loadStats = useCallback(() => {
    if (!client) return;
    client.statistics().then(setStats).catch(() => setStats(null));
  }, [client]);

  useEffect(() => {
    loadStats();
  }, [loadStats]);

  // The controller's defaults for a new container. Only a system administrator may read them; for anyone else the dialog
  // says that they are followed.
  useEffect(() => {
    setNodeSettings(null);
    if (client?.systemAdmin) client.serverSettings().then(setNodeSettings).catch(() => {});
  }, [client]);

  const openCreate = () => {
    setNewName('');
    setNewTags({});
    setNewCache(cacheToDraft(CACHE_DEFAULTS));
    setNewRespIndex('');
    setNewMultipartExpiry('');
    setNewDefaultTtl('');
    setNewProtection(NO_PROTECTION);
    setNewFiles(filesDraft(nodeSettings));
    setFilesError(null);
    setPolicyError(null);
    setNameError(null);
    setCacheError(null);
    setRespError(null);
    setExpiryError(null);
    setTtlError(null);
    setCreateOpen(true);
  };

  const submitCreate = async () => {
    const name = newName.trim();
    if (!NAME_PATTERN.test(name)) {
      setNameError(t('containers.nameInvalid'));
      return;
    }

    const cacheValidation = validateCacheDraft(newCache, t);
    if (cacheValidation) {
      setCacheError(cacheValidation);
      return;
    }

    const respValidation = validateRespIndexDraft(newRespIndex, t);
    if (respValidation) {
      setRespError(respValidation);
      return;
    }

    const expiryValidation = validateExpiryDraft(newMultipartExpiry, t);
    if (expiryValidation) {
      setExpiryError(expiryValidation);
      return;
    }

    const ttlValidation = validateDefaultTtlDraft(newDefaultTtl, t);
    if (ttlValidation) {
      setTtlError(ttlValidation);
      return;
    }

    // The field that is wrong says so itself.
    if (!isFilesDraftValid(newFiles)) return;

    setSaving(true);
    try {
      await client.createContainer(
        name,
        cleanTags(newTags),
        mode === 'Memory' ? null : draftToCacheRequest(newCache),
        respIndexToRequest(newRespIndex),
        expiryToRequest(newMultipartExpiry),
        defaultTtlToRequest(newDefaultTtl),
        newProtection,
        filesRequest(newFiles),
      );
      setCreateOpen(false);
      setCreated(name);
      setPageNumber(1);
      await load(1, pageSize);
      loadStats();
    } catch (caught) {
      // A create can 409 on a duplicate name or on an already-claimed RESP index; when the operator
      // supplied an index, attribute the conflict to it and surface it beside that field.
      if (['PolicyUnsatisfiable', 'ProtectionNotAllowed'].includes(caught.errorType)) {
        setPolicyError(errorText(t, caught));
      } else if (caught.status === 409 && respIndexToRequest(newRespIndex) !== null) {
        setRespError(caught.message || t('resp.conflict'));
      } else if (caught.status === 409) {
        setNameError(t('containers.nameTaken'));
      } else if (caught.status === 400 && /PieceBytes|NameCase|Default(Uid|Gid|FileMode|DirectoryMode)/.test(caught.message)) {
        setFilesError(caught.message);
      } else if (caught.status === 400) {
        setCacheError(caught.message);
      } else {
        setNameError(caught.message);
      }
    } finally {
      setSaving(false);
    }
  };

  const openDetail = (item, mode, section = 'connect') => {
    setDetailSection(section);
    setDetailMode(mode);
    setDetailTarget(item);
  };

  const submitDelete = async () => {
    try {
      await client.deleteContainer(deleteTarget.Name, deleteTarget.ObjectCount > 0);
      setDeleteTarget(null);
      notify(t('common.delete'), 'success');
      await load();
      loadStats();
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const columns = [
    {
      key: 'Name',
      label: t('common.name'),
      render: (item) => <strong className="link-text">{item.Name}</strong>,
    },
    { key: 'Id', label: 'ID', render: (item) => <CopyableId value={item.Id} /> },
    {
      key: 'ObjectCount',
      label: t('containers.objects'),
      align: 'right',
      render: (item) => formatters.number(item.ObjectCount),
    },
    {
      key: 'TotalBytes',
      label: t('containers.size'),
      align: 'right',
      render: (item) => formatters.bytes(item.TotalBytes),
    },
    {
      key: 'VersioningState',
      label: t('versioning.column'),
      render: (item) =>
        item.VersioningState === undefined ? <span className="muted">-</span> : <VersioningBadge state={item.VersioningState} />,
    },
    ...(showsProtection(choices, page.items)
      ? [{ key: 'Protection', label: t('containers.protection'), render: (item) => <ProtectionCell container={item} choices={choices} /> }]
      : []),
    {
      key: 'Tags',
      label: t('containers.tags'),
      render: (item) => {
        const entries = Object.entries(item.Tags ?? {});
        if (entries.length === 0) return <span className="muted">{t('common.none')}</span>;
        return (
          <span className="chip-list">
            {entries.slice(0, 3).map(([key, value]) => (
              <span className="chip is-static" key={key}>
                {key}={value}
              </span>
            ))}
            {entries.length > 3 ? <span className="muted">+{entries.length - 3}</span> : null}
          </span>
        );
      },
    },
    {
      key: 'NameCase',
      label: t('containers.nameCaseColumn'),
      defaultHidden: true,
      render: (item) => (item.NameCase ? t(`containers.nameCase${item.NameCase}Short`) : <span className="muted">-</span>),
    },
    {
      key: 'CreatedUtc',
      label: t('containers.created'),
      render: (item) => <span title={formatters.dateTime(item.CreatedUtc)}>{formatters.relative(item.CreatedUtc)}</span>,
    },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (item) => (
        <ActionMenu
          label={t('containers.actionsFor', { name: item.Name })}
          items={[
            { key: 'view', label: t('common.view'), onClick: () => openDetail(item, 'view') },
            { key: 'edit', label: t('common.edit'), hidden: !canUpdate, onClick: () => openDetail(item, 'edit', 'settings') },
            { key: 'json', label: t('common.viewJson'), onClick: () => setJsonTarget(item) },
            { key: 'browse', label: t('containers.browse'), hidden: !canReadObjects, onClick: () => navigate(containerPath(item.Name)) },
            { key: 'browseFiles', label: t('containers.browseFiles'), hidden: !canReadObjects, onClick: () => navigate(filesPath(item.Name)) },
            { key: 'connect', label: t('warden.shares.howToConnect'), onClick: () => setConnectTarget(item) },
            { key: 'browseUploads', label: t('containers.browseUploads'), onClick: () => navigate(`/data/uploads?container=${encodeURIComponent(item.Name)}`) },
            {
              key: 'snapshots',
              label: t('warden.nav.snapshots'),
              hidden: !canReadSnapshots,
              onClick: () => navigate(`/data/snapshots?container=${encodeURIComponent(item.Name)}`),
            },
            { key: 'createSnapshot', label: t('warden.snapshots.menuCreate'), hidden: !canSnapshot, onClick: () => setSnapshotSource(item.Name) },
            // A clone of the container now takes a snapshot of it first.
            { key: 'createClone', label: t('warden.snapshots.menuClone'), hidden: !canSnapshot || !canCreate, onClick: () => setCloneSource({ container: item.Name }) },
            { key: 'delete', label: t('common.delete'), variant: 'danger', hidden: !canDelete, onClick: () => setDeleteTarget(item) },
          ]}
        />
      ),
    },
  ];

  return (
    <div className="page">
      <PageHeader
        title={t('containers.title')}
        subtitle={t('containers.subtitle')}
        actions={
          canCreate ? (
            <button type="button" className="button-primary" onClick={openCreate}>
              <PlusIcon size={16} />
              {t('containers.create')}
            </button>
          ) : null
        }
      />

      <ErrorBanner error={error} onRetry={() => void load()} />

      {created ? (
        <div className="banner banner-success" role="status">
          <span>{t('containers.createdWithActions', { name: created })}</span>
          <Link className="button-secondary" to={connectPath(created)}>
            {t('warden.shares.howToConnect')}
          </Link>
          {canReadObjects ? (
            <Link className="button-secondary" to={filesPath(created)}>
              {t('containers.browseFiles')}
            </Link>
          ) : null}
          <button type="button" className="button-secondary" onClick={() => setCreated(null)}>
            {t('common.close')}
          </button>
        </div>
      ) : null}

      <div className="metric-grid">
        <Metric label={t('home.containers')} value={stats ? formatters.number(stats.ContainerCount) : '-'} />
        <Metric label={t('home.objects')} value={stats ? formatters.number(stats.ObjectCount) : '-'} />
        <Metric label={t('home.stored')} value={stats ? formatters.bytes(stats.TotalBytes) : '-'} />
        <Metric
          label={t('capacity.storageFree')}
          value={stats?.StorageFreeBytes > 0 ? formatters.bytes(stats.StorageFreeBytes) : '-'}
        />
      </div>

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
        storageKey="containers"
        emptyMessage={t('containers.empty')}
        rowId={(item) => item.Id}
        onRowClick={(item) => openDetail(item, canUpdate ? 'edit' : 'view')}
        bulkDelete={{
          enabled: canDelete,
          deleteOne: (item) => client.deleteContainer(item.Name, item.ObjectCount > 0),
          rowLabel: (item) => item.Name,
          // A container with objects takes them with it, so that needs the count typed, as one needs its name.
          requireCount: (items) => items.some((item) => item.ObjectCount > 0),
          confirmDetail: (items) => {
            const filled = items.filter((item) => item.ObjectCount > 0).length;
            return filled ? t('containers.bulkNotEmpty', { count: filled }) : null;
          },
          onDone: async () => {
            await load();
            loadStats();
          },
        }}
      />

      <Modal
        open={createOpen}
        onClose={() => setCreateOpen(false)}
        title={t('containers.createTitle')}
        size="medium"
        footer={
          <>
            <button type="button" className="button-secondary" onClick={() => setCreateOpen(false)} disabled={saving}>
              {t('common.cancel')}
            </button>
            <KeepFocusButton className="button-primary" onClick={submitCreate} disabled={saving}>
              {t('common.create')}
            </KeepFocusButton>
          </>
        }
      >
        <Field id="container-name" label={t('common.name')} hint={`${t('containers.nameHelp')} ${t('containers.filesNote')}`} error={nameError}>
          <input
            id="container-name"
            type="text"
            value={newName}
            spellCheck={false}
            placeholder={t('containers.namePlaceholder')}
            onChange={(event) => {
              setNewName(event.target.value);
              setNameError(null);
            }}
            onKeyDown={(event) => {
              if (event.key === 'Enter') void submitCreate();
            }}
          />
        </Field>

        <Field id="container-tags" label={t('containers.tags')}>
          <TagEditor
            tags={newTags}
            onChange={setNewTags}
            keyLabel={t('containers.tagKey')}
            valueLabel={t('containers.tagValue')}
            addLabel={t('containers.addTag')}
          />
        </Field>

        {hasProtectionChoice(choices) ? (
          <>
            <h3 className="detail-heading">{t('containers.protection')}</h3>
            <ProtectionFields
              idPrefix="create"
              choices={choices}
              draft={newProtection}
              error={policyError}
              onChange={(next) => {
                setNewProtection(next);
                setPolicyError(null);
              }}
            />
          </>
        ) : null}

        <ContainerFilesFields
          draft={newFiles}
          settings={nodeSettings}
          error={filesError}
          onChange={(next) => {
            setNewFiles(next);
            setFilesError(null);
          }}
        />

        <h3 className="detail-heading">{t('cache.section')}</h3>
        {mode === 'Memory' ? (
          <CacheMemoryNote />
        ) : (
          <CacheSettingsFields
            idPrefix="create-cache"
            draft={newCache}
            onChange={(next) => {
              setNewCache(next);
              setCacheError(null);
            }}
          />
        )}
        {cacheError ? <p className="field-error">{cacheError}</p> : null}

        <h3 className="detail-heading">{t('resp.section')}</h3>
        <RespIndexField
          idPrefix="create"
          value={newRespIndex}
          error={respError}
          onChange={(next) => {
            setNewRespIndex(next);
            setRespError(null);
          }}
        />

        <MultipartExpiryField
          idPrefix="create"
          value={newMultipartExpiry}
          error={expiryError}
          onChange={(next) => {
            setNewMultipartExpiry(next);
            setExpiryError(null);
          }}
        />

        <DefaultTtlField
          idPrefix="create"
          value={newDefaultTtl}
          error={ttlError}
          onChange={(next) => {
            setNewDefaultTtl(next);
            setTtlError(null);
          }}
        />
      </Modal>

      <ContainerDetailModal
        container={detailTarget}
        mode={detailMode}
        initialSection={detailSection}
        choices={choices}
        onClose={() => setDetailTarget(null)}
        onSaved={async () => {
          setDetailTarget(null);
          await load();
        }}
        onChanged={() => load()}
      />

      <ContainerConnectModal container={connectTarget?.Name ?? null} onClose={() => setConnectTarget(null)} />

      <JsonViewerModal
        open={Boolean(jsonTarget)}
        onClose={() => setJsonTarget(null)}
        type={t('common.typeContainer')}
        id={jsonTarget?.Id}
        value={jsonTarget}
      />

      <CreateSnapshotModal open={Boolean(snapshotSource)} container={snapshotSource} onClose={() => setSnapshotSource('')} />
      <CloneModal source={cloneSource} mayDelete={canDelete} onClose={() => setCloneSource(null)} onCloned={() => void load()} />

      <ConfirmModal
        open={Boolean(deleteTarget)}
        danger
        title={t('containers.deleteTitle')}
        message={deleteTarget ? t('containers.deleteConfirm', { name: deleteTarget.Name }) : ''}
        detail={
          deleteTarget?.ObjectCount > 0
            ? t('containers.deleteNotEmpty', { name: deleteTarget.Name, count: deleteTarget.ObjectCount })
            : null
        }
        // Emptying a container is recoverable; destroying its contents is not.
        requireText={deleteTarget?.ObjectCount > 0 ? deleteTarget.Name : null}
        requireTextLabel={t('containers.deleteTypeName')}
        confirmLabel={t('common.delete')}
        onConfirm={submitDelete}
        onCancel={() => setDeleteTarget(null)}
      />
    </div>
  );
}

/**
 * Container details in view or edit mode.
 *
 * Nearly the whole window: the figures on top, a list of sections, and one section at a time at full width. Every section
 * stays mounted, so an edit survives a look at another one, and Save opens the section of a field it refuses. View and Edit are the same layout; edit mode makes tags writable and shows a Save button. Name,
 * ID, counts, and dates are derived or immutable, so they are read-only in both; the only thing a
 * container has that can change is its tags.
 */
function ContainerDetailModal({ container, mode, initialSection = 'connect', choices, onClose, onSaved, onChanged = null }) {
  const { t } = useTranslation();
  const { client, notify, mode: serverMode, mayDelete, mayDo } = useApp();
  const { api, tenantId } = useContext(AuthContext) ?? {};
  const formatters = useFormatters();

  const editable = mode === 'edit';
  const [section, setSection] = useState('connect');
  const [tags, setTags] = useState({});
  const [busy, setBusy] = useState(false);

  // The live cache settings and per-node statistics, loaded when the modal opens. `cacheDraft` holds
  // the editable copy; `cacheError` surfaces client validation and the server's 400 message.
  const [cache, setCache] = useState(null);
  const [cacheDraft, setCacheDraft] = useState(cacheToDraft(CACHE_DEFAULTS));
  const [cacheLoading, setCacheLoading] = useState(false);
  const [cacheError, setCacheError] = useState(null);

  // The container's RESP database index, edited alongside the cache settings.
  const [respIndexDraft, setRespIndexDraft] = useState('');
  const [respError, setRespError] = useState(null);

  // The container's multipart-upload expiry override, edited alongside the cache settings.
  const [expiryDraft, setExpiryDraft] = useState('');
  const [expiryError, setExpiryError] = useState(null);

  // The container's default object TTL, edited alongside the cache settings.
  const [ttlDraft, setTtlDraft] = useState('');
  const [ttlError, setTtlError] = useState(null);

  // What the container's data is protected with, and the edited copy. Ticking Volatile on a container with data asks first.
  const [protection, setProtection] = useState(null);
  const [protectionDraft, setProtectionDraft] = useState(NO_PROTECTION);
  const [policyError, setPolicyError] = useState(null);
  const [confirmVolatile, setConfirmVolatile] = useState(false);
  const hasChoices = Boolean(choices);

  useEffect(() => {
    setProtection(null);
    setPolicyError(null);
    setConfirmVolatile(false);
    if (!container || !hasChoices) return undefined;
    let active = true;
    client.containerProtection(container.Name).then(
      (loaded) => {
        if (!active) return;
        setProtection(loaded);
        setProtectionDraft({ PolicyId: loaded.IsInherited ? null : loaded.PolicyId, Volatile: loaded.Volatile, Reprotect: true });
      },
      () => {},
    );
    return () => {
      active = false;
    };
  }, [container, client, hasChoices]);

  // What NFS and SMB clients are offered of the container, from its registry entry, and the edited copy.
  const [fileAccess, setFileAccess] = useState(null);
  const [fileAccessDraft, setFileAccessDraft] = useState(null);

  useEffect(() => {
    setFileAccess(null);
    setFileAccessDraft(null);
    if (!container || !api || !tenantId) return undefined;
    let active = true;
    api.collection('registry', tenantId).read(container.Id).then(
      (entry) => {
        if (!active) return;
        setFileAccess(entry.fileAccess ?? null);
        setFileAccessDraft(entry.fileAccess ?? null);
      },
      () => {},
    );
    return () => {
      active = false;
    };
  }, [container, api, tenantId]);

  // The container's in-progress multipart uploads, read-only. `abortTarget` drives the confirm modal.
  const [uploads, setUploads] = useState([]);
  const [uploadsLoading, setUploadsLoading] = useState(false);
  const [abortTarget, setAbortTarget] = useState(null);

  const loadUploads = useCallback(async () => {
    if (!container) return;
    setUploadsLoading(true);
    try {
      const result = await client.containerMultipartUploads(container.Name);
      setUploads(result?.Uploads ?? []);
    } catch {
      // Supplementary panel: a transient error just shows no uploads rather than blocking the modal.
      setUploads([]);
    } finally {
      setUploadsLoading(false);
    }
  }, [client, container]);

  useEffect(() => {
    setAbortTarget(null);
    void loadUploads();
  }, [loadUploads]);

  useEffect(() => {
    if (!container) return undefined;
    // Edit in the menu is for the settings; a look at the container starts with how to reach it.
    setSection(initialSection);
    setTags({ ...(container.Tags ?? {}) });
    setRespIndexDraft(respIndexToDraft(container.RespDatabaseIndex));
    setRespError(null);
    setExpiryDraft(expiryToDraft(container.MultipartUploadExpiryDays));
    setExpiryError(null);
    setTtlDraft(defaultTtlToDraft(container.DefaultTtlSeconds));
    setTtlError(null);
    setCache(null);
    setCacheError(null);
    setCacheLoading(true);

    let active = true;
    client
      .containerCache(container.Name)
      .then((loaded) => {
        if (!active) return;
        setCache(loaded);
        setCacheDraft(cacheToDraft(loaded));
      })
      .catch(() => {
        // Fall back to whatever the container response carried, so edit mode still has values.
        if (!active) return;
        setCache(null);
        setCacheDraft(cacheToDraft(container.Cache));
      })
      .finally(() => {
        if (active) setCacheLoading(false);
      });

    return () => {
      active = false;
    };
  }, [container, client, initialSection]);

  if (!container) return null;

  const submit = async () => {
    const cacheValidation = validateCacheDraft(cacheDraft, t);
    if (cacheValidation) {
      setCacheError(cacheValidation);
      setSection('cache');
      return;
    }

    const respValidation = validateRespIndexDraft(respIndexDraft, t);
    if (respValidation) {
      setRespError(respValidation);
      setSection('settings');
      return;
    }

    const expiryValidation = validateExpiryDraft(expiryDraft, t);
    if (expiryValidation) {
      setExpiryError(expiryValidation);
      setSection('settings');
      return;
    }

    const ttlValidation = validateDefaultTtlDraft(ttlDraft, t);
    if (ttlValidation) {
      setTtlError(ttlValidation);
      setSection('settings');
      return;
    }

    // Which update is in flight, so a 400 lands beside the field that caused it.
    let stage = 'policy';
    setBusy(true);
    try {
      const policyChanged = protection && protectionDraft.PolicyId !== (protection.IsInherited ? null : protection.PolicyId);
      const offer = protection ? reprotectOffer(choices, protection, protectionDraft) : null;
      const reprotects = Boolean(offer?.isPossible && protectionDraft.Reprotect);
      if (protection && (policyChanged || reprotects || protectionDraft.Volatile !== protection.Volatile)) {
        const saved = await client.updateContainerProtection(container.Name, { ...protectionDraft, Reprotect: reprotects });
        setProtection(saved);
        if (policyChanged) notify(t(reprotects ? 'containers.policyChangedReprotecting' : 'containers.policyChanged', { container: container.Name, policy: saved.PolicyName }), 'success');
      }
      stage = 'fileAccess';
      const accessChange = fileAccess ? fileAccessChanges(fileAccess, fileAccessDraft) : {};
      if (Object.keys(accessChange).length) {
        const entry = await api.setFileAccess(tenantId, container.Id, accessChange);
        setFileAccess(entry.fileAccess);
        setFileAccessDraft(entry.fileAccess);
      }
      stage = 'other';
      await client.updateContainerTags(container.Name, cleanTags(tags));
      // A Memory-mode node has no extent cache (M16-07), so its settings are left alone there.
      if (serverMode !== 'Memory') {
        const updated = await client.updateContainerCache(container.Name, draftToCacheRequest(cacheDraft));
        setCache(updated);
        setCacheDraft(cacheToDraft(updated));
      }
      // The RESP-index endpoint returns the refreshed container; keep the draft in sync with it.
      const refreshed = await client.updateContainerRespIndex(
        container.Name,
        respIndexToRequest(respIndexDraft),
      );
      setRespIndexDraft(respIndexToDraft(refreshed?.RespDatabaseIndex));
      // The multipart-expiry endpoint also returns the refreshed container; keep the draft in sync.
      const expiryRefreshed = await client.updateContainerMultipartExpiry(
        container.Name,
        expiryToRequest(expiryDraft),
      );
      setExpiryDraft(expiryToDraft(expiryRefreshed?.MultipartUploadExpiryDays));
      // The default-TTL endpoint also returns the refreshed container; keep the draft in sync.
      stage = 'defaultTtl';
      const ttlRefreshed = await client.updateContainerDefaultTtl(container.Name, defaultTtlToRequest(ttlDraft));
      setTtlDraft(defaultTtlToDraft(ttlRefreshed?.DefaultTtlSeconds));
      notify(t('cache.saved'), 'success');
      await onSaved();
    } catch (caught) {
      if (stage === 'fileAccess') {
        setSection('files');
        notify(caught.message, 'danger');
        return;
      }
      const isCacheError = stage === 'other' && caught.status === 400;
      if (stage === 'policy' || caught.status === 409 || caught.status === 400) setSection(isCacheError ? 'cache' : 'settings');
      if (stage === 'policy') setPolicyError(errorText(t, caught, { conflict: t('storage.reason.conflict') }));
      // Of the rest, only the RESP-index update can 409 (its index is unique across containers).
      else if (caught.status === 409) setRespError(caught.message || t('resp.conflict'));
      else if (caught.status === 400 && stage === 'defaultTtl') setTtlError(caught.message);
      else if (caught.status === 400) setCacheError(caught.message);
      else notify(caught.message, 'danger');
    } finally {
      setBusy(false);
    }
  };

  const submitAbort = async () => {
    try {
      await client.abortMultipartUpload(container.Name, abortTarget.UploadId);
      setAbortTarget(null);
      notify(t('multipart.aborted'), 'success');
      await loadUploads();
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const sections = [
    { key: 'connect', label: t('warden.shares.howToConnect') },
    { key: 'settings', label: t('nav.settings') },
    { key: 'files', label: t('containers.filesSection') },
    { key: 'cache', label: t('cache.settings') },
    ...(container.VersioningState === undefined ? [] : [{ key: 'versioning', label: t('versioning.section') }]),
    { key: 'uploads', label: t('nav.uploads') },
  ];

  const uploadColumns = [
    {
      key: 'key',
      label: t('multipart.key'),
      render: (item) => <span className="mono">{item.Key}</span>,
    },
    {
      key: 'uploadId',
      label: t('multipart.uploadId'),
      render: (item) => <CopyableId value={item.UploadId} />,
    },
    {
      key: 'initiatedUtc',
      label: t('multipart.initiated'),
      render: (item) => (
        <span title={formatters.dateTime(item.InitiatedUtc)}>{formatters.relative(item.InitiatedUtc)}</span>
      ),
    },
    {
      key: 'expiresUtc',
      label: t('multipart.expires'),
      render: (item) => (
        <span title={formatters.dateTime(item.ExpiresUtc)}>{formatters.relative(item.ExpiresUtc)}</span>
      ),
    },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (item) => (
        <button type="button" className="button-danger" onClick={() => setAbortTarget(item)}>
          {t('multipart.abort')}
        </button>
      ),
    },
  ];

  return (
    <>
    <Modal
      open={Boolean(container)}
      onClose={onClose}
      title={t('common.typeDetails', { type: t('common.typeContainer') })}
      subtitle={
        <>
          <strong>{container.Name}</strong> <CopyableId value={container.Id} />
        </>
      }
      size="full"
      footer={
        editable ? (
          <>
            <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
              {t('common.cancel')}
            </button>
            <KeepFocusButton className="button-primary" onClick={submit} disabled={busy}>
              {t('common.save')}
            </KeepFocusButton>
          </>
        ) : (
          <button type="button" className="button-secondary" onClick={onClose}>
            {t('common.close')}
          </button>
        )
      }
    >
      <dl className="detail-facts">
        <div>
          <dt>{t('containers.objects')}</dt>
          <dd>{formatters.number(container.ObjectCount)}</dd>
        </div>
        <div>
          <dt>{t('containers.size')}</dt>
          <dd>{formatters.bytes(container.TotalBytes)}</dd>
        </div>
        <div>
          <dt>{t('containers.created')}</dt>
          <dd>{formatters.dateTime(container.CreatedUtc)}</dd>
        </div>
        <div>
          <dt>{t('containers.updated')}</dt>
          <dd>{formatters.dateTime(container.LastUpdateUtc)}</dd>
        </div>
      </dl>

      <div className="detail-layout">
        <div className="detail-nav" role="tablist" aria-orientation="vertical" aria-label={t('common.typeDetails', { type: t('common.typeContainer') })}>
          {sections.map(({ key, label }, index) => (
            <button
              key={key}
              type="button"
              role="tab"
              id={`container-tab-${key}`}
              aria-selected={section === key}
              aria-controls={`container-section-${key}`}
              tabIndex={section === key ? 0 : -1}
              className={`detail-nav-item${section === key ? ' is-active' : ''}`}
              onClick={() => setSection(key)}
              onKeyDown={(event) => {
                const step = { ArrowDown: 1, ArrowRight: 1, ArrowUp: -1, ArrowLeft: -1 }[event.key];
                if (!step) return;
                event.preventDefault();
                const next = sections[(index + step + sections.length) % sections.length].key;
                setSection(next);
                document.getElementById(`container-tab-${next}`)?.focus();
              }}
            >
              {label}
            </button>
          ))}
        </div>
        <div className="detail-panel">
          <section role="tabpanel" id="container-section-connect" aria-labelledby="container-tab-connect" hidden={section !== 'connect'}>
            <h3 className="detail-heading">{t('warden.shares.howToConnect')}</h3>
            <ContainerConnect container={container.Name} />
          </section>
          <section role="tabpanel" id="container-section-settings" aria-labelledby="container-tab-settings" hidden={section !== 'settings'}>
            <h3 className="detail-heading">{t('containers.tags')}</h3>
            {editable ? (
              <TagEditor
                tags={tags}
                onChange={setTags}
                keyLabel={t('containers.tagKey')}
                valueLabel={t('containers.tagValue')}
                addLabel={t('containers.addTag')}
              />
            ) : Object.keys(container.Tags ?? {}).length ? (
              <div className="chip-list">
                {Object.entries(container.Tags).map(([key, value]) => (
                  <span className="chip is-static" key={key}>
                    {key}={value}
                  </span>
                ))}
              </div>
            ) : (
              <p className="muted">{t('common.none')}</p>
            )}
            {choices && protection ? (
              <>
                <h3 className="detail-heading">{t('containers.protection')}</h3>
                {editable && hasProtectionChoice(choices, protection) ? (
                  <ProtectionFields
                    idPrefix="edit"
                    choices={choices}
                    protection={protection}
                    draft={protectionDraft}
                    error={policyError}
                    onChange={(next) => {
                      setPolicyError(null);
                      if (next.Volatile && !protectionDraft.Volatile && container.ObjectCount > 0) setConfirmVolatile(true);
                      else setProtectionDraft(next);
                    }}
                  />
                ) : (
                  <ProtectionDetails protection={protection} choices={choices} />
                )}
              </>
            ) : null}
            <h3 className="detail-heading">{t('resp.section')}</h3>
            {editable ? (
              <RespIndexField
                idPrefix="edit"
                value={respIndexDraft}
                error={respError}
                onChange={(next) => {
                  setRespIndexDraft(next);
                  setRespError(null);
                }}
              />
            ) : (
              <dl className="detail-grid">
                <dt>{t('resp.label')}</dt>
                <dd>
                  {container.RespDatabaseIndex === undefined || container.RespDatabaseIndex === null
                    ? t('resp.notSet')
                    : formatters.number(container.RespDatabaseIndex)}
                </dd>
              </dl>
            )}

            {editable ? (
              <MultipartExpiryField
                idPrefix="edit"
                value={expiryDraft}
                error={expiryError}
                onChange={(next) => {
                  setExpiryDraft(next);
                  setExpiryError(null);
                }}
              />
            ) : (
              <dl className="detail-grid">
                <dt>{t('multipartExpiry.label')}</dt>
                <dd>
                  {container.MultipartUploadExpiryDays === undefined || container.MultipartUploadExpiryDays === null
                    ? t('multipartExpiry.notSet')
                    : formatters.number(container.MultipartUploadExpiryDays)}
                </dd>
              </dl>
            )}

            {editable ? (
              <DefaultTtlField
                idPrefix="edit"
                value={ttlDraft}
                error={ttlError}
                onChange={(next) => {
                  setTtlDraft(next);
                  setTtlError(null);
                }}
              />
            ) : (
              <dl className="detail-grid">
                <dt>{t('defaultTtl.label')}</dt>
                <dd>
                  <DefaultTtlValue seconds={container.DefaultTtlSeconds} />
                </dd>
              </dl>
            )}
          </section>
          <section role="tabpanel" id="container-section-files" aria-labelledby="container-tab-files" hidden={section !== 'files'}>
            <ContainerFilesDetails key={container.Id} container={container} />
            {api ? <FileAccess access={fileAccessDraft} onChange={editable && mayDo('Container', 'Update') ? setFileAccessDraft : null} /> : null}
          </section>
          <section role="tabpanel" id="container-section-cache" aria-labelledby="container-tab-cache" hidden={section !== 'cache'}>
            <h3 className="detail-heading">{t('cache.settings')}</h3>
            {serverMode === 'Memory' || cache?.Applicable === false ? (
              <CacheMemoryNote />
            ) : editable ? (
              <>
                <CacheSettingsFields
                  idPrefix="edit-cache"
                  draft={cacheDraft}
                  onChange={(next) => {
                    setCacheDraft(next);
                    setCacheError(null);
                  }}
                />
                {cacheError ? <p className="field-error">{cacheError}</p> : null}
              </>
            ) : cacheLoading ? (
              <p className="muted">{t('common.loading')}</p>
            ) : (
              <>
                <dl className="detail-grid">
                  <dt>{t('cache.enabledLabel')}</dt>
                  <dd>{cache?.Enabled ? t('common.yes') : t('common.no')}</dd>
                  {cache?.Enabled ? (
                    <>
                      <dt>{t('cache.policy')}</dt>
                      <dd>{cache.Policy}</dd>
                      <dt>{t('cache.maxObjects')}</dt>
                      <dd>{formatters.number(cache.MaxObjects)}</dd>
                      <dt>{t('cache.maxMemory')}</dt>
                      <dd>{cache.MaxMemoryBytes > 0 ? formatters.bytes(cache.MaxMemoryBytes) : t('cache.noCap')}</dd>
                      <dt>{t('cache.evictCount')}</dt>
                      <dd>{formatters.number(cache.EvictCount)}</dd>
                      <dt>{t('cache.maxObjectSize')}</dt>
                      <dd>
                        {cache.MaxCacheableObjectBytes > 0 ? formatters.bytes(cache.MaxCacheableObjectBytes) : t('cache.noCeiling')}
                      </dd>
                    </>
                  ) : null}
                </dl>

                {cache?.Enabled ? (
                  <>
                    <h3 className="detail-heading">{t('cache.statistics')}</h3>
                    <dl className="detail-grid">
                      <dt>{t('cache.hitRate')}</dt>
                      <dd>{formatters.percent(cache.HitRate)}</dd>
                      <dt>{t('cache.currentCount')}</dt>
                      <dd>{formatters.number(cache.CurrentCount)}</dd>
                      <dt>{t('cache.currentMemory')}</dt>
                      <dd>{formatters.bytes(cache.CurrentMemoryBytes)}</dd>
                      <dt>{t('cache.hits')}</dt>
                      <dd>{formatters.number(cache.HitCount)}</dd>
                      <dt>{t('cache.misses')}</dt>
                      <dd>{formatters.number(cache.MissCount)}</dd>
                      <dt>{t('cache.evictions')}</dt>
                      <dd>{formatters.number(cache.EvictionCount)}</dd>
                    </dl>
                  </>
                ) : (
                  <p className="muted">{t('cache.disabled')}</p>
                )}
              </>
            )}
          </section>
          <section role="tabpanel" id="container-section-versioning" aria-labelledby="container-tab-versioning" hidden={section !== 'versioning'}>
            <ContainerVersioningSection container={container} editable={editable} onChanged={onChanged} />
          </section>
          <section role="tabpanel" id="container-section-uploads" aria-labelledby="container-tab-uploads" hidden={section !== 'uploads'}>
            <h3 className="detail-heading">{t('multipart.section')}</h3>
            <p className="muted">{t('multipart.hint')}</p>
            {uploadsLoading ? (
              <p className="muted">{t('common.loading')}</p>
            ) : (
              <DataTable
                columns={uploadColumns}
                items={uploads}
                rowId={(item) => item.UploadId}
                emptyMessage={t('multipart.empty')}
                bulkDelete={{
                  enabled: mayDelete ? mayDelete('Object') : true,
                  deleteOne: (item) => client.abortMultipartUpload(container.Name, item.UploadId),
                  rowLabel: (item) => item.Key,
                  actionLabel: t('multipart.abortSelected'),
                  confirmMessage: (count) => t('multipart.bulkAbortConfirm', { count }),
                  successMessage: (count) => t('multipart.bulkAborted', { count }),
                  onDone: () => loadUploads(),
                }}
              />
            )}
          </section>
        </div>
      </div>
    </Modal>

    <ConfirmModal
      open={Boolean(abortTarget)}
      danger
      title={t('multipart.abortTitle')}
      message={abortTarget ? t('multipart.abortConfirm', { key: abortTarget.Key }) : ''}
      confirmLabel={t('multipart.abort')}
      onConfirm={submitAbort}
      onCancel={() => setAbortTarget(null)}
    />

    <ConfirmModal
      open={confirmVolatile}
      danger
      title={t('containers.volatileTitle', { container: container.Name })}
      message={t('containers.volatileMessage')}
      confirmLabel={t('containers.volatileConfirm')}
      onConfirm={() => {
        setProtectionDraft((previous) => ({ ...previous, Volatile: true }));
        setConfirmVolatile(false);
      }}
      onCancel={() => setConfirmVolatile(false)}
    />
    </>
  );
}
