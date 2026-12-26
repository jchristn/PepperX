/**
 * Move files and folders into another folder of the container: choose it in the folder picker, then each entry is
 * renamed into it by the IDs of both folders. A name that is taken asks: replace it (a file for a file only), leave the
 * entry where it is, or stop. A folder cannot go into itself; the picker says so, and the server would refuse it.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import ClashDialog from '@components/files/ClashDialog.jsx';
import FolderPicker from '@components/files/FolderPicker.jsx';
import { DialogBanner } from '@components/storage/StorageActionDialog.jsx';
import { isFolder, isLink, rootedPath } from '@utils/files.js';
import { errorText } from '@utils/storage.js';

/** Whether an entry can take the place of the object that has its name: one that is not a folder, over a file or link. */
async function canReplace(client, container, entry, objectId) {
  if (isFolder(entry) || !objectId) return false;
  const there = await client.readFileObject(container, objectId).catch(() => null);
  return there?.Kind === 'File' || isLink(there);
}

export default function MoveDialog({ client, container, folder, entries, mayReplace = true, onClose, onMoved }) {
  const { t } = useTranslation();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const [clash, setClash] = useState(null);
  const folderIds = new Set(entries.filter(isFolder).map((entry) => entry.ObjectId));

  /** Ask about one clash; answers `{ choice, forAll }`. */
  const ask = (question) =>
    new Promise((resolve) => {
      setClash({ ...question, answer: resolve });
    }).finally(() => setClash(null));

  const move = async (label, target) => {
    if (target.id === folder.id) {
      setError(t('files.moveSame'));
      return;
    }
    setBusy(true);
    setError(null);
    let moved = 0;
    let always = null;
    let failure = null;
    for (const [index, entry] of entries.entries()) {
      const rename = (replace) => client.renameFolderEntry(container, { sourceId: folder.id, entry, targetId: target.id, replace });
      try {
        try {
          await rename(false);
        } catch (caught) {
          if (caught.errorType !== 'AlreadyExists') throw caught;
          const replaceable = mayReplace && (await canReplace(client, container, entry, caught.context?.ObjectId));
          let choice = always;
          if (!choice || (choice === 'replace' && !replaceable)) {
            const answer = await ask({ name: entry.Name, path: label, others: entries.length - index - 1, choices: replaceable ? ['replace', 'skip'] : ['skip'] });
            choice = answer.choice;
            if (answer.forAll) always = choice;
          }
          if (choice === 'cancel') break;
          if (choice === 'skip') continue;
          await rename(true);
        }
        moved += 1;
      } catch (caught) {
        failure = t('files.moveFailed', { name: entry.Name, message: errorText(t, caught) });
        break;
      }
    }
    setBusy(false);
    await onMoved({ moved, target, failure });
  };

  return (
    <>
      <FolderPicker
        container={container}
        path={folder.path}
        title={entries.length === 1 ? t('files.moveTitle', { name: entries[0].Name }) : t('files.moveManyTitle', { count: entries.length })}
        chooseLabel={t('files.moveHere')}
        isBusy={busy}
        refuse={(candidate) => (folderIds.has(candidate.ObjectId) ? t('files.moveIntoItself') : null)}
        onClose={onClose}
        onChoose={(label, target) => void move(label, target)}
      >
        <p className="muted">{t('files.moveFrom', { path: rootedPath(folder.path) })}</p>
        {error ? <DialogBanner id="move-error">{error}</DialogBanner> : null}
      </FolderPicker>
      {clash ? <ClashDialog {...clash} /> : null}
    </>
  );
}
