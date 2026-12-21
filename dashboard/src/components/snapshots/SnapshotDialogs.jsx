/**
 * The snapshot dialogs (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN12), shared by a container's Snapshots tab, a snapshot's page,
 * the node-wide Snapshots page, and the Lineage tab: take a snapshot, roll back, restore, clone (from a snapshot or
 * from the live container, waiting or following the copy), and create or edit a schedule. Each follows the backup
 * dialogs: a form, then the result in the same dialog.
 */

import React, { useEffect, useMemo, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import ConfirmModal from '../ConfirmModal.jsx';
import ContainerNameInput from '../ContainerNameInput.jsx';
import Modal from '../Modal.jsx';
import EmptyState from '../EmptyState.jsx';
import KeepFocusButton from '../KeepFocusButton.jsx';
import { Badge } from '../Badges.jsx';
import { Field } from '../FilterBar.jsx';
import { CapacityIcon } from '../Icons.jsx';
import { MISSING_VALUE } from '../../i18n/formatters.js';
import { SnapshotChanges, useSnapshotChanges } from './SnapshotChanges.jsx';
import {
  CONTAINER_NAME_PATTERN,
  CRON_PRESETS,
  KEEP_LIMITS,
  KEEP_RULES,
  MAX_RESTORE_KEYS,
  SNAPSHOT_RETENTION_LIMITS,
  cloneProgress,
  cloneTone,
  containerTabPath,
  looksLikeCron,
  parseKeyList,
  snapshotErrorText,
  snapshotExpiryFields,
  snapshotPath,
  snapshotTone,
  validKeep,
  validateScheduleName,
  validateSnapshotName,
} from '@utils/snapshots.js';
import { tabPath } from '@utils/navigation.js';

/** How often a clone's copy is re-read. */
export const CLONE_POLL_MS = 1000;

/** How long the schedule form rests before the preview of its keep rules is asked for. */
const PREVIEW_DELAY_MS = 400;

/** One error at a time: at the field it is about, which takes the focus, or for the whole form (`field` null). */
function useFormError() {
  const [error, setError] = useState(null);
  return {
    clear: () => setError(null),
    fail: (field, text) => {
      setError({ field, text });
      document.getElementById(field)?.focus();
    },
    failForm: (text) => setError({ field: null, text }),
    of: (field) => (error?.field === field ? error.text : null),
    form: error && !error.field ? error.text : null,
  };
}

function FormError({ text }) {
  return text ? (
    <p className="field-error" role="alert">
      {text}
    </p>
  ) : null;
}

/**
 * Forget what an earlier opening left behind while the new one renders. An effect would be too late: the old result
 * would be drawn once, and its heading would take the focus.
 */
function useOpeningReset(opening, reset) {
  const [seen, setSeen] = useState(opening);
  if (seen === opening) return;
  setSeen(opening);
  reset();
}

/** The heading of a result. It takes the focus, because the button that had it is gone. */
function ResultHeading({ children }) {
  const ref = useRef(null);
  useEffect(() => {
    ref.current?.focus();
  }, []);
  return (
    <h3 className="detail-heading" tabIndex={-1} ref={ref}>
      {children}
    </h3>
  );
}

export function SnapshotStateBadge({ state }) {
  const { t } = useTranslation();
  return <Badge tone={snapshotTone(state)}>{t(`snapshots.state.${state}`, { defaultValue: state })}</Badge>;
}

export function SnapshotKindLabel({ kind }) {
  const { t } = useTranslation();
  return <span title={t(`snapshots.kindHint.${kind}`, { defaultValue: '' }) || undefined}>{t(`snapshots.kind.${kind}`, { defaultValue: kind })}</span>;
}

/** A node with no snapshots at all: no snapshot store, or snapshots turned off. */
export function SnapshotsUnavailable({ error }) {
  const { t } = useTranslation();
  const disabled = error?.errorType === 'SnapshotsDisabled';
  return (
    <EmptyState
      icon={<CapacityIcon size={22} />}
      title={t('snapshots.unavailableTitle')}
      message={disabled ? t('snapshots.disabledHint') : t('snapshots.unavailableHint')}
      action={
        disabled ? (
          <Link className="button-secondary" to={tabPath('node', 'settings')}>
            {t('snapshots.openSettings')}
          </Link>
        ) : null
      }
    />
  );
}

/** A clone's copy: state, a progress bar while it copies, and the counts. Each further quarter is read out. */
export function CloneProgress({ clone }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!clone) return null;
  const ratio = cloneProgress(clone);
  const copying = clone.State === 'Copying';
  return (
    <div className="clone-progress">
      <p>
        <Link to={containerTabPath(clone.ContainerName)}>
          <strong>{clone.ContainerName}</strong>
        </Link>{' '}
        <Badge tone={cloneTone(clone.State)}>{t(`snapshots.cloneState.${clone.State}`, { defaultValue: clone.State })}</Badge>
      </p>
      <div className="backup-progress">
        {copying ? (
          <div className="usage-bar is-working" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(ratio * 100)} aria-label={t('snapshots.cloneProgress')}>
            <span style={{ width: `${ratio * 100}%` }} />
          </div>
        ) : null}
        <span className="muted">
          {copying ? `${formatters.percent(ratio)} · ` : null}
          {t('snapshots.copied', { copied: formatters.number(clone.CopiedObjects), total: formatters.number(clone.TotalObjects) })} · {formatters.bytes(clone.CopiedBytes)}
        </span>
        <span className="visually-hidden" role="status">
          {copying ? t('snapshots.clonePercent', { percent: formatters.percent(Math.floor(ratio * 4) / 4, 0) }) : null}
        </span>
      </div>
      {clone.FailedObjects > 0 ? <p className="field-error">{t('snapshots.cloneFailedObjects', { count: clone.FailedObjects })}</p> : null}
      {clone.Error ? <p className="field-error">{clone.Error}</p> : null}
    </div>
  );
}

/**
 * Take a snapshot of `container`, or of one named in the form when no container is given. Name and
 * description are optional; the expiry is never, a number of days, or a date and time.
 */
export function CreateSnapshotModal({ open, container = '', onClose, onCreated }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();

  const [picked, setPicked] = useState('');
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [expiryMode, setExpiryMode] = useState('never');
  const [retentionDays, setRetentionDays] = useState('');
  const [expiresAt, setExpiresAt] = useState('');
  const [busy, setBusy] = useState(false);
  const error = useFormError();

  useEffect(() => {
    if (!open) return;
    setPicked(container || '');
    setName('');
    setDescription('');
    setExpiryMode('never');
    setRetentionDays('');
    setExpiresAt('');
    error.clear();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, container]);

  const target = container || picked.trim();

  const submit = async (event) => {
    event.preventDefault();
    if (busy) return;
    if (!target) {
      error.fail('snapshot-container', t('snapshots.containerRequired'));
      return;
    }
    const nameError = validateSnapshotName(name, { optional: true });
    if (nameError) {
      error.fail('snapshot-name', t(nameError));
      return;
    }
    const expiry = snapshotExpiryFields(expiryMode, { retentionDays, expiresAt });
    if (expiry.error) {
      error.fail(expiryMode === 'days' ? 'snapshot-retention' : 'snapshot-expires', t(expiry.error, SNAPSHOT_RETENTION_LIMITS));
      return;
    }
    setBusy(true);
    error.clear();
    try {
      const snapshot = await client.createSnapshot(target, { name: name.trim(), description: description.trim(), ...expiry.fields });
      notify(t('snapshots.created', { name: snapshot?.Name ?? name, container: target }), 'success');
      await onCreated?.(snapshot);
      onClose();
    } catch (caught) {
      error.failForm(snapshotErrorText(t, caught));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onClose}
      title={t('snapshots.createTitle')}
      subtitle={container ? t('snapshots.createHintContainer', { container }) : t('snapshots.createHint')}
      size="medium"
      isBusy={busy}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton type="submit" form="snapshot-form" className="button-primary" disabled={busy}>
            {busy ? t('snapshots.creating') : t('snapshots.create')}
          </KeepFocusButton>
        </>
      }
    >
      <form id="snapshot-form" noValidate onSubmit={(event) => void submit(event)}>
        {!container ? (
          <Field id="snapshot-container" label={t('search.container')} hint={t('snapshots.containerHint')} error={error.of('snapshot-container')}>
            <ContainerNameInput id="snapshot-container" value={picked} onChange={setPicked} />
          </Field>
        ) : null}
        <Field id="snapshot-name" label={t('common.name')} hint={t('snapshots.nameHint')} error={error.of('snapshot-name')}>
          <input id="snapshot-name" type="text" maxLength={128} spellCheck={false} value={name} onChange={(event) => setName(event.target.value)} />
        </Field>
        <Field id="snapshot-description" label={t('snapshots.description')} hint={t('snapshots.descriptionHint')}>
          <textarea id="snapshot-description" rows={2} value={description} onChange={(event) => setDescription(event.target.value)} />
        </Field>
        <fieldset className="form-field plain-fieldset">
          <legend>{t('snapshots.expiry')}</legend>
          <div className="segmented is-radio">
            {['never', 'days', 'at'].map((mode) => (
              <label key={mode} className={expiryMode === mode ? 'is-active' : undefined}>
                <input type="radio" name="snapshot-expiry" value={mode} checked={expiryMode === mode} onChange={() => setExpiryMode(mode)} />
                {t(`snapshots.expiryMode.${mode}`)}
              </label>
            ))}
          </div>
          <p className="field-hint">{t(`snapshots.expiryModeHint.${expiryMode}`)}</p>
        </fieldset>
        {expiryMode === 'days' ? (
          <Field id="snapshot-retention" label={t('snapshots.retentionDays')} hint={t('snapshots.retentionHint', SNAPSHOT_RETENTION_LIMITS)} error={error.of('snapshot-retention')}>
            <input
              id="snapshot-retention"
              type="number"
              min={SNAPSHOT_RETENTION_LIMITS.min}
              max={SNAPSHOT_RETENTION_LIMITS.max}
              step="1"
              value={retentionDays}
              onChange={(event) => setRetentionDays(event.target.value)}
            />
          </Field>
        ) : null}
        {expiryMode === 'at' ? (
          <Field id="snapshot-expires" label={t('expiry.expiresAt')} hint={t('expiry.expiresAtHint')} error={error.of('snapshot-expires')}>
            <input id="snapshot-expires" type="datetime-local" value={expiresAt} onChange={(event) => setExpiresAt(event.target.value)} />
          </Field>
        ) : null}
        <FormError text={error.form} />
      </form>
    </Modal>
  );
}

/**
 * Roll `container` back to `snapshot`, after saying what that would change (a dry run). A safety snapshot is taken first
 * unless the operator unchecks it; without one the rollback cannot be undone, so the container's name must be typed.
 * The result stays in the dialog, says when keys failed, and offers to undo the rollback, which is the same dialog for
 * the safety snapshot.
 */
export function RollbackModal({ snapshot, container, onClose, onDone }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();

  const [undo, setUndo] = useState(null);
  const [preserve, setPreserve] = useState(true);
  const [safetyName, setSafetyName] = useState('');
  const [typed, setTyped] = useState('');
  const [busy, setBusy] = useState(false);
  const error = useFormError();
  const [result, setResult] = useState(null);

  useOpeningReset(snapshot, () => {
    setUndo(null);
    setResult(null);
  });

  const target = snapshot ? undo ?? snapshot : null;
  const changes = useSnapshotChanges(container, result ? null : target);

  const startOver = () => {
    setPreserve(true);
    setSafetyName('');
    setTyped('');
    error.clear();
    setResult(null);
  };

  useEffect(() => {
    if (!snapshot) return;
    setUndo(null);
    startOver();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [snapshot]);

  // Back from a result to the question: the button that asked for it is gone, so the focus goes to the first field.
  const askedAgain = useRef(false);
  useEffect(() => {
    if (result || !askedAgain.current) return;
    askedAgain.current = false;
    document.getElementById('rollback-preserve-input')?.focus();
  }, [result]);

  if (!target) return null;
  const confirmed = preserve || typed === container;
  const isPartial = Boolean(result) && (result.Succeeded === false || result.Failed > 0);

  const submit = async () => {
    const nameError = preserve ? validateSnapshotName(safetyName, { optional: true }) : null;
    if (nameError) {
      error.fail('rollback-safety-name', t(nameError));
      return;
    }
    setBusy(true);
    error.clear();
    try {
      const outcome = await client.rollbackSnapshot(container, target.Id, { preserveCurrent: preserve, safetySnapshotName: safetyName.trim() });
      setResult(outcome);
      const failed = outcome?.Succeeded === false || outcome?.Failed > 0;
      notify(failed ? t('snapshots.rolledBackPartly', { container, count: outcome.Failed ?? 0 }) : t('snapshots.rolledBack', { container, name: target.Name }), failed ? 'warning' : 'success');
      onDone?.(outcome);
    } catch (caught) {
      error.failForm(snapshotErrorText(t, caught));
    } finally {
      setBusy(false);
    }
  };

  const askAgain = (next) => {
    askedAgain.current = true;
    setUndo(next);
    startOver();
  };

  const undoRollback = async () => {
    const { SafetySnapshotId: id, SafetySnapshotName: name } = result;
    setBusy(true);
    try {
      askAgain(await client.readSnapshot(container, id));
    } catch {
      // The record only adds the time to the question.
      askAgain({ Id: id, Name: name || id });
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open
      onClose={onClose}
      title={t('snapshots.rollbackTitle', { name: target.Name })}
      subtitle={t('snapshots.rollbackSubtitle', { container })}
      size="medium"
      isBusy={busy}
      footer={
        result ? (
          <>
            {isPartial ? (
              <button type="button" className="button-secondary" onClick={() => askAgain(undo)} disabled={busy}>
                {t('snapshots.rollbackAgain')}
              </button>
            ) : null}
            {result.SafetySnapshotId ? (
              <button type="button" className="button-secondary" onClick={() => void undoRollback()} disabled={busy}>
                {t('snapshots.undoRollback')}
              </button>
            ) : null}
            <button type="button" className="button-primary" onClick={onClose} disabled={busy}>
              {t('common.close')}
            </button>
          </>
        ) : (
          <>
            <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
              {t('common.cancel')}
            </button>
            <KeepFocusButton className="button-danger" onClick={() => void submit()} disabled={busy || !confirmed}>
              {busy ? t('snapshots.rollingBack') : t('snapshots.rollback')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {result ? (
        <>
          <ResultHeading>{isPartial ? t('snapshots.rollbackResultPartly') : t('snapshots.rollbackResult')}</ResultHeading>
          {isPartial ? (
            <div className="banner banner-warning" role="alert">
              <span>
                {t('snapshots.rolledBackPartly', { container, count: result.Failed ?? 0 })}{' '}
                {result.SafetySnapshotId ? t('snapshots.partlyNext') : t('snapshots.partlyNextNoSafety')}
              </span>
            </div>
          ) : null}
          <dl className="detail-grid">
            <dt>{t('snapshots.keysRestored')}</dt>
            <dd>{formatters.number(result.KeysRestored)}</dd>
            <dt>{t('snapshots.keysDeleted')}</dt>
            <dd>{formatters.number(result.KeysDeleted)}</dd>
            <dt>{t('snapshots.keysUnchanged')}</dt>
            <dd>{formatters.number(result.KeysUnchanged)}</dd>
            <dt>{t('backups.expiredSkipped')}</dt>
            <dd>{formatters.number(result.ExpiredSkipped)}</dd>
            <dt>{t('backups.failedObjects')}</dt>
            <dd className={result.Failed > 0 ? 'text-danger' : ''}>{formatters.number(result.Failed)}</dd>
            <dt>{t('snapshots.safetySnapshot')}</dt>
            <dd>
              {result.SafetySnapshotId ? (
                <Link to={snapshotPath(container, result.SafetySnapshotId)} onClick={onClose}>
                  {result.SafetySnapshotName || result.SafetySnapshotId}
                </Link>
              ) : (
                t('snapshots.noSafetySnapshot')
              )}
            </dd>
            <dt>{t('requests.duration')}</dt>
            <dd>{formatters.duration(result.DurationMs)}</dd>
          </dl>
          {result.SafetySnapshotId ? <p className="field-hint">{t('snapshots.undoHint')}</p> : null}
          <WarningList warnings={result.Warnings} />
        </>
      ) : (
        <>
          <p>
            {t('snapshots.rollbackConfirm', {
              container,
              name: target.Name,
              asOf: target.AsOfUtc ? formatters.dateTime(target.AsOfUtc) : MISSING_VALUE,
            })}
          </p>
          <p className="field-hint">{t('snapshots.rollbackDetail')}</p>
          <SnapshotChanges state={changes} container={container} />
          <Field id="rollback-preserve-input" label={t('snapshots.safetySnapshot')} hint={preserve ? t('snapshots.safetyOnHint') : null}>
            <label className="checkbox-row" htmlFor="rollback-preserve-input">
              <input
                id="rollback-preserve-input"
                type="checkbox"
                aria-label={t('snapshots.safetyLabel')}
                checked={preserve}
                onChange={(event) => setPreserve(event.target.checked)}
              />
              <span>{t('snapshots.safetyLabel')}</span>
            </label>
          </Field>
          {preserve ? (
            <Field id="rollback-safety-name" label={t('snapshots.safetyName')} hint={t('snapshots.safetyNameHint')} error={error.of('rollback-safety-name')}>
              <input id="rollback-safety-name" type="text" maxLength={128} spellCheck={false} value={safetyName} onChange={(event) => setSafetyName(event.target.value)} />
            </Field>
          ) : (
            <>
              <div className="banner banner-warning" role="note">
                <span>{t('snapshots.safetyOffWarning')}</span>
              </div>
              <Field id="rollback-confirm" label={t('snapshots.typeToConfirm', { word: container })} asTyped>
                <input id="rollback-confirm" type="text" autoComplete="off" spellCheck={false} value={typed} onChange={(event) => setTyped(event.target.value)} />
              </Field>
            </>
          )}
          <FormError text={error.form} />
        </>
      )}
    </Modal>
  );
}

function WarningList({ warnings }) {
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
 * Restore some or all of a snapshot's objects: everything, a list of keys, or a prefix; into the container or into
 * another (created when missing); overwriting keys that exist or skipping them. `initialKeys` preselects keys (the
 * snapshot page's selection). With `isDeleted` the container is gone, so a target must be named.
 */
export function RestoreSnapshotModal({ snapshot, container, isDeleted = false, initialKeys = null, onClose, onDone }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();

  const [scope, setScope] = useState('all');
  const [keysText, setKeysText] = useState('');
  const [prefix, setPrefix] = useState('');
  const [target, setTarget] = useState('');
  const [overwrite, setOverwrite] = useState(true);
  const [busy, setBusy] = useState(false);
  const error = useFormError();
  const [result, setResult] = useState(null);

  useOpeningReset(snapshot, () => setResult(null));
  useEffect(() => {
    if (!snapshot) return;
    setScope(initialKeys?.length ? 'keys' : 'all');
    setKeysText(initialKeys?.length ? initialKeys.join('\n') : '');
    setPrefix('');
    setTarget('');
    setOverwrite(true);
    error.clear();
    setResult(null);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [snapshot, initialKeys]);

  if (!snapshot) return null;
  const intoSource = !isDeleted && (!target.trim() || target.trim() === container);

  const submit = async () => {
    const request = { targetContainer: target.trim() || undefined, overwrite };
    if (scope === 'keys') {
      const keys = parseKeyList(keysText);
      if (!keys.length) {
        error.fail('restore-keys', t('snapshots.keysRequired'));
        return;
      }
      if (keys.length > MAX_RESTORE_KEYS) {
        error.fail('restore-keys', t('snapshots.keysTooMany', { max: MAX_RESTORE_KEYS }));
        return;
      }
      request.keys = keys;
    } else if (scope === 'prefix') {
      if (!prefix) {
        error.fail('restore-prefix', t('snapshots.prefixRequired'));
        return;
      }
      request.prefix = prefix;
    } else {
      // "Everything" must be said outright: the server refuses a restore that names nothing.
      request.all = true;
    }
    if (isDeleted && !target.trim()) {
      error.fail('snapshot-restore-target', t('snapshots.targetRequired'));
      return;
    }
    setBusy(true);
    error.clear();
    try {
      const outcome = await client.restoreSnapshot(container, snapshot.Id, request);
      setResult(outcome);
      const into = outcome?.TargetContainer || container;
      const failed = outcome?.Succeeded === false || outcome?.Failed > 0;
      notify(
        failed ? t('snapshots.restoredPartly', { count: outcome.Failed ?? 0, container: into }) : t('snapshots.restored', { count: outcome?.KeysRestored ?? 0, container: into }),
        failed ? 'warning' : 'success',
      );
      onDone?.(outcome);
    } catch (caught) {
      error.failForm(snapshotErrorText(t, caught));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={Boolean(snapshot)}
      onClose={onClose}
      title={t('snapshots.restoreTitle', { name: snapshot.Name })}
      subtitle={t('snapshots.restoreHint')}
      size="medium"
      isBusy={busy}
      footer={
        result ? (
          <button type="button" className="button-primary" onClick={onClose}>
            {t('common.close')}
          </button>
        ) : (
          <>
            <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
              {t('common.cancel')}
            </button>
            <KeepFocusButton className={intoSource && overwrite ? 'button-danger' : 'button-primary'} onClick={() => void submit()} disabled={busy}>
              {busy ? t('backups.restoring') : t('backups.restore')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {result ? (
        <>
          <ResultHeading>{t('backups.resultTitle')}</ResultHeading>
          {result.Failed > 0 ? (
            <div className="banner banner-warning" role="alert">
              <span>{t('snapshots.restoredPartly', { count: result.Failed, container: result.TargetContainer || container })}</span>
            </div>
          ) : null}
          <dl className="detail-grid">
            <dt>{t('backups.target')}</dt>
            <dd>
              <Link to={containerTabPath(result.TargetContainer || container)} onClick={onClose}>
                {result.TargetContainer || container}
              </Link>
            </dd>
            <dt>{t('snapshots.keysRestored')}</dt>
            <dd>{formatters.number(result.KeysRestored)}</dd>
            <dt>{t('backups.bytesRestored')}</dt>
            <dd>{formatters.bytes(result.BytesRestored)}</dd>
            <dt>{t('snapshots.notFound')}</dt>
            <dd>{formatters.number(result.NotFound)}</dd>
            {/* With overwrite on, a key is left alone only because it already has the snapshot's value. */}
            <dt>{overwrite ? t('snapshots.keysUnchanged') : t('snapshots.skipped')}</dt>
            <dd>{formatters.number(result.Skipped)}</dd>
            <dt>{t('backups.expiredSkipped')}</dt>
            <dd>{formatters.number(result.ExpiredSkipped)}</dd>
            <dt>{t('backups.failedObjects')}</dt>
            <dd className={result.Failed > 0 ? 'text-danger' : ''}>{formatters.number(result.Failed)}</dd>
            <dt>{t('requests.duration')}</dt>
            <dd>{formatters.duration(result.DurationMs)}</dd>
          </dl>
          <WarningList warnings={result.Warnings} />
        </>
      ) : (
        <>
          <fieldset className="form-field plain-fieldset">
            <legend>{t('snapshots.restoreWhat')}</legend>
            <div className="segmented is-radio">
              {['all', 'keys', 'prefix'].map((value) => (
                <label key={value} className={scope === value ? 'is-active' : undefined}>
                  <input type="radio" name="restore-scope" value={value} checked={scope === value} onChange={() => setScope(value)} />
                  {t(`snapshots.restoreScope.${value}`)}
                </label>
              ))}
            </div>
          </fieldset>
          {scope === 'keys' ? (
            <Field id="restore-keys" label={t('snapshots.keys')} hint={t('snapshots.keysHint', { max: MAX_RESTORE_KEYS })} error={error.of('restore-keys')}>
              <textarea id="restore-keys" className="mono" rows={5} spellCheck={false} value={keysText} onChange={(event) => setKeysText(event.target.value)} />
            </Field>
          ) : null}
          {scope === 'prefix' ? (
            <Field id="restore-prefix" label={t('snapshots.prefix')} hint={t('snapshots.prefixHint')} error={error.of('restore-prefix')}>
              <input id="restore-prefix" type="text" className="mono" spellCheck={false} value={prefix} onChange={(event) => setPrefix(event.target.value)} />
            </Field>
          ) : null}
          <Field
            id="snapshot-restore-target"
            label={t('backups.target')}
            hint={t(isDeleted ? 'snapshots.targetHintDeleted' : 'snapshots.targetHint', { container })}
            error={error.of('snapshot-restore-target')}
          >
            <ContainerNameInput id="snapshot-restore-target" value={target} onChange={setTarget} aria-required={isDeleted || undefined} />
          </Field>
          <Field id="restore-overwrite-input" label={t('snapshots.overwrite')} hint={overwrite ? t('snapshots.overwriteOnHint') : t('snapshots.overwriteOffHint')}>
            <label className="checkbox-row" htmlFor="restore-overwrite-input">
              <input
                id="restore-overwrite-input"
                type="checkbox"
                aria-label={t('snapshots.overwriteLabel')}
                checked={overwrite}
                onChange={(event) => setOverwrite(event.target.checked)}
              />
              <span>{t('snapshots.overwriteLabel')}</span>
            </label>
          </Field>
          {intoSource && overwrite ? (
            <div className="banner banner-warning" role="note">
              <span>{t('snapshots.restoreIntoSourceWarning', { container })}</span>
            </div>
          ) : null}
          <FormError text={error.form} />
        </>
      )}
    </Modal>
  );
}

/**
 * Clone into a new container: from `snapshot`, or from the live `container` when no snapshot is given. With "wait"
 * the dialog waits for the copy; otherwise it follows `GET /containers/{new}/clone` until the copy is Ready or Failed.
 * Either way a failed copy ends in the same view, which offers to delete what it left behind.
 */
export function CloneModal({ open, container, snapshot = null, onClose, onDone }) {
  const { t } = useTranslation();
  const { client, notify, mayDelete } = useApp();
  const formatters = useFormatters();

  const [name, setName] = useState('');
  const [keepSnapshot, setKeepSnapshot] = useState(false);
  const [wait, setWait] = useState(false);
  const [busy, setBusy] = useState(false);
  const error = useFormError();
  const [tracking, setTracking] = useState(null);
  const [liveBytes, setLiveBytes] = useState(null);
  const [deleteOpen, setDeleteOpen] = useState(false);
  const timer = useRef(null);
  // Counts the openings: an answer for an earlier one is told in a toast and leaves the form alone.
  const opening = useRef(0);

  useOpeningReset(open, () => setTracking(null));
  useEffect(() => {
    if (!open) return;
    // A copy followed from an earlier opening stops being followed here; until then it is followed in the background.
    window.clearInterval(timer.current);
    opening.current += 1;
    setName('');
    setKeepSnapshot(false);
    setWait(false);
    setBusy(false);
    error.clear();
    setTracking(null);
    setDeleteOpen(false);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open]);

  useEffect(() => () => window.clearInterval(timer.current), []);

  const isLive = !snapshot;
  useEffect(() => {
    if (!open || !isLive || !client) return undefined;
    let isCurrent = true;
    setLiveBytes(null);
    client
      .readContainer(container)
      .then((record) => {
        if (isCurrent) setLiveBytes(record?.TotalBytes ?? null);
      })
      .catch(() => {});
    return () => {
      isCurrent = false;
    };
  }, [open, isLive, client, container]);

  const size = snapshot ? snapshot.TotalBytes : liveBytes;

  const finished = (clone) => {
    notify(
      clone.State === 'Ready' ? t('snapshots.cloneReady', { name: clone.ContainerName }) : t('snapshots.cloneFailed', { name: clone.ContainerName, error: clone.Error ?? '' }),
      clone.State === 'Ready' ? (clone.FailedObjects > 0 ? 'warning' : 'success') : 'danger',
    );
    onDone?.(clone);
  };

  const follow = (clone) => {
    setTracking(clone);
    window.clearInterval(timer.current);
    timer.current = window.setInterval(async () => {
      try {
        const current = await client.readClone(clone.ContainerName);
        setTracking(current);
        if (current.State !== 'Copying') {
          window.clearInterval(timer.current);
          finished(current);
        }
      } catch (caught) {
        window.clearInterval(timer.current);
        error.failForm(snapshotErrorText(t, caught));
      }
    }, CLONE_POLL_MS);
  };

  const submit = async (event) => {
    event.preventDefault();
    if (busy) return;
    const trimmed = name.trim();
    if (!CONTAINER_NAME_PATTERN.test(trimmed)) {
      error.fail('clone-name', trimmed ? t('containers.nameHelp') : t('snapshots.cloneNameRequired'));
      return;
    }
    const current = opening.current;
    const isShown = () => opening.current === current;
    setBusy(true);
    error.clear();
    try {
      const clone = snapshot
        ? await client.cloneSnapshot(container, snapshot.Id, { name: trimmed, wait })
        : await client.cloneContainer(container, { name: trimmed, keepSnapshot, wait });
      if (clone?.State === 'Copying') {
        if (isShown()) follow(clone);
      } else {
        if (isShown()) setTracking(clone);
        finished(clone);
      }
    } catch (caught) {
      if (caught.errorType === 'CloneFailed') {
        // The copy was waited for and failed. The container exists, with part of the copy in it.
        const clone = caught.context?.Clone ?? { ContainerName: trimmed, State: 'Failed', TotalObjects: 0, CopiedObjects: 0, CopiedBytes: 0, FailedObjects: 0, Error: caught.message };
        if (isShown()) setTracking(clone);
        finished(clone);
      } else if (isShown()) {
        error.failForm(snapshotErrorText(t, caught));
      }
    } finally {
      if (isShown()) setBusy(false);
    }
  };

  const deletePartial = async () => {
    try {
      await client.deleteContainer(tracking.ContainerName, true);
      notify(t('snapshots.partialDeleted', { name: tracking.ContainerName }), 'success');
      setDeleteOpen(false);
      onDone?.(tracking);
      onClose();
    } catch (caught) {
      notify(snapshotErrorText(t, caught), 'danger');
    }
  };

  const copying = tracking?.State === 'Copying';
  const failed = tracking?.State === 'Failed';
  // Waiting for the copy can take long, and the copy goes on without the dialog; its end is told in a toast.
  const isWaiting = busy && wait;

  return (
    <>
      <Modal
        open={open}
        onClose={onClose}
        title={snapshot ? t('snapshots.cloneSnapshotTitle', { name: snapshot.Name }) : t('snapshots.cloneLiveTitle', { container })}
        subtitle={snapshot ? t('snapshots.cloneSnapshotHint') : t('snapshots.cloneLiveHint')}
        size="medium"
        isBusy={busy && !wait}
        footer={
          tracking ? (
            <>
              {failed && (mayDelete ? mayDelete('Container') : true) ? (
                <button type="button" className="button-danger" onClick={() => setDeleteOpen(true)}>
                  {t('snapshots.deletePartial')}
                </button>
              ) : null}
              {copying ? null : (
                <Link className="button-secondary" to={containerTabPath(tracking.ContainerName)} onClick={onClose}>
                  {t('snapshots.openContainer')}
                </Link>
              )}
              <button type="button" className="button-primary" onClick={onClose}>
                {copying ? t('backups.runInBackground') : t('common.close')}
              </button>
            </>
          ) : (
            <>
              <button type="button" className="button-secondary" onClick={onClose} disabled={busy && !wait}>
                {isWaiting ? t('backups.runInBackground') : t('common.cancel')}
              </button>
              <KeepFocusButton type="submit" form="clone-form" className="button-primary" disabled={busy}>
                {busy ? t('snapshots.cloning') : t('snapshots.clone')}
              </KeepFocusButton>
            </>
          )
        }
      >
        {tracking ? (
          <>
            <ResultHeading>{copying ? t('snapshots.cloning') : failed ? t('snapshots.cloneFailedTitle') : t('snapshots.cloneFinished')}</ResultHeading>
            <CloneProgress clone={tracking} />
            {copying ? <p className="field-hint">{t('snapshots.copyingHint')}</p> : null}
            {failed ? <p className="field-hint">{t('snapshots.cloneFailedHint', { name: tracking.ContainerName })}</p> : null}
          </>
        ) : (
          <form id="clone-form" noValidate onSubmit={(event) => void submit(event)}>
            <Field id="clone-name" label={t('snapshots.cloneName')} hint={t('snapshots.cloneNameHint')} error={error.of('clone-name')}>
              <input id="clone-name" type="text" maxLength={63} spellCheck={false} autoComplete="off" value={name} onChange={(event) => setName(event.target.value)} />
            </Field>
            {Number.isFinite(size) ? <p className="field-hint">{t('snapshots.cloneSize', { size: formatters.bytes(size) })}</p> : null}
            {!snapshot ? (
              <Field id="clone-keep-input" label={t('snapshots.keepSnapshot')} hint={t('snapshots.keepSnapshotHint')}>
                <label className="checkbox-row" htmlFor="clone-keep-input">
                  <input
                    id="clone-keep-input"
                    type="checkbox"
                    aria-label={t('snapshots.keepSnapshotLabel')}
                    checked={keepSnapshot}
                    onChange={(event) => setKeepSnapshot(event.target.checked)}
                  />
                  <span>{t('snapshots.keepSnapshotLabel')}</span>
                </label>
              </Field>
            ) : null}
            <Field id="clone-wait-input" label={t('backups.mode')} hint={t('snapshots.waitHint')}>
              <label className="checkbox-row" htmlFor="clone-wait-input">
                <input
                  id="clone-wait-input"
                  type="checkbox"
                  aria-label={t('snapshots.waitLabel')}
                  checked={wait}
                  disabled={busy}
                  onChange={(event) => setWait(event.target.checked)}
                />
                <span>{t('snapshots.waitLabel')}</span>
              </label>
            </Field>
          </form>
        )}
        <FormError text={error.form} />
      </Modal>
      <ConfirmModal
        open={open && deleteOpen}
        danger
        title={t('snapshots.deletePartial')}
        message={tracking ? t('snapshots.deletePartialConfirm', { name: tracking.ContainerName }) : ''}
        confirmLabel={t('common.delete')}
        onConfirm={deletePartial}
        onCancel={() => setDeleteOpen(false)}
      />
    </>
  );
}

/** What the next run of a schedule with these rules would delete. `rules` is null while the form is not valid. */
function NextRunPreview({ container, name, rules }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const formatters = useFormatters();
  const [state, setState] = useState(null);

  useEffect(() => {
    if (!client || !rules) {
      setState(null);
      return undefined;
    }
    let isCurrent = true;
    setState({ loading: true });
    const timer = window.setTimeout(async () => {
      let next;
      try {
        next = { preview: await client.previewSnapshotSchedule(container, name, rules) };
      } catch (caught) {
        next = { error: snapshotErrorText(t, caught) };
      }
      if (isCurrent) setState(next);
    }, PREVIEW_DELAY_MS);
    return () => {
      isCurrent = false;
      window.clearTimeout(timer);
    };
  }, [client, container, name, rules, t]);

  if (!state) return null;
  const { preview, error, loading } = state;
  const deleted = preview?.Deleted ?? 0;
  return (
    <div className="policy-summary">
      <p>
        <strong>{t('snapshots.nextRunTitle')}</strong>
      </p>
      <p role="status" className={deleted > 0 ? undefined : 'muted'}>
        {loading ? t('snapshots.nextRunLoading') : null}
        {error ? t('snapshots.nextRunFailed', { message: error }) : null}
        {preview && deleted > 0 ? t('snapshots.nextRunDeletes', { kept: preview.Kept ?? 0, deleted, bytes: formatters.bytes(preview.FreedBytes ?? 0) }) : null}
        {preview && deleted === 0 ? t('snapshots.nextRunKeeps', { kept: preview.Kept ?? 0 }) : null}
      </p>
      {preview?.Snapshots?.length ? (
        <details>
          <summary>{t('snapshots.nextRunList')}</summary>
          <ul className="snapshot-changes-list">
            {preview.Snapshots.map((snapshot) => (
              <li key={snapshot.Id ?? snapshot.Name}>
                {snapshot.Name} <span className="muted">{snapshot.AsOfUtc ? formatters.dateTime(snapshot.AsOfUtc) : null}</span>
              </li>
            ))}
          </ul>
        </details>
      ) : null}
    </div>
  );
}

const emptyScheduleDraft = () => ({ name: '', cron: '@daily', KeepLast: '', KeepHourly: '', KeepDaily: '7', KeepWeekly: '', enabled: true });

/**
 * Create a schedule, or edit `schedule` (its name is fixed: a PUT to another name would make a second one). Creating
 * refuses a name that `schedules` holds or that the server knows, because it would replace that schedule and its keep
 * rules, and offers to edit that one (`onEditExisting(name)`).
 */
export function ScheduleModal({ open, container, schedule = null, schedules = [], onClose, onSaved, onEditExisting }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const [draft, setDraft] = useState(emptyScheduleDraft);
  const [busy, setBusy] = useState(false);
  const error = useFormError();
  const [taken, setTaken] = useState(null);
  const wasOpen = useRef(false);

  useEffect(() => {
    if (!open) {
      wasOpen.current = false;
      return;
    }
    error.clear();
    setTaken(null);
    if (schedule) {
      const text = (value) => (value === null || value === undefined ? '' : String(value));
      setDraft({
        name: schedule.Name,
        cron: schedule.Cron,
        KeepLast: text(schedule.KeepLast),
        KeepHourly: text(schedule.KeepHourly),
        KeepDaily: text(schedule.KeepDaily),
        KeepWeekly: text(schedule.KeepWeekly),
        enabled: schedule.Enabled !== false,
      });
      // From "Edit <name>" in the add form, whose button is gone now.
      if (wasOpen.current) document.getElementById('schedule-cron')?.focus();
    } else {
      setDraft(emptyScheduleDraft());
    }
    wasOpen.current = true;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, schedule]);

  const set = (field, value) => setDraft((previous) => ({ ...previous, [field]: value }));

  const name = draft.name.trim();
  const isTaken = !schedule && schedules.some((entry) => entry.Name === name);
  const badKeep = KEEP_RULES.find(([field]) => !validKeep(draft[field]))?.[0] ?? null;
  const isValid = !validateScheduleName(name) && looksLikeCron(draft.cron) && !badKeep;

  const rules = useMemo(
    () =>
      open && isValid && !isTaken
        ? { cron: draft.cron.trim(), keepLast: draft.KeepLast, keepHourly: draft.KeepHourly, keepDaily: draft.KeepDaily, keepWeekly: draft.KeepWeekly, enabled: draft.enabled }
        : null,
    [open, isValid, isTaken, draft],
  );

  const refuseName = () => {
    setTaken(name);
    error.fail('schedule-name', t('snapshots.scheduleTaken', { name }));
  };

  const submit = async (event) => {
    event.preventDefault();
    if (busy) return;
    setTaken(null);
    const nameError = validateScheduleName(name);
    if (nameError) {
      error.fail('schedule-name', t(nameError));
      return;
    }
    if (isTaken) {
      refuseName();
      return;
    }
    if (!looksLikeCron(draft.cron)) {
      error.fail('schedule-cron', t('snapshots.cronInvalid'));
      return;
    }
    if (badKeep) {
      error.fail(`schedule-${badKeep}`, t('snapshots.keepInvalid', KEEP_LIMITS));
      return;
    }
    setBusy(true);
    error.clear();
    try {
      const saved = await client.putSnapshotSchedule(container, name, { ...rules, createOnly: !schedule });
      notify(t('snapshots.scheduleSaved', { name: saved?.Name ?? name }), 'success');
      await onSaved?.(saved);
      onClose();
    } catch (caught) {
      // Someone else has added it since the list was loaded.
      if (!schedule && caught.errorType === 'Conflict') refuseName();
      else error.failForm(snapshotErrorText(t, caught));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={open}
      onClose={onClose}
      title={schedule ? t('snapshots.editScheduleTitle', { name: schedule.Name }) : t('snapshots.addScheduleTitle')}
      subtitle={t('snapshots.scheduleHint', { container })}
      size="medium"
      isBusy={busy}
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton type="submit" form="schedule-form" className="button-primary" disabled={busy}>
            {busy ? t('snapshots.saving') : t('common.save')}
          </KeepFocusButton>
        </>
      }
    >
      <form id="schedule-form" noValidate onSubmit={(event) => void submit(event)}>
        <Field id="schedule-name" label={t('common.name')} hint={schedule ? t('snapshots.scheduleNameFixed') : t('snapshots.scheduleNameHint')} error={error.of('schedule-name')}>
          <input id="schedule-name" type="text" maxLength={64} spellCheck={false} value={draft.name} disabled={Boolean(schedule)} onChange={(event) => set('name', event.target.value)} />
        </Field>
        {taken && onEditExisting ? (
          <p>
            <button type="button" className="button-secondary" onClick={() => void onEditExisting(taken)}>
              {t('snapshots.editExisting', { name: taken })}
            </button>
          </p>
        ) : null}
        <Field id="schedule-cron" label={t('snapshots.cron')} hint={t('snapshots.cronHint')} error={error.of('schedule-cron')}>
          <input id="schedule-cron" type="text" className="mono" list="schedule-cron-presets" spellCheck={false} value={draft.cron} onChange={(event) => set('cron', event.target.value)} />
          <datalist id="schedule-cron-presets">
            {CRON_PRESETS.map((preset) => (
              <option key={preset} value={preset} />
            ))}
            <option value="0 */6 * * *" />
            <option value="30 2 * * 1-5" />
          </datalist>
        </Field>
        <fieldset className="form-field plain-fieldset">
          <legend>{t('snapshots.keepRules')}</legend>
          <p className="field-hint">{t('snapshots.keepRulesHint')}</p>
          <div className="form-columns">
            {KEEP_RULES.map(([field]) => (
              <Field key={field} id={`schedule-${field}`} label={t(`snapshots.keepField.${field}`)} error={error.of(`schedule-${field}`)}>
                <input
                  id={`schedule-${field}`}
                  type="number"
                  min={KEEP_LIMITS.min}
                  max={KEEP_LIMITS.max}
                  step="1"
                  value={draft[field]}
                  onChange={(event) => set(field, event.target.value)}
                />
              </Field>
            ))}
          </div>
        </fieldset>
        <NextRunPreview container={container} name={name} rules={rules} />
        <Field id="schedule-enabled-input" label={t('snapshots.enabled')} hint={t('snapshots.enabledHint')}>
          <label className="checkbox-row" htmlFor="schedule-enabled-input">
            <input
              id="schedule-enabled-input"
              type="checkbox"
              aria-label={t('snapshots.enabledLabel')}
              checked={draft.enabled}
              onChange={(event) => set('enabled', event.target.checked)}
            />
            <span>{t('snapshots.enabledLabel')}</span>
          </label>
        </Field>
        <FormError text={error.form} />
      </form>
    </Modal>
  );
}
