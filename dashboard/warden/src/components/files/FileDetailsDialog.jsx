/**
 * One file, folder, or link (design/files/UX.md "File details"): size, times, permissions, and what it is as an object.
 * It is read again by its object ID when it opens. Owner, group, permission bits, and Windows attributes can be edited;
 * a refused save (a client has the file open) says so and keeps the edits.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import Collapsible from '@components/Collapsible.jsx';
import CopyButton, { CopyableId } from '@components/CopyButton.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import FileName from '@components/files/FileName.jsx';
import PermissionBits, { PermissionEditor } from '@components/files/PermissionBits.jsx';
import { Field } from '@components/FilterBar.jsx';
import JsonViewer from '@components/JsonViewer.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import { containerPath } from '@utils/containerPaths.js';
import { isDownloadable, isLink, octalMode, parseMode, shownPath } from '@utils/files.js';
import { isBytes, keyQuery } from '@utils/keys.js';
import { errorText } from '@utils/storage.js';

/** The largest user or group ID (4294967295 means "nobody given" on the wire). */
export const MAX_FILE_ID = 4294967294;

/** The Windows attributes a person sets; the rest are kept as they are. */
const EDITABLE_DOS = ['ReadOnly', 'Hidden', 'System', 'Archive'];

function isFileId(text) {
  return /^\d{1,10}$/.test(String(text).trim()) && Number(text) <= MAX_FILE_ID;
}

/** What the API is sent for the edits: only what differs. */
export function attributeChanges(attributes, draft) {
  const changes = {};
  if (draft.mode !== parseMode(attributes.Mode)) changes.Mode = octalMode(draft.mode);
  if (Number(draft.uid) !== attributes.Uid) changes.Uid = Number(draft.uid);
  if (Number(draft.gid) !== attributes.Gid) changes.Gid = Number(draft.gid);
  const before = attributes.DosAttributes ?? [];
  const after = [...before.filter((name) => !EDITABLE_DOS.includes(name)), ...draft.dos];
  if (before.length !== after.length || after.some((name) => !before.includes(name))) changes.DosAttributes = after;
  return changes;
}

export default function FileDetailsDialog({ client, container, target, can, onClose, onChanged, actions = [] }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const { path, name, objectId, isRootFolder = false, linkNote = null } = target;

  const [object, setObject] = useState(null);
  const [error, setError] = useState(null);
  const [draft, setDraft] = useState(null);
  const [saveError, setSaveError] = useState(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    setError(null);
    try {
      setObject(await client.readFileObject(container, objectId));
    } catch (caught) {
      setError(caught);
    }
  }, [client, container, objectId]);

  useEffect(() => {
    void load();
  }, [load]);

  const attributes = object?.FileAttributes ?? null;
  const valid = draft && draft.mode !== null && isFileId(draft.uid) && isFileId(draft.gid);

  const save = async () => {
    if (!valid || busy) return;
    const changes = attributeChanges(attributes, draft);
    if (Object.keys(changes).length > 0) {
      setBusy(true);
      setSaveError(null);
      try {
        setObject(await client.updateFileAttributes(container, objectId, changes));
        setSaved(true);
        onChanged?.();
      } catch (caught) {
        setSaveError(caught.errorType === 'ShareModeConflict' ? t('files.lockedByClient', { name, holder: caught.context?.Holder ?? t('common.unknown') }) : errorText(t, caught));
        setBusy(false);
        return;
      }
      setBusy(false);
    }
    setDraft(null);
  };

  const time = (value) =>
    value ? <span title={formatters.dateTime(value)}>{formatters.relative(value)}</span> : <span className="muted">-</span>;
  const kind = object ? (object.Kind === 'StructuredValue' ? t(`valueTypes.${object.ValueType}`, { defaultValue: object.ValueType }) : t(`files.kind.${object.Kind}`, { defaultValue: object.Kind })) : null;
  const isFile = object && object.Kind !== 'Directory';

  return (
    <Modal
      open
      size="large"
      onClose={onClose}
      isBusy={busy}
      title={isRootFolder ? t('files.rootDetails', { container }) : name}
      subtitle={
        <span className="mono break-all" dir="ltr">
          /<FileName name={path} />
        </span>
      }
      footer={
        <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
          {t('common.close')}
        </button>
      }
    >
      <ErrorBanner error={error} onRetry={() => void load()} />
      {!object && !error ? <p role="status">{t('common.loading')}</p> : null}
      {linkNote ? (
        <div className="banner banner-warning" role="status">
          <span>{linkNote}</span>
        </div>
      ) : null}

      {object ? (
        <>
          <div className="row file-detail-actions">
            {actions
              .filter((action) => !action.needsBytes || isDownloadable(object))
              .map((action) => (
                <button key={action.key} type="button" className={action.variant === 'danger' ? 'button-danger' : 'button-secondary'} onClick={action.onClick} disabled={busy}>
                  {action.label}
                </button>
              ))}
          </div>

          <h3 className="detail-heading">{t('files.general')}</h3>
          <dl className="detail-grid">
            <dt>{t('files.columnType')}</dt>
            <dd>{kind}</dd>
            {object.SymlinkTarget ? (
              <>
                <dt>{t('files.linkTarget')}</dt>
                <dd className="mono break-all" dir="ltr">
                  {object.SymlinkTarget}
                </dd>
              </>
            ) : null}
            {isFile && !isLink(object) ? (
              <>
                <dt>{t('files.columnSize')}</dt>
                <dd>{formatters.bytes(object.SizeBytes)}</dd>
              </>
            ) : null}
            {object.EntryCount !== undefined && object.EntryCount !== null ? (
              <>
                <dt>{t('files.contents')}</dt>
                <dd>{t('files.itemCount', { count: object.EntryCount })}</dd>
              </>
            ) : null}
            <dt>{t('files.detailsObjectId')}</dt>
            <dd>
              <CopyableId value={object.ObjectId} />
            </dd>
            {attributes ? (
              <>
                <dt>{t('files.links')}</dt>
                <dd>{formatters.number(attributes.LinkCount)}</dd>
                <dt>{t('files.modified')}</dt>
                <dd>{time(attributes.ModifiedUtc)}</dd>
                <dt>{t('files.changed')}</dt>
                <dd>{time(attributes.ChangedUtc)}</dd>
                <dt>{t('files.created')}</dt>
                <dd>{time(attributes.BirthUtc)}</dd>
                <dt>{t('files.accessed')}</dt>
                <dd>{time(attributes.AccessedUtc)}</dd>
              </>
            ) : null}
          </dl>

          {attributes ? (
            <>
              <h3 className="detail-heading">{t('files.permissionsSection')}</h3>
              {draft ? (
                <div className="file-attributes-form">
                  <div className="form-columns">
                    <Field id="file-uid" label={t('fileAttributes.owner')} error={isFileId(draft.uid) ? null : t('files.idInvalid', { max: String(MAX_FILE_ID) })}>
                      <input id="file-uid" type="text" inputMode="numeric" value={draft.uid} onChange={(event) => setDraft({ ...draft, uid: event.target.value })} />
                    </Field>
                    <Field id="file-gid" label={t('fileAttributes.group')} error={isFileId(draft.gid) ? null : t('files.idInvalid', { max: String(MAX_FILE_ID) })}>
                      <input id="file-gid" type="text" inputMode="numeric" value={draft.gid} onChange={(event) => setDraft({ ...draft, gid: event.target.value })} />
                    </Field>
                  </div>
                  <PermissionEditor id="file-mode" legend={t('files.columnPermissions')} value={draft.mode} onChange={(mode) => setDraft({ ...draft, mode })} />
                  <fieldset className="plain-fieldset">
                    <legend>{t('files.windowsAttributes')}</legend>
                    <div className="permission-row">
                      {EDITABLE_DOS.map((flag) => (
                        <label key={flag} className="checkbox-row" htmlFor={`file-dos-${flag}`}>
                          <input
                            id={`file-dos-${flag}`}
                            type="checkbox"
                            checked={draft.dos.includes(flag)}
                            onChange={(event) => setDraft({ ...draft, dos: event.target.checked ? [...draft.dos, flag] : draft.dos.filter((entry) => entry !== flag) })}
                          />
                          <span>{t(`fileAttributes.windows.${flag}`)}</span>
                        </label>
                      ))}
                    </div>
                  </fieldset>
                  {saveError ? (
                    <div className="banner banner-danger" role="alert">
                      <span>{saveError}</span>
                    </div>
                  ) : null}
                  <div className="row">
                    <button type="button" className="button-secondary" onClick={() => setDraft(null)} disabled={busy}>
                      {t('common.cancel')}
                    </button>
                    <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={busy || !valid}>
                      {t('common.save')}
                    </KeepFocusButton>
                  </div>
                </div>
              ) : (
                <>
                  <dl className="detail-grid">
                    <dt>{t('fileAttributes.owner')}</dt>
                    <dd className="mono">{String(attributes.Uid)}</dd>
                    <dt>{t('fileAttributes.group')}</dt>
                    <dd className="mono">{String(attributes.Gid)}</dd>
                    <dt>{t('files.columnPermissions')}</dt>
                    <dd>
                      <PermissionBits mode={attributes.Mode} />
                    </dd>
                    <dt>{t('files.windowsAttributes')}</dt>
                    <dd>
                      {attributes.DosAttributes?.length
                        ? formatters.list(attributes.DosAttributes.map((flag) => t(`fileAttributes.windows.${flag}`, { defaultValue: flag })))
                        : t('common.none')}
                    </dd>
                  </dl>
                  {saved ? (
                    <p className="muted" role="status">
                      {t('files.attributesSaved', { name })}
                    </p>
                  ) : null}
                  {can('Update') ? (
                    <button
                      type="button"
                      className="button-secondary"
                      onClick={() => {
                        setSaveError(null);
                        setSaved(false);
                        setDraft({ mode: parseMode(attributes.Mode), uid: String(attributes.Uid), gid: String(attributes.Gid), dos: EDITABLE_DOS.filter((flag) => attributes.DosAttributes?.includes(flag)) });
                      }}
                    >
                      {t('files.editPermissions')}
                    </button>
                  ) : null}
                </>
              )}
            </>
          ) : null}

          {isFile ? (
            <>
              <h3 className="detail-heading">{t('files.asObject')}</h3>
              <dl className="detail-grid">
                <dt>{t('files.s3Key')}</dt>
                <dd>
                  <code className="mono break-all" dir="ltr">
                    <FileName name={path} />
                  </code>{' '}
                  {isBytes(path) ? null : <CopyButton value={shownPath(path)} />}
                </dd>
                {object.ContentType ? (
                  <>
                    <dt>{t('files.contentType')}</dt>
                    <dd className="mono">{object.ContentType}</dd>
                  </>
                ) : null}
                {object.ETag ? (
                  <>
                    <dt>{t('versioning.etag')}</dt>
                    <dd className="mono">{object.ETag}</dd>
                  </>
                ) : null}
              </dl>
              <Link to={`${containerPath(container)}?${keyQuery(path)}`}>{t('files.openAsObject')}</Link>
            </>
          ) : null}

          <Collapsible title="JSON" defaultOpen={false}>
            <JsonViewer value={object} />
          </Collapsible>
        </>
      ) : null}
    </Modal>
  );
}
