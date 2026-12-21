/**
 * Pieces the Snapshots page and its dialogs share: form errors tied to their field, the heading that takes the focus
 * when a dialog changes to its result, a clone's copy progress, and what a rollback would change (the dry run), which
 * the Roll back dialog and "Compare with live" both show.
 */

import React, { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { Badge } from '@components/Badges.jsx';
import DataTable from '@components/DataTable.jsx';
import { ErrorBanner } from '@components/EmptyState.jsx';
import KeyLabel from '@components/KeyLabel.jsx';
import Modal from '@components/Modal.jsx';
import { keyId, objectKeyOf } from '@utils/keys.js';
import { pathFor } from '../../navigation.js';

/** How often a clone still copying is re-read. */
export const CLONE_POLL_MS = 1000;

/** Badge tone for a clone state (`Copying`, `Ready`, `Failed`). */
export function cloneTone(state) {
  if (state === 'Ready') return 'success';
  if (state === 'Failed') return 'danger';
  return 'info';
}

/** A clone's copy as a 0..1 ratio. */
export function cloneRatio(clone) {
  if (!clone) return 0;
  if (clone.State === 'Ready') return 1;
  if (Number.isFinite(clone.PercentComplete)) return Math.max(0, Math.min(1, clone.PercentComplete / 100));
  if (clone.TotalObjects > 0) return Math.min(1, (clone.CopiedObjects ?? 0) / clone.TotalObjects);
  return 0;
}

/** The Snapshots page of one container. */
export function snapshotsPath(container) {
  return `${pathFor('snapshots')}?container=${encodeURIComponent(container)}`;
}

/** Whether a rollback or restore result is only partial: the node answers 200 either way. */
export function isPartial(result) {
  return result?.Succeeded === false || (result?.Failed ?? 0) > 0;
}

/**
 * What a refusal of a snapshot call says: this page's own sentence when snapshots are turned off (the server's names an
 * administrator's route, which a tenant cannot call), otherwise the server's message.
 */
export function snapshotErrorText(t, error) {
  if (error?.isNetworkError) return t('errors.unreachable');
  if (error?.errorType === 'SnapshotsDisabled') return t('warden.snapshots.disabled');
  return error?.message || t('common.error');
}

/** An `ErrorBanner` that words a refusal as {@link snapshotErrorText}. */
export function SnapshotErrorBanner({ error, onRetry = null }) {
  const { t } = useTranslation();
  return <ErrorBanner error={error ? { message: snapshotErrorText(t, error) } : null} onRetry={onRetry} />;
}

/** Whether the server refused a name because something has it already (Warden's own answer for a container is `ContainerExists`). */
export function isNameTaken(error) {
  return error?.status === 409 && ['Conflict', 'ContainerExists'].includes(error.errorType);
}

/**
 * Whether the container a snapshot was taken of still stands: `live`, `deleted`, or `earlier` (deleted, and another
 * container has its name now). `live` maps the names of the tenant's containers to their IDs; without it (the list is
 * unknown or not complete) the container counts as live, so nothing is refused on a guess.
 */
export function containerStateOf(snapshot, live) {
  if (!snapshot || !live) return 'live';
  if (!live.has(snapshot.ContainerName)) return 'deleted';
  const id = live.get(snapshot.ContainerName);
  return id && snapshot.ContainerId && snapshot.ContainerId !== id ? 'earlier' : 'live';
}

/** The badge of a container that is gone, or nothing. */
export function ContainerStateBadge({ state }) {
  const { t } = useTranslation();
  if (state === 'live') return null;
  return <Badge tone="warning">{state === 'earlier' ? t('warden.snapshots.earlierBadge') : t('warden.snapshots.containerDeleted')}</Badge>;
}

/**
 * One error of a form: `fail(field, message)` ties it to the field with that ID, which takes the focus; a null field
 * is an error of the whole form (a refusal of the server). Spread `aria(field)` on the input and pass `of(field)` to
 * its `Field`; show `form` at the end of the dialog.
 */
export function useFormError() {
  const [error, setError] = useState(null);

  useEffect(() => {
    if (error?.field) document.getElementById(error.field)?.focus();
  }, [error]);

  const fail = useCallback((field, message) => setError({ field, message }), []);
  const clear = useCallback(() => setError(null), []);

  return useMemo(
    () => ({
      fail,
      clear,
      form: error && !error.field ? error.message : null,
      of: (field) => (error?.field === field ? error.message : null),
      aria: (field) => (error?.field === field ? { 'aria-invalid': true, 'aria-describedby': `${field}-error` } : {}),
    }),
    [error, fail, clear],
  );
}

export function FormError({ message }) {
  if (!message) return null;
  return (
    <p className="field-error" role="alert">
      {message}
    </p>
  );
}

/** The heading of a dialog's result. It takes the focus, because the button that had it is gone. */
export function ResultHeading({ children }) {
  const ref = useRef(null);
  useEffect(() => {
    ref.current?.focus();
  }, []);
  return (
    <h3 className="detail-heading" ref={ref} tabIndex={-1}>
      {children}
    </h3>
  );
}

export function WarningList({ warnings }) {
  if (!warnings?.length) return null;
  return (
    <ul className="issue-list">
      {warnings.map((warning) => (
        <li key={warning}>{warning}</li>
      ))}
    </ul>
  );
}

/**
 * A clone's copy: a bar and the counts while it copies, the counts alone when it has ended (the state's badge says
 * the rest). Screen readers hear the progress at each quarter, not on every poll.
 */
export function CloneProgress({ clone }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!clone) return null;
  const copying = clone.State === 'Copying';
  const ratio = cloneRatio(clone);
  return (
    <div className="backup-progress">
      {copying ? (
        <div className="usage-bar is-working" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(ratio * 100)} aria-label={t('warden.snapshots.cloneProgress')}>
          <span style={{ width: `${ratio * 100}%` }} />
        </div>
      ) : null}
      <span>
        {copying ? `${formatters.percent(ratio, 0)} · ` : ''}
        {t('warden.snapshots.copiedValue', { copied: formatters.number(clone.CopiedObjects), total: formatters.number(clone.TotalObjects) })}
        {` · ${formatters.bytes(clone.CopiedBytes)}`}
      </span>
      <span className="visually-hidden" role="status">
        {copying ? t('warden.snapshots.cloneAnnounce', { percent: formatters.percent(Math.floor(ratio * 4) / 4, 0) }) : ''}
      </span>
      {clone.FailedObjects > 0 ? (
        <span className="text-danger">
          {t('warden.snapshots.failedKeys')}: {formatters.number(clone.FailedObjects)}
        </span>
      ) : null}
      {clone.Error ? <span className="text-danger">{clone.Error}</span> : null}
    </div>
  );
}

/** The name of a clone (a link to its objects) and its state. */
export function CloneName({ clone }) {
  const { t } = useTranslation();
  return (
    <>
      <Link to={`${pathFor('containers')}/${encodeURIComponent(clone.ContainerName)}`}>{clone.ContainerName}</Link>{' '}
      <Badge tone={cloneTone(clone.State)}>{t(`warden.snapshots.cloneState.${clone.State}`, { defaultValue: clone.State })}</Badge>
    </>
  );
}

/**
 * What a rollback to `snapshot` would change now (`WardenDataClient.previewRollback`): `{ loading, result, error }`.
 */
export function useRollbackPreview(snapshot) {
  const { client } = useApp();
  const [state, setState] = useState({ loading: true, result: null, error: null });
  const id = snapshot?.Id;
  const container = snapshot?.ContainerName;

  useEffect(() => {
    if (!id) return undefined;
    const controller = new AbortController();
    setState({ loading: true, result: null, error: null });
    client
      .previewRollback(container, id, { signal: controller.signal })
      .then((result) => !controller.signal.aborted && setState({ loading: false, result, error: null }))
      .catch((error) => !controller.signal.aborted && setState({ loading: false, result: null, error }));
    return () => controller.abort();
  }, [client, container, id]);

  return state;
}

/**
 * The counts of a preview and its keys. `mode` words them: `change` for a rollback about to run (keys behind a
 * button), `compare` for a comparison (keys shown).
 */
export function RollbackChanges({ preview, mode = 'change' }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const listId = useId();
  const compare = mode === 'compare';
  const [open, setOpen] = useState(compare);
  const { loading, result, error } = preview;

  if (error) return <FormError message={t('warden.snapshots.changesFailed', { error: snapshotErrorText(t, error) })} />;

  const changes = result?.Changes ?? [];
  const same = !result?.KeysRestored && !result?.KeysDeleted;
  // One live region for the wait and the answer, so a screen reader hears the figures when they arrive.
  return (
    <>
      <div role="status">
        {loading ? <p className="muted">{t('warden.snapshots.changesLoading')}</p> : null}
        {result ? (
          <>
            <dl className="detail-grid">
              <dt>{compare ? t('warden.snapshots.compareRestore') : t('warden.snapshots.changeRestore')}</dt>
              <dd>{formatters.number(result.KeysRestored ?? 0)}</dd>
              <dt>{compare ? t('warden.snapshots.compareDelete') : t('warden.snapshots.changeDelete')}</dt>
              <dd className={!compare && result.KeysDeleted > 0 ? 'text-danger' : ''}>{formatters.number(result.KeysDeleted ?? 0)}</dd>
              <dt>{compare ? t('warden.snapshots.compareSame') : t('warden.snapshots.changeSame')}</dt>
              <dd>{formatters.number(result.KeysUnchanged ?? 0)}</dd>
              {result.ExpiredSkipped > 0 ? (
                <>
                  <dt>{t('warden.snapshots.expiredSkipped')}</dt>
                  <dd>{formatters.number(result.ExpiredSkipped)}</dd>
                </>
              ) : null}
            </dl>
            {same ? <p>{t('warden.snapshots.changesNone')}</p> : null}
            <p className="field-hint">{compare ? t('warden.snapshots.compareEstimate') : t('warden.snapshots.changesEstimate')}</p>
          </>
        ) : null}
      </div>
      {changes.length && !compare ? (
        <button type="button" className="link-button snapshot-changes-toggle" aria-expanded={open} aria-controls={open ? listId : undefined} onClick={() => setOpen((previous) => !previous)}>
          {open ? t('warden.snapshots.hideKeys') : t('warden.snapshots.showKeys')}
        </button>
      ) : null}
      {changes.length && open ? (
        <div id={listId}>
          {result.ChangesTruncated ? <p className="field-hint">{t('warden.snapshots.changesTruncated', { count: changes.length })}</p> : null}
          {/* The list scrolls, so the keyboard must be able to reach it. */}
          <div className="snapshot-changes" role="region" aria-label={t('warden.snapshots.changedKeys')} tabIndex={0}>
            <DataTable
              columnsControl={false}
              columns={[
                { key: 'Key', label: t('warden.snapshots.key'), render: (item) => <KeyLabel item={objectKeyOf(item)} className="mono break-all" /> },
                {
                  key: 'Change',
                  label: t('warden.snapshots.changeColumn'),
                  render: (item) => (
                    <Badge tone={item.Change === 'Delete' ? (compare ? 'info' : 'danger') : 'warning'}>
                      {compare
                        ? t(`warden.snapshots.compareKind.${item.Change}`, { defaultValue: item.Change })
                        : t(`warden.snapshots.changeKind.${item.Change}`, { defaultValue: item.Change })}
                    </Badge>
                  ),
                },
              ]}
              items={changes}
              rowId={(item) => keyId(objectKeyOf(item))}
            />
          </div>
        </div>
      ) : null}
    </>
  );
}

/** Compare the live container with a snapshot, from the same preview as Roll back. Changes nothing. */
export function CompareModal({ snapshot, onClose }) {
  const { t } = useTranslation();
  const preview = useRollbackPreview(snapshot);
  if (!snapshot) return null;
  return (
    <Modal
      open
      onClose={onClose}
      title={t('warden.snapshots.compareTitle', { container: snapshot.ContainerName, name: snapshot.Name || snapshot.Id })}
      subtitle={t('warden.snapshots.compareHint')}
      size="medium"
      footer={
        <button type="button" className="button-primary" onClick={onClose}>
          {t('common.close')}
        </button>
      }
    >
      <RollbackChanges preview={preview} mode="compare" />
    </Modal>
  );
}
