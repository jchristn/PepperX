/**
 * A container as folders and files (design/files/UX.md "Files tab", U2): `/data/containers/:container/files?path=`.
 *
 * One folder is listed at a time, a page at a time, in the server's order with folders first; the filter is the server's
 * prefix. Every change names its entry by the folder's object ID and the exact name that is on screen, so a folder that
 * is renamed meanwhile, or a name with odd characters, never makes it act on something else. A path that is a file opens
 * its folder and its details, so other pages can link to a file.
 *
 * In a Warden data plane `mayDo` says what the caller may do and controls they may not use are left out. Writing a file
 * asks for Object:Update there and a new folder for Object:Create; a rename that replaces a file also for Object:Delete.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import useUploads from '@hooks/useUploads.js';
import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import { copyToClipboard } from '@components/CopyButton.jsx';
import { useValueTypeLabel } from '@components/DataTypePanels.jsx';
import DataTable from '@components/DataTable.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import ClashDialog from '@components/files/ClashDialog.jsx';
import DeleteFilesDialog from '@components/files/DeleteFilesDialog.jsx';
import FileDetailsDialog from '@components/files/FileDetailsDialog.jsx';
import FileName from '@components/files/FileName.jsx';
import MoveDialog from '@components/files/MoveDialog.jsx';
import NewFolderDialog, { nameRefusal } from '@components/files/NewFolderDialog.jsx';
import PermissionBits from '@components/files/PermissionBits.jsx';
import RenameField from '@components/files/RenameField.jsx';
import ZipPanel from '@components/files/ZipPanel.jsx';
import UploadPanel, { UPLOAD_PANEL_ID } from '@components/files/UploadPanel.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { FileIcon, FolderIcon, PlusIcon, RefreshIcon, UploadIcon } from '@components/Icons.jsx';
import PageHeader, { Card } from '@components/PageHeader.jsx';
import ContainerTabs from '@components/snapshots/ContainerTabs.jsx';
import { isVersioned } from '@utils/api.js';
import { CONTAINERS_PATH, containerPath } from '@utils/containerPaths.js';
import { downloadName, saveObject, saveZip } from '@utils/download.js';
import {
  BATCH_LIMIT,
  ENTRIES_PER_PAGE,
  batchEntries,
  chosenFiles,
  droppedFiles,
  entryId,
  filesPath,
  foldersFirst,
  hasEdgeSpace,
  isDownloadable,
  isFolder,
  isLink,
  isRoot,
  joinPath,
  nameRef,
  parentPath,
  pathFromParams,
  rootedPath,
  shownPath,
  splitPath,
} from '@utils/files.js';
import { encodeBase64, isBytes, keyQuery } from '@utils/keys.js';
import { errorText } from '@utils/storage.js';

/** The width below which the size and time move under the name, and the owner and permission columns go. */
const NARROW = '(max-width: 720px)';

function useNarrow() {
  const [narrow, setNarrow] = useState(() => Boolean(window.matchMedia?.(NARROW).matches));
  useEffect(() => {
    const query = window.matchMedia?.(NARROW);
    if (!query?.addEventListener) return undefined;
    const update = () => setNarrow(query.matches);
    query.addEventListener('change', update);
    return () => query.removeEventListener('change', update);
  }, []);
  return narrow;
}

/** Whether an error says the folder of this page is not there, rather than the container or the server. */
function isFolderGone(error) {
  return error?.errorType === 'StaleObject' || error?.errorType === 'NotADirectory' || (error?.errorType === 'NotFound' && error.context?.ResolvedPath !== undefined);
}

export default function FilesView() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { container } = useParams();
  const [params, setParams] = useSearchParams();
  const { client, notify, mayDo } = useApp();
  const formatters = useFormatters();
  const typeLabel = useValueTypeLabel();
  const narrow = useNarrow();
  const can = useCallback((operation) => (mayDo ? mayDo('Object', operation) : true), [mayDo]);

  const search = params.toString();
  const path = React.useMemo(() => pathFromParams(new URLSearchParams(search)), [search]);
  const filter = params.get('filter') ?? '';

  const [folder, setFolder] = useState(null);
  const [entries, setEntries] = useState([]);
  const [total, setTotal] = useState(0);
  const [token, setToken] = useState(null);
  const [loading, setLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [moreFailed, setMoreFailed] = useState(false);
  const [error, setError] = useState(null);
  const [record, setRecord] = useState(null);
  const [filterDraft, setFilterDraft] = useState(filter);
  const [selected, setSelected] = useState(() => new Set());

  const [renaming, setRenaming] = useState(null);
  const [replacing, setReplacing] = useState(null);
  const [details, setDetails] = useState(null);
  const [deleting, setDeleting] = useState(null);
  const [moving, setMoving] = useState(null);
  const [newFolder, setNewFolder] = useState(false);
  const [clash, setClash] = useState(null);
  const [dragging, setDragging] = useState(false);
  const [focusOn, setFocusOn] = useState(null);
  const [zip, setZip] = useState(null);

  const request = useRef(0);
  const dragDepth = useRef(0);
  const zipStop = useRef(null);
  const filesInput = useRef(null);
  const folderInput = useRef(null);
  const page = useRef(null);
  const entriesRef = useRef(entries);
  entriesRef.current = entries;

  /** Go to a folder. `replace` when the URL that is left would only lead back here. */
  const open = useCallback((to, options) => navigate(filesPath(container, to), options), [navigate, container]);

  /**
   * Read the folder from its first page. `after` is set after a change made here: then as many rows as were loaded are
   * read, up to one page of the server, and a folder that went away with its last file is left for the nearest that is
   * there (a folder nobody created exists only while something is in it).
   */
  const load = useCallback(
    async ({ after = false } = {}) => {
      if (!client) return;
      request.current += 1;
      const current = request.current;
      const isCurrent = () => request.current === current;
      setLoading(true);
      setError(null);
      setMoreFailed(false);
      try {
        const found = await client.resolveFilePath(container, path);
        if (!isCurrent()) return;
        if (found.Object.Kind !== 'Directory') {
          const name = splitPath(path).pop();
          setDetails({ path, name: shownPath(name), objectId: found.Object.ObjectId, entry: { ...(isBytes(name) ? { NameBase64: encodeBase64(name) } : {}), Name: shownPath(name), ObjectId: found.Object.ObjectId, Kind: found.Object.Kind } });
          open(parentPath(path), { replace: true });
          return;
        }
        const here = { id: found.Object.ObjectId, path: isBytes(path) ? path : found.Path };
        const listing = await client.listFolderEntries(container, here.id, { prefix: filter, maxResults: Math.min(1000, Math.max(ENTRIES_PER_PAGE, after ? entriesRef.current.length : 0)) });
        if (!isCurrent()) return;
        setFolder(here);
        setEntries(listing.items);
        setTotal(listing.totalCount);
        setToken(listing.endOfResults ? null : listing.continuationToken);
        const ids = new Set(listing.items.map(entryId));
        setSelected((previous) => new Set([...previous].filter((id) => ids.has(id))));
      } catch (caught) {
        if (!isCurrent()) return;
        if (after && isFolderGone(caught) && !isRoot(path)) {
          notify(t('files.folderWentAway', { path: rootedPath(path) }), 'info');
          open(caught.context?.ResolvedPath ?? parentPath(path), { replace: true });
          return;
        }
        setError(caught);
        setFolder(null);
        setEntries([]);
        setToken(null);
      }
      setLoading(false);
    },
    [client, container, path, filter, open, notify, t],
  );

  const loadMore = async () => {
    request.current += 1;
    const current = request.current;
    setLoadingMore(true);
    setMoreFailed(false);
    try {
      const listing = await client.listFolderEntries(container, folder.id, { prefix: filter, maxResults: ENTRIES_PER_PAGE, continuationToken: token });
      if (request.current === current) {
        // A name can be listed twice when the folder changed between the pages.
        setEntries((previous) => {
          const known = new Set(previous.map(entryId));
          return [...previous, ...listing.items.filter((entry) => !known.has(entryId(entry)))];
        });
        setTotal(listing.totalCount);
        setToken(listing.endOfResults ? null : listing.continuationToken);
      }
    } catch {
      if (request.current === current) setMoreFailed(true);
    }
    setLoadingMore(false);
  };

  // Another folder: nothing of the last one stays on screen.
  useEffect(() => {
    setEntries([]);
    setFolder(null);
    setSelected(new Set());
    setRenaming(null);
    setFilterDraft(filter);
    void load();
  }, [load]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    setRecord(null);
    if (!client) return undefined;
    let isCurrent = true;
    client
      .readContainer(container)
      .then((value) => isCurrent && setRecord(value))
      .catch(() => {});
    return () => {
      isCurrent = false;
    };
  }, [client, container]);

  // After a rename or a new folder, the focus goes to its row.
  useEffect(() => {
    if (!focusOn) return;
    page.current?.querySelector(`[data-entry="${CSS.escape(focusOn)}"]`)?.focus();
    setFocusOn(null);
  }, [focusOn]);

  const ask = useCallback(
    (question) =>
      new Promise((resolve) => {
        setClash({ ...question, answer: resolve });
      }).finally(() => setClash(null)),
    [],
  );
  const { upload, isRunning, start, cancel, dismiss } = useUploads({ client, container, ask, typeLabel });
  const loadRef = useRef(load);
  loadRef.current = load;

  const uploadFiles = async (files) => {
    if (!folder || files.length === 0) return;
    if (isRunning) {
      notify(t('files.uploadBusy'), 'warning');
      return;
    }
    const result = await start(files, folder);
    if (!result) return;
    if (result.uploaded > 0) notify(t('files.uploadDone', { count: result.uploaded, path: rootedPath(result.path) }), result.failed.length > 0 ? 'warning' : 'success');
    if (result.failed.length === 0 && !result.isStopped) dismiss();
    await loadRef.current({ after: true });
  };

  const setFilter = (value) => {
    const next = new URLSearchParams(params);
    if (value) next.set('filter', value);
    else next.delete('filter');
    if (next.toString() !== search) setParams(next, { replace: true });
  };

  const pathOf = (entry) => joinPath(folder.path, nameRef(entry));

  const showDetails = (entry, linkNote = null) => setDetails({ path: pathOf(entry), name: entry.Name, objectId: entry.ObjectId, entry, linkNote });

  const openEntry = async (entry) => {
    if (isFolder(entry)) {
      open(pathOf(entry));
      return;
    }
    if (isLink(entry)) {
      // A link to a folder opens the folder; any other shows what it is.
      try {
        const found = await client.resolveFilePath(container, pathOf(entry), { followSymlinks: true });
        if (found.Object.Kind === 'Directory') open(found.Path);
        else showDetails(entry);
      } catch (caught) {
        showDetails(entry, caught.errorType === 'NotFound' ? t('files.linkBroken', { container }) : errorText(t, caught));
      }
      return;
    }
    showDetails(entry);
  };

  const download = (entry) =>
    saveObject(client, client.objectUrl(container, pathOf(entry)), downloadName(pathOf(entry), { isEnvelope: entry.Kind === 'StructuredValue' }), entry.Attributes?.SizeBytes ?? 0).catch((caught) =>
      notify(t('objects.downloadFailed', { message: caught.message }), 'danger'),
    );

  // Like an upload, a zip download ends with the page.
  useEffect(() => () => zipStop.current?.abort(), []);

  /** Save entries of this folder as one zip archive, named after the entry when it is one. */
  const downloadZip = async (list) => {
    if (zipStop.current) {
      notify(t('files.zipBusy'), 'warning');
      return;
    }
    const stop = new AbortController();
    zipStop.current = stop;
    let shownAt = 0;
    const name = `${downloadName(list.length === 1 ? pathOf(list[0]) : isRoot(folder.path) ? container : folder.path)}.zip`;
    try {
      await saveZip(client, container, batchEntries(folder, list), name, {
        signal: stop.signal,
        onProgress: (bytes) => {
          // A chunk may be small: a few times a second is enough to look at.
          if (bytes > 0 && Date.now() - shownAt < 250) return;
          shownAt = Date.now();
          setZip({ name, bytes });
        },
      });
    } catch (caught) {
      if (!stop.signal.aborted) notify(t('files.zipFailed', { name, message: errorText(t, caught) }), 'danger');
    }
    zipStop.current = null;
    setZip(null);
  };

  const renamed = async (entry, name) => {
    notify(t('files.renamed', { from: entry.Name, to: name }), 'success');
    setRenaming(null);
    await load({ after: true });
    setFocusOn(entryId({ Name: name }));
  };

  /** Save a rename; answers what is wrong with the name, or null. */
  const rename = async (entry, name) => {
    try {
      await client.renameFolderEntry(container, { sourceId: folder.id, entry, name });
    } catch (caught) {
      if (caught.errorType === 'AlreadyExists' && !isFolder(entry) && caught.context?.ObjectId && can('Delete')) {
        const there = await client.readFileObject(container, caught.context.ObjectId).catch(() => null);
        if (there && (there.Kind === 'File' || isLink(there))) {
          setRenaming(null);
          setReplacing({ entry, name });
          return null;
        }
      }
      return nameRefusal(t, caught, name);
    }
    await renamed(entry, name);
    return null;
  };

  const startRename = (entry) => {
    setDetails(null);
    setRenaming(entryId(entry));
  };
  const startMove = (list) => {
    setDetails(null);
    setMoving(list);
  };
  const startDelete = (list) => {
    setDetails(null);
    setDeleting(list);
  };

  const menuFor = (entry) => [
    { key: 'open', label: t('files.open'), hidden: !isFolder(entry) && !isLink(entry), onClick: () => void openEntry(entry) },
    { key: 'details', label: t('files.details'), onClick: () => showDetails(entry) },
    { key: 'download', label: t('common.download'), hidden: !isDownloadable(entry), onClick: () => void download(entry) },
    { key: 'zip', label: t('files.downloadZip'), hidden: !isFolder(entry) || !can('Read'), onClick: () => void downloadZip([entry]) },
    // A name that is not text cannot be edited as text; it can still be moved and deleted.
    { key: 'rename', label: t('files.rename'), hidden: !can('Update') || Boolean(entry.NameBase64), onClick: () => startRename(entry) },
    { key: 'move', label: t('files.move'), hidden: !can('Update'), onClick: () => startMove([entry]) },
    {
      key: 'copyPath',
      label: t('files.copyPath'),
      hidden: Boolean(entry.NameBase64) || isBytes(folder?.path),
      onClick: () => void copyToClipboard(shownPath(pathOf(entry))).then((ok) => ok && notify(t('common.copied'), 'success')),
    },
    { key: 'object', label: t('files.openAsObject'), hidden: isFolder(entry), onClick: () => navigate(`${containerPath(container)}?${keyQuery(pathOf(entry))}`) },
    { key: 'delete', label: t('common.delete'), variant: 'danger', hidden: !can('Delete'), onClick: () => startDelete([entry]) },
  ];

  const sizeOf = (entry) => {
    if (isFolder(entry)) return null;
    if (isLink(entry)) return <Badge tone="neutral">{t('files.kind.Symlink')}</Badge>;
    if (entry.Kind === 'StructuredValue') return <Badge tone="info">{typeLabel(entry.Attributes?.ValueType)}</Badge>;
    if (entry.Kind !== 'File') return <Badge tone="neutral">{t(`files.kind.${entry.Kind}`, { defaultValue: entry.Kind })}</Badge>;
    return formatters.bytes(entry.Attributes?.SizeBytes ?? 0);
  };
  const modifiedOf = (entry) =>
    entry.Attributes?.ModifiedUtc ? <span title={formatters.dateTime(entry.Attributes.ModifiedUtc)}>{formatters.relative(entry.Attributes.ModifiedUtc)}</span> : <span className="muted">-</span>;

  const columns = [
    {
      key: 'Name',
      label: t('files.columnName'),
      required: true,
      cellClass: 'file-name-cell',
      render: (entry) => {
        const id = entryId(entry);
        if (renaming === id) {
          return (
            <RenameField
              name={entry.Name}
              isFolder={isFolder(entry)}
              onSave={(name) => rename(entry, name)}
              onCancel={() => {
                setRenaming(null);
                setFocusOn(id);
              }}
            />
          );
        }
        const label = <FileName name={nameRef(entry)} />;
        return (
          <span className="file-row-name">
            {isFolder(entry) ? <FolderIcon size={16} /> : <FileIcon size={16} />}
            <span className="cell-stack">
              {isFolder(entry) ? (
                <Link to={filesPath(container, pathOf(entry))} data-entry={id} onClick={(event) => event.stopPropagation()}>
                  <span className="visually-hidden">{t('files.kind.Directory')} </span>
                  {label}
                </Link>
              ) : (
                <button
                  type="button"
                  className="link-button"
                  data-entry={id}
                  onClick={(event) => {
                    event.stopPropagation();
                    void openEntry(entry);
                  }}
                >
                  {label}
                </button>
              )}
              {entry.Attributes?.SymlinkTarget ? (
                <span className="muted mono break-all" dir="ltr">
                  {'-> '}
                  {entry.Attributes.SymlinkTarget}
                </span>
              ) : null}
              {narrow ? (
                <span className="cell-note">
                  {sizeOf(entry)} {modifiedOf(entry)}
                </span>
              ) : null}
            </span>
          </span>
        );
      },
    },
    ...(narrow
      ? []
      : [
          { key: 'Size', label: t('files.columnSize'), align: 'right', render: sizeOf },
          { key: 'Modified', label: t('files.columnModified'), render: modifiedOf },
          { key: 'Owner', label: t('files.columnOwner'), render: (entry) => <span className="mono">{entry.Attributes?.Uid ?? '-'}</span> },
          { key: 'Group', label: t('files.columnGroup'), defaultHidden: true, render: (entry) => <span className="mono">{entry.Attributes?.Gid ?? '-'}</span> },
          { key: 'Permissions', label: t('files.columnPermissions'), defaultHidden: true, render: (entry) => <PermissionBits mode={entry.Attributes?.Mode} /> },
          { key: 'Type', label: t('files.columnType'), defaultHidden: true, render: (entry) => (entry.Kind === 'StructuredValue' ? typeLabel(entry.Attributes?.ValueType) : t(`files.kind.${entry.Kind}`, { defaultValue: entry.Kind })) },
        ]),
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (entry) => <ActionMenu label={t('files.actionsFor', { name: entry.Name })} items={menuFor(entry)} />,
    },
  ];

  const shown = foldersFirst(entries);
  const chosen = shown.filter((entry) => selected.has(entryId(entry)));
  const gone = isFolderGone(error) && !isRoot(path);
  const canUpload = can('Update') && Boolean(folder);
  const parts = splitPath(path);

  const hasFiles = (event) => Array.from(event.dataTransfer?.types ?? []).includes('Files');
  const dropHandlers = canUpload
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
          droppedFiles(event.dataTransfer).then(uploadFiles, (caught) => notify(t('files.dropFailed', { message: caught?.message ?? '' }), 'danger'));
        },
      }
    : {};

  const pickFiles = (event) => {
    const files = chosenFiles(event.target.files);
    // The same choice again must be a change.
    event.target.value = '';
    void uploadFiles(files);
  };

  const emptyMessage = filter ? t('files.emptyFiltered', { filter }) : canUpload ? t('files.empty') : t('files.emptyReadOnly');

  return (
    <div className={`page files-page${dragging ? ' is-dragging' : ''}`} ref={page} {...dropHandlers}>
      {upload ? (
        <a className="skip-link" href={`#${UPLOAD_PANEL_ID}`} onClick={(event) => { event.preventDefault(); document.getElementById(UPLOAD_PANEL_ID)?.focus(); }}>
          {t('files.goToUpload')}
        </a>
      ) : null}
      {dragging ? (
        <div className="drop-overlay" aria-hidden="true">
          <UploadIcon size={28} />
          <span>{t('files.dropHere', { path: rootedPath(path) })}</span>
        </div>
      ) : null}

      <PageHeader
        breadcrumb={<Link to={CONTAINERS_PATH}>{t('nav.containers')}</Link>}
        title={t('files.title', { container })}
        subtitle={t('files.subtitle')}
        actions={
          <>
            <button type="button" className="button-secondary" onClick={() => void load({ after: true })} disabled={loading}>
              <RefreshIcon size={16} />
              {t('common.refresh')}
            </button>
            <Link className="button-secondary" to={`${containerPath(container)}${isRoot(path) || isBytes(path) ? '' : `?prefix=${encodeURIComponent(`${path}/`)}`}`}>
              {t('files.showAsObjects')}
            </Link>
            {can('Create') ? (
              <button type="button" className="button-secondary" onClick={() => setNewFolder(true)} disabled={!folder}>
                <PlusIcon size={16} />
                {t('files.newFolder')}
              </button>
            ) : null}
            {can('Update') ? (
              <>
                <button type="button" className="button-secondary" onClick={() => folderInput.current?.click()} disabled={!canUpload || isRunning}>
                  <UploadIcon size={16} />
                  {t('files.uploadFolder')}
                </button>
                <button type="button" className="button-primary" onClick={() => filesInput.current?.click()} disabled={!canUpload || isRunning}>
                  <UploadIcon size={16} />
                  {t('files.uploadFiles')}
                </button>
                <input ref={filesInput} type="file" multiple hidden data-testid="upload-files" onChange={pickFiles} />
                <input ref={folderInput} type="file" webkitdirectory="" hidden data-testid="upload-folder" onChange={pickFiles} />
              </>
            ) : null}
          </>
        }
      />

      <ContainerTabs container={container} />

      <Card>
        <div className="files-bar">
          <nav aria-label={t('files.breadcrumb')} className="files-path" dir="ltr">
            <ol>
              {[container, ...parts].map((part, index) => {
                const to = parts.slice(0, index).reduce((parent, name) => joinPath(parent, name), '');
                const isLast = index === parts.length;
                return (
                  <li key={filesPath(container, to)}>
                    {index > 0 ? <span aria-hidden="true">/</span> : null}
                    <Link to={filesPath(container, to)} aria-current={isLast ? 'page' : undefined}>
                      <FileName name={part} />
                    </Link>
                  </li>
                );
              })}
            </ol>
            {folder ? (
              <button type="button" className="button-secondary button-small" onClick={() => setDetails({ path: folder.path, name: isRoot(folder.path) ? container : shownPath(parts[parts.length - 1]), objectId: folder.id, isRootFolder: isRoot(folder.path) })}>
                {t('files.folderDetails')}
              </button>
            ) : null}
          </nav>
          <form
            className="files-filter"
            role="search"
            onSubmit={(event) => {
              event.preventDefault();
              setFilter(filterDraft);
            }}
          >
            <label htmlFor="files-filter">{t('files.filter')}</label>
            <input
              id="files-filter"
              type="search"
              value={filterDraft}
              placeholder={t('files.filterPlaceholder')}
              spellCheck={false}
              autoComplete="off"
              onChange={(event) => {
                setFilterDraft(event.target.value);
                if (event.target.value === '') setFilter('');
              }}
              onBlur={() => setFilter(filterDraft)}
            />
          </form>
        </div>

        {gone ? (
          <div className="banner banner-warning" role="alert">
            <span>{error.errorType === 'NotADirectory' ? errorText(t, error) : t('files.folderGone')}</span>
            <Link className="button-secondary" to={filesPath(container, error.context?.ResolvedPath ?? parentPath(path))}>
              {t('files.openParent')}
            </Link>
          </div>
        ) : (
          <ErrorBanner error={error} onRetry={() => void load()} />
        )}

        {chosen.length > 0 ? (
          <div className="bulk-action-bar is-standalone" role="region" aria-label={t('table.bulkActions')}>
            <span aria-live="polite">{t('table.selected', { count: chosen.length })}</span>
            <div className="row">
              <button type="button" className="button-secondary button-small" onClick={() => setSelected(new Set())}>
                {t('table.clearSelection')}
              </button>
              {can('Read') ? (
                <button type="button" className="button-secondary button-small" onClick={() => void downloadZip(chosen)} disabled={chosen.length > BATCH_LIMIT} title={chosen.length > BATCH_LIMIT ? t('files.zipTooMany', { count: BATCH_LIMIT }) : undefined}>
                  {t('files.downloadZip')}
                </button>
              ) : null}
              {can('Update') ? (
                <button type="button" className="button-secondary button-small" onClick={() => startMove(chosen)}>
                  {t('files.move')}
                </button>
              ) : null}
              {can('Delete') ? (
                <button type="button" className="button-danger button-small" onClick={() => startDelete(chosen)}>
                  {t('common.delete')}
                </button>
              ) : null}
            </div>
          </div>
        ) : null}

        {error ? null : (
          <>
            <DataTable
              columnsKey="files"
              columns={columns}
              items={shown}
              loading={loading && entries.length === 0}
              emptyMessage={emptyMessage}
              rowId={entryId}
              rowLabel={(entry) => entry.Name}
              onRowClick={(entry) => void openEntry(entry)}
              selectable={can('Read') || can('Update') || can('Delete')}
              selected={selected}
              onSelectedChange={setSelected}
            />
            <div className="table-pagination">
              <span className="table-pagination-summary" role="status">
                {folder ? (entries.length < total ? t('files.shownOf', { shown: formatters.number(entries.length), total: formatters.number(total) }) : t('files.itemCount', { count: total })) : null}
              </span>
              {token ? (
                <div className="table-pagination-controls">
                  <button type="button" className="button-secondary" onClick={() => void loadMore()} disabled={loadingMore || loading}>
                    {loadingMore ? t('common.loading') : moreFailed ? t('files.loadMoreFailed') : t('files.loadMore')}
                  </button>
                </div>
              ) : null}
            </div>
          </>
        )}
      </Card>

      {newFolder && folder ? (
        <NewFolderDialog
          path={folder.path}
          onClose={() => setNewFolder(false)}
          onCreate={async (name) => {
            await client.createFolder(container, folder.id, name);
            setNewFolder(false);
            notify(t('files.folderCreated', { name }), 'success');
            await load({ after: true });
            setFocusOn(entryId({ Name: name }));
          }}
        />
      ) : null}

      {moving && folder ? (
        <MoveDialog
          client={client}
          container={container}
          folder={folder}
          entries={moving}
          mayReplace={can('Delete')}
          onClose={() => setMoving(null)}
          onMoved={async ({ moved, target, failure }) => {
            setMoving(null);
            if (moved > 0) notify(t('files.moved', { count: moved, target: rootedPath(target.path) }), failure ? 'warning' : 'success');
            if (failure) notify(failure, 'danger');
            await load({ after: true });
          }}
        />
      ) : null}

      {deleting && folder ? (
        <DeleteFilesDialog
          client={client}
          container={container}
          folder={folder}
          entries={deleting}
          versioned={isVersioned(record)}
          onClose={() => setDeleting(null)}
          onDeleted={async (count, isPartial = false) => {
            setDeleting(null);
            if (!isPartial) notify(t('files.deleteDone', { count }), 'success');
            await load({ after: true });
          }}
        />
      ) : null}

      {details ? (
        <FileDetailsDialog
          key={`${details.objectId}|${shownPath(details.path)}`}
          client={client}
          container={container}
          target={details}
          can={can}
          onClose={() => setDetails(null)}
          onChanged={() => void load({ after: true })}
          actions={
            // The dialog of the folder that is open offers no rename or delete: its row is in the folder above.
            details.entry && folder
              ? menuFor(details.entry)
                  .filter((item) => !item.hidden && ['download', 'zip', 'rename', 'move', 'delete'].includes(item.key))
                  .map((item) => ({ ...item, needsBytes: item.key === 'download' }))
              : []
          }
        />
      ) : null}

      <ConfirmModal
        open={Boolean(replacing)}
        danger
        title={t('files.replaceTitle', { name: replacing?.name ?? '' })}
        message={replacing ? t('files.replaceText', { name: replacing.name, folder: rootedPath(folder?.path) }) : ''}
        confirmLabel={t('files.replace')}
        onCancel={() => setReplacing(null)}
        onConfirm={async () => {
          const { entry, name } = replacing;
          try {
            await client.renameFolderEntry(container, { sourceId: folder.id, entry, name, replace: true });
          } catch (caught) {
            notify(errorText(t, caught), 'danger');
            setReplacing(null);
            return;
          }
          setReplacing(null);
          await renamed(entry, name);
        }}
      />

      {clash ? <ClashDialog {...clash} cancelLabel={t('files.clashCancel')} /> : null}
      <ZipPanel zip={zip} onCancel={() => zipStop.current?.abort()} />
      <UploadPanel upload={upload} onCancel={cancel} onClose={dismiss} />
      {/* A name that begins or ends with a space is drawn with a box; say it once, in words. */}
      {shown.some((entry) => hasEdgeSpace(entry.Name)) ? <p className="field-hint">{t('files.edgeSpaceLegend')}</p> : null}
    </div>
  );
}
