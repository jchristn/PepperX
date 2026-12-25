/**
 * Choose a folder of a container (design/files/UX.md, "NFS export: add, edit, duplicate"): walk down from the path the
 * field holds, or from the root when that is not a folder, one level at a time.
 *
 * The server lists files and folders together, so a folder with many files may have pages without any folder. The
 * picker reads on until it has folders to show, up to `PAGES_AT_ONCE` pages; then it offers to go on.
 */

import React, { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { FolderIcon } from '@components/Icons.jsx';
import Modal from '@components/Modal.jsx';
import { folderLabel } from '@utils/nfsExports.js';
import { errorText } from '@utils/storage.js';

/** Pages read for one click while none of them has a folder. */
export const PAGES_AT_ONCE = 5;

const EMPTY = { folders: [], token: null, error: null };

export default function FolderPicker({ container, path = '', onClose, onChoose }) {
  const { t } = useTranslation();
  const { client } = useApp();
  // The way down from the root: `{ name, id }` of each folder. An ID is null until it is needed (a typed path).
  const [trail, setTrail] = useState(() => path.split('/').filter(Boolean).map((name) => ({ name, id: null })));
  const [listing, setListing] = useState(EMPTY);
  const [loading, setLoading] = useState(true);
  const request = useRef(0);
  const start = useRef(true);

  const load = useCallback(
    async (at, { id = null, token = null, before = [] } = {}) => {
      request.current += 1;
      const current = request.current;
      const isCurrent = () => request.current === current;
      setLoading(true);
      try {
        const folder = at.length === 0 ? 'root' : id ?? at[at.length - 1].id ?? (await client.resolveFilePath(container, at.map(({ name }) => name).join('/'))).Object.ObjectId;
        let folders = before;
        let next = token;
        for (let pages = 0; pages < PAGES_AT_ONCE; pages += 1) {
          const page = await client.listFolderEntries(container, folder, { continuationToken: next ?? undefined });
          if (!isCurrent()) return;
          folders = [...folders, ...page.items.filter((entry) => entry.Kind === 'Directory')];
          next = page.endOfResults ? null : page.continuationToken;
          if (!next || folders.length > before.length) break;
        }
        start.current = false;
        setListing({ folders, token: next, error: null });
      } catch (caught) {
        if (!isCurrent()) return;
        // The path typed in the field may not be a folder (yet): begin at the root instead.
        if (start.current && at.length > 0 && ['NotFound', 'NotADirectory'].includes(caught.errorType)) {
          start.current = false;
          setTrail([]);
          return;
        }
        start.current = false;
        setListing({ folders: before, token, error: caught });
      }
      if (isCurrent()) setLoading(false);
    },
    [client, container],
  );

  useEffect(() => {
    setListing(EMPTY);
    void load(trail);
  }, [load, trail]);

  // An answer that arrives after the dialog has closed is dropped.
  useEffect(() => () => { request.current += 1; }, []);

  const { folders, token, error } = listing;
  const chosen = trail.map(({ name }) => name).join('/');

  return (
    <Modal
      open
      onClose={onClose}
      title={t('exports.chooseFolderTitle', { container })}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose}>
            {t('common.cancel')}
          </button>
          <button type="button" className="button-primary" onClick={() => onChoose(folderLabel(chosen))} disabled={loading || Boolean(error)}>
            {t('exports.useFolder')}
          </button>
        </>
      }
    >
      <nav className="folder-trail" aria-label={t('exports.folderPath')} dir="ltr">
        {[container, ...trail.map(({ name }) => name)].map((name, index, names) => (
          <React.Fragment key={names.slice(0, index + 1).join('/')}>
            {index > 0 ? <span aria-hidden="true">/</span> : null}
            <button type="button" className="link-button mono" aria-current={index === trail.length ? 'location' : undefined} onClick={() => setTrail(trail.slice(0, index))}>
              {name}
            </button>
          </React.Fragment>
        ))}
      </nav>

      {error ? (
        <div className="banner banner-danger" role="alert">
          <span>{t('exports.foldersFailed', { message: errorText(t, error) })}</span>
          <button type="button" className="button-secondary" onClick={() => void load(trail, { token, before: folders })}>
            {t('common.retry')}
          </button>
        </div>
      ) : null}

      <ul className="folder-list" aria-busy={loading}>
        {folders.map((folder) => (
          <li key={folder.ObjectId}>
            <button type="button" aria-label={t('exports.openFolder', { name: folder.Name })} onClick={() => setTrail([...trail, { name: folder.Name, id: folder.ObjectId }])}>
              <FolderIcon size={16} />
              <span className="mono break-all" dir="ltr">
                {folder.Name}
              </span>
            </button>
          </li>
        ))}
      </ul>
      <p className="muted" role="status">
        {loading ? t('common.loading') : folders.length === 0 && !token && !error ? t('exports.noFolders') : null}
      </p>
      {token && !loading && !error ? (
        <button type="button" className="button-secondary" onClick={() => void load(trail, { token, before: folders })}>
          {t('exports.moreFolders')}
        </button>
      ) : null}
    </Modal>
  );
}
