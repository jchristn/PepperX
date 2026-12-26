/**
 * One upload of files and folders into a folder of the file browser. `start` first looks where each file goes, asks about
 * names that are taken (nothing is replaced unasked), then writes a few files at a time. A file goes to the server as it
 * is, so a large one is not read into the page. Every write that was not told to replace says so to the server, which
 * refuses it if the name was taken meanwhile.
 *
 * `ask(question)` shows the clash dialog and answers `{ choice, forAll }`.
 */

import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { eachOf, freeName, joinPath, lookUpTarget, nameProblem, parentPath, rootedPath, shownPath, splitPath } from '@utils/files.js';
import { errorText } from '@utils/storage.js';

export default function useUploads({ client, container, ask, typeLabel }) {
  const { t } = useTranslation();
  const [upload, setUpload] = useState(null);
  const controller = useRef(null);
  const latest = useRef(null);
  latest.current = { client, container, ask, typeLabel, t };

  // The page is left: what is on its way is stopped with it.
  useEffect(() => () => controller.current?.abort(), []);

  const running = Boolean(upload && !upload.isDone);
  useEffect(() => {
    if (!running) return undefined;
    const warn = (event) => event.preventDefault();
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [running]);

  const start = useCallback(async (files, folder) => {
    if (controller.current || files.length === 0) return null;
    const { client: api, container: into, ask: question, typeLabel: label, t: say } = latest.current;
    const abort = new AbortController();
    controller.current = abort;
    const state = { path: folder.path, total: files.length, done: 0, uploaded: 0, skipped: 0, bytes: 0, failed: [], current: null, isPreparing: true, isDone: false, isStopped: false };
    const show = () => setUpload({ ...state, failed: [...state.failed] });
    const fail = (path, message) => {
      state.failed.push({ path, message });
      state.done += 1;
    };
    show();

    // Where each file goes, and what is there.
    const planned = [];
    const absent = new Map();
    const lookUp = async ({ file, path }) => {
      if (abort.signal.aborted) return;
      const problem = path.split('/').map(nameProblem).find(Boolean);
      if (problem) {
        fail(path, say(...problem));
        return;
      }
      try {
        const { path: target, existing } = await lookUpTarget(api, into, folder.path, path, absent);
        if (existing?.Kind === 'Directory') fail(path, say('files.folderInTheWay', { name: shownPath(splitPath(target).pop()) }));
        else if (existing?.Kind === 'StructuredValue') fail(path, say('files.structuredUpload', { name: file.name, type: label(existing.ValueType) }));
        else planned.push({ file, path, target, clash: Boolean(existing) });
      } catch (error) {
        fail(path, errorText(say, error));
      }
    };
    await eachOf(files, lookUp);
    show();

    const clashes = planned.filter((entry) => entry.clash);
    const taken = new Set(planned.map((entry) => shownPath(entry.target)));
    let always = null;
    for (const [index, entry] of clashes.entries()) {
      if (abort.signal.aborted) break;
      const parent = parentPath(entry.target);
      const name = splitPath(entry.target).pop();
      const isTaken = async (candidate) => {
        const wanted = joinPath(parent, candidate);
        return taken.has(shownPath(wanted)) || Boolean((await lookUpTarget(api, into, parent, candidate)).existing);
      };
      try {
        const newName = !always || always === 'keepBoth' ? await freeName(shownPath(name), isTaken) : null;
        let choice = always;
        if (!choice) {
          const answer = await question({ name: shownPath(name), path: rootedPath(parent), newName, others: clashes.length - index - 1, choices: ['replace', 'keepBoth', 'skip'] });
          choice = answer.choice;
          if (answer.forAll) always = choice;
        }
        if (choice === 'cancel') abort.abort();
        if (choice === 'skip') {
          entry.isSkipped = true;
          state.skipped += 1;
          state.done += 1;
        }
        if (choice === 'replace') entry.replace = true;
        if (choice === 'keepBoth') {
          entry.target = joinPath(parent, newName);
          taken.add(shownPath(entry.target));
        }
      } catch (error) {
        entry.isSkipped = true;
        fail(entry.path, errorText(say, error));
      }
    }

    state.isPreparing = false;
    show();
    await eachOf(
      planned.filter((entry) => !entry.isSkipped),
      async ({ file, path, target, replace }) => {
        if (abort.signal.aborted) return;
        state.current = path;
        show();
        try {
          await api.writeObject(into, target, file, { contentType: file.type || 'application/octet-stream', noOverwrite: !replace, signal: abort.signal });
          state.uploaded += 1;
          state.bytes += file.size ?? 0;
          state.done += 1;
        } catch (error) {
          if (abort.signal.aborted) return;
          fail(path, errorText(say, error, { conflict: say('files.nameExists', { name: shownPath(splitPath(target).pop()) }) }));
        }
        show();
      },
    );

    state.isDone = true;
    state.isStopped = abort.signal.aborted;
    state.current = null;
    controller.current = null;
    show();
    return state;
  }, []);

  const cancel = useCallback(() => controller.current?.abort(), []);
  const dismiss = useCallback(() => setUpload(null), []);
  return { upload, isRunning: running, start, cancel, dismiss };
}
