/**
 * The snapshot dialogs (SNAPSHOTS_AND_CLONES_PLAN.md SN12), shared by a container's Snapshots tab, a snapshot's page,
 * the node-wide Snapshots page, and the Lineage tab: take a snapshot, roll back, restore, clone (from a snapshot or
 * from the live container, waiting or following the copy), and create or edit a schedule. Each follows the backup
 * dialogs: a form, then the result in the same dialog.
 */

import React, { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import Modal from '../Modal.jsx';
import EmptyState from '../EmptyState.jsx';
import KeepFocusButton from '../KeepFocusButton.jsx';
import { Badge } from '../Badges.jsx';
import { Field } from '../FilterBar.jsx';
import { CapacityIcon } from '../Icons.jsx';
import { MISSING_VALUE } from '../../i18n/formatters.js';
import {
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
  snapshotExpiryFields,
  snapshotPath,
  snapshotTone,
  validKeep,
  validateSnapshotName,
} from '@utils/snapshots.js';

/** How often a clone's copy is re-read. */
export const CLONE_POLL_MS = 1000;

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
    />
  );
}

/** A clone's copy: state, a progress bar, and the counts. */
export function CloneProgress({ clone }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!clone) return null;
  const ratio = cloneProgress(clone);
  return (
    <div className="clone-progress">
      <p>
        <Link to={containerTabPath(clone.ContainerName)}>
          <strong>{clone.ContainerName}</strong>
        </Link>{' '}
        <Badge tone={cloneTone(clone.State)}>{t(`snapshots.cloneState.${clone.State}`, { defaultValue: clone.State })}</Badge>
      </p>
      <div className="backup-progress">
        <div className="usage-bar" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(ratio * 100)} aria-label={t('snapshots.cloneProgress')}>
          <span style={{ width: `${ratio * 100}%` }} />
        </div>
        <span className="muted">
          {formatters.percent(ratio)} · {t('snapshots.copied', { copied: formatters.number(clone.CopiedObjects), total: formatters.number(clone.TotalObjects) })} ·{' '}
          {formatters.bytes(clone.CopiedBytes)}
        </span>
      </div>
      {clone.FailedObjects > 0 ? <p className="field-error">{t('snapshots.cloneFailedObjects', { count: clone.FailedObjects })}</p> : null}
      {clone.Error ? <p className="field-error">{clone.Error}</p> : null}
    </div>
  );
}

/**
 * Take a snapshot of `container`, or of one picked from `containers` when no container is given. Name and
 * description are optional; the expiry is never, a number of days, or a date and time.
 */
export function CreateSnapshotModal({ open, container = '', containers = [], onClose, onCreated }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();

  const [picked, setPicked] = useState('');
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [expiryMode, setExpiryMode] = useState('never');
  const [retentionDays, setRetentionDays] = useState('');
  const [expiresAt, setExpiresAt] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);

  useEffect(() => {
    if (!open) return;
    setPicked(container || '');
    setName('');
    setDescription('');
    setExpiryMode('never');
    setRetentionDays('');
    setExpiresAt('');
    setError(null);
  }, [open, container]);

  const target = container || picked;

  const submit = async () => {
    if (!target) {
      setError(t('snapshots.containerRequired'));
      return;
    }
    const nameError = validateSnapshotName(name, { optional: true });
    if (nameError) {
      setError(t(nameError));
      return;
    }
    const expiry = snapshotExpiryFields(expiryMode, { retentionDays, expiresAt });
    if (expiry.error) {
      setError(t(expiry.error, SNAPSHOT_RETENTION_LIMITS));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const snapshot = await client.createSnapshot(target, { name: name.trim(), description: description.trim(), ...expiry.fields });
      notify(t('snapshots.created', { name: snapshot?.Name ?? name, container: target }), 'success');
      await onCreated?.(snapshot);
      onClose();
    } catch (caught) {
      setError(caught.message);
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
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={busy}>
            {busy ? t('snapshots.creating') : t('snapshots.create')}
          </KeepFocusButton>
        </>
      }
    >
      {!container ? (
        <Field id="snapshot-container" label={t('search.container')}>
          <select id="snapshot-container" value={picked} onChange={(event) => setPicked(event.target.value)}>
            <option value="">{t('objects.selectContainerPlaceholder')}</option>
            {containers.map((entry) => (
              <option key={entry.Id ?? entry.Name} value={entry.Name}>
                {entry.Name}
              </option>
            ))}
          </select>
        </Field>
      ) : null}
      <Field id="snapshot-name" label={t('common.name')} hint={t('snapshots.nameHint')}>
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
        <Field id="snapshot-retention" label={t('snapshots.retentionDays')} hint={t('snapshots.retentionHint', SNAPSHOT_RETENTION_LIMITS)}>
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
        <Field id="snapshot-expires" label={t('expiry.expiresAt')} hint={t('expiry.expiresAtHint')}>
          <input id="snapshot-expires" type="datetime-local" value={expiresAt} onChange={(event) => setExpiresAt(event.target.value)} />
        </Field>
      ) : null}
      {error ? (
        <p className="field-error" role="alert">
          {error}
        </p>
      ) : null}
    </Modal>
  );
}

/**
 * Roll `container` back to `snapshot`. A safety snapshot is taken first unless the operator unchecks it; without one
 * the rollback cannot be undone, so the container's name must be typed.
 */
export function RollbackModal({ snapshot, container, onClose, onDone }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();

  const [preserve, setPreserve] = useState(true);
  const [safetyName, setSafetyName] = useState('');
  const [typed, setTyped] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const [result, setResult] = useState(null);

  useEffect(() => {
    if (!snapshot) return;
    setPreserve(true);
    setSafetyName('');
    setTyped('');
    setError(null);
    setResult(null);
  }, [snapshot]);

  if (!snapshot) return null;
  const confirmed = preserve || typed === container;

  const submit = async () => {
    const nameError = preserve ? validateSnapshotName(safetyName, { optional: true }) : null;
    if (nameError) {
      setError(t(nameError));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const outcome = await client.rollbackSnapshot(container, snapshot.Id, { preserveCurrent: preserve, safetySnapshotName: safetyName.trim() });
      setResult(outcome);
      notify(t('snapshots.rolledBack', { container, name: snapshot.Name }), outcome?.Succeeded === false || outcome?.Failed > 0 ? 'warning' : 'success');
      onDone?.(outcome);
    } catch (caught) {
      setError(caught.message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={Boolean(snapshot)}
      onClose={onClose}
      title={t('snapshots.rollbackTitle', { name: snapshot.Name })}
      subtitle={t('snapshots.rollbackSubtitle', { container })}
      size="medium"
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
            <KeepFocusButton className="button-danger" onClick={() => void submit()} disabled={busy || !confirmed}>
              {busy ? t('snapshots.rollingBack') : t('snapshots.rollback')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {result ? (
        <>
          <h3 className="detail-heading">{t('snapshots.rollbackResult')}</h3>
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
              name: snapshot.Name,
              asOf: snapshot.AsOfUtc ? formatters.dateTime(snapshot.AsOfUtc) : MISSING_VALUE,
            })}
          </p>
          <p className="field-hint">{t('snapshots.rollbackDetail')}</p>
          <Field id="rollback-preserve" label={t('snapshots.safetySnapshot')} hint={preserve ? t('snapshots.safetyOnHint') : null}>
            <label className="checkbox-row" htmlFor="rollback-preserve-input">
              <input id="rollback-preserve-input" type="checkbox" checked={preserve} onChange={(event) => setPreserve(event.target.checked)} />
              <span>{t('snapshots.safetyLabel')}</span>
            </label>
          </Field>
          {preserve ? (
            <Field id="rollback-safety-name" label={t('snapshots.safetyName')} hint={t('snapshots.safetyNameHint')}>
              <input id="rollback-safety-name" type="text" maxLength={128} spellCheck={false} value={safetyName} onChange={(event) => setSafetyName(event.target.value)} />
            </Field>
          ) : (
            <>
              <div className="banner banner-warning" role="note">
                <span>{t('snapshots.safetyOffWarning')}</span>
              </div>
              <Field id="rollback-confirm" label={t('snapshots.typeToConfirm', { word: container })}>
                <input id="rollback-confirm" type="text" autoComplete="off" spellCheck={false} value={typed} onChange={(event) => setTyped(event.target.value)} />
              </Field>
            </>
          )}
          {error ? (
            <p className="field-error" role="alert">
              {error}
            </p>
          ) : null}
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
 * snapshot page's selection).
 */
export function RestoreSnapshotModal({ snapshot, container, containers = [], initialKeys = null, onClose, onDone }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();

  const [scope, setScope] = useState('all');
  const [keysText, setKeysText] = useState('');
  const [prefix, setPrefix] = useState('');
  const [target, setTarget] = useState('');
  const [overwrite, setOverwrite] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const [result, setResult] = useState(null);

  useEffect(() => {
    if (!snapshot) return;
    setScope(initialKeys?.length ? 'keys' : 'all');
    setKeysText(initialKeys?.length ? initialKeys.join('\n') : '');
    setPrefix('');
    setTarget('');
    setOverwrite(true);
    setError(null);
    setResult(null);
  }, [snapshot, initialKeys]);

  if (!snapshot) return null;
  const intoSource = !target.trim() || target.trim() === container;

  const submit = async () => {
    const request = { targetContainer: target.trim() || undefined, overwrite };
    if (scope === 'keys') {
      const keys = parseKeyList(keysText);
      if (!keys.length) {
        setError(t('snapshots.keysRequired'));
        return;
      }
      if (keys.length > MAX_RESTORE_KEYS) {
        setError(t('snapshots.keysTooMany', { max: MAX_RESTORE_KEYS }));
        return;
      }
      request.keys = keys;
    } else if (scope === 'prefix') {
      if (!prefix) {
        setError(t('snapshots.prefixRequired'));
        return;
      }
      request.prefix = prefix;
    } else {
      // "Everything" must be said outright: the server refuses a restore that names nothing.
      request.all = true;
    }
    setBusy(true);
    setError(null);
    try {
      const outcome = await client.restoreSnapshot(container, snapshot.Id, request);
      setResult(outcome);
      notify(t('snapshots.restored', { count: outcome?.KeysRestored ?? 0, container: outcome?.TargetContainer || container }), outcome?.Succeeded === false || outcome?.Failed > 0 ? 'warning' : 'success');
      onDone?.(outcome);
    } catch (caught) {
      setError(caught.message);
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
          <h3 className="detail-heading">{t('backups.resultTitle')}</h3>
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
            <dt>{t('snapshots.skipped')}</dt>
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
            <Field id="restore-keys" label={t('snapshots.keys')} hint={t('snapshots.keysHint', { max: MAX_RESTORE_KEYS })}>
              <textarea id="restore-keys" className="mono" rows={5} spellCheck={false} value={keysText} onChange={(event) => setKeysText(event.target.value)} />
            </Field>
          ) : null}
          {scope === 'prefix' ? (
            <Field id="restore-prefix" label={t('snapshots.prefix')} hint={t('snapshots.prefixHint')}>
              <input id="restore-prefix" type="text" className="mono" spellCheck={false} value={prefix} onChange={(event) => setPrefix(event.target.value)} />
            </Field>
          ) : null}
          <Field id="snapshot-restore-target" label={t('backups.target')} hint={t('snapshots.targetHint', { container })}>
            <input
              id="snapshot-restore-target"
              type="text"
              list="snapshot-restore-target-options"
              spellCheck={false}
              value={target}
              onChange={(event) => setTarget(event.target.value)}
            />
            <datalist id="snapshot-restore-target-options">
              {containers.map((entry) => (
                <option key={entry.Id ?? entry.Name} value={entry.Name} />
              ))}
            </datalist>
          </Field>
          <Field id="restore-overwrite" label={t('snapshots.overwrite')} hint={overwrite ? t('snapshots.overwriteOnHint') : t('snapshots.overwriteOffHint')}>
            <label className="checkbox-row" htmlFor="restore-overwrite-input">
              <input id="restore-overwrite-input" type="checkbox" checked={overwrite} onChange={(event) => setOverwrite(event.target.checked)} />
              <span>{t('snapshots.overwriteLabel')}</span>
            </label>
          </Field>
          {intoSource && overwrite ? (
            <div className="banner banner-warning" role="note">
              <span>{t('snapshots.restoreIntoSourceWarning', { container })}</span>
            </div>
          ) : null}
          {error ? (
            <p className="field-error" role="alert">
              {error}
            </p>
          ) : null}
        </>
      )}
    </Modal>
  );
}

/**
 * Clone into a new container: from `snapshot`, or from the live `container` when no snapshot is given. With "wait"
 * the dialog waits for the copy; otherwise it follows `GET /containers/{new}/clone` until the copy is Ready or Failed.
 */
export function CloneModal({ open, container, snapshot = null, onClose, onDone }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();

  const [name, setName] = useState('');
  const [keepSnapshot, setKeepSnapshot] = useState(false);
  const [wait, setWait] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const [tracking, setTracking] = useState(null);
  const timer = useRef(null);

  useEffect(() => {
    if (!open) return;
    // A copy followed from an earlier opening stops being followed here; until then it is followed in the background.
    window.clearInterval(timer.current);
    setName('');
    setKeepSnapshot(false);
    setWait(false);
    setError(null);
    setTracking(null);
  }, [open]);

  useEffect(() => () => window.clearInterval(timer.current), []);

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
        setError(caught.message);
      }
    }, CLONE_POLL_MS);
  };

  const submit = async () => {
    const trimmed = name.trim();
    if (!trimmed) {
      setError(t('snapshots.cloneNameRequired'));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const clone = snapshot
        ? await client.cloneSnapshot(container, snapshot.Id, { name: trimmed, wait })
        : await client.cloneContainer(container, { name: trimmed, keepSnapshot, wait });
      if (clone?.State === 'Copying') {
        follow(clone);
      } else {
        setTracking(clone);
        finished(clone);
      }
    } catch (caught) {
      setError(caught.message);
    } finally {
      setBusy(false);
    }
  };

  const copying = tracking?.State === 'Copying';

  return (
    <Modal
      open={open}
      onClose={onClose}
      title={snapshot ? t('snapshots.cloneSnapshotTitle', { name: snapshot.Name }) : t('snapshots.cloneLiveTitle', { container })}
      subtitle={snapshot ? t('snapshots.cloneSnapshotHint') : t('snapshots.cloneLiveHint')}
      size="medium"
      footer={
        tracking ? (
          <button type="button" className="button-primary" onClick={onClose}>
            {copying ? t('backups.runInBackground') : t('common.close')}
          </button>
        ) : (
          <>
            <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
              {t('common.cancel')}
            </button>
            <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={busy}>
              {busy ? t('snapshots.cloning') : t('snapshots.clone')}
            </KeepFocusButton>
          </>
        )
      }
    >
      {tracking ? (
        <>
          <CloneProgress clone={tracking} />
          {copying ? <p className="field-hint">{t('snapshots.copyingHint')}</p> : null}
        </>
      ) : (
        <>
          <Field id="clone-name" label={t('snapshots.cloneName')} hint={t('snapshots.cloneNameHint')}>
            <input id="clone-name" type="text" spellCheck={false} value={name} onChange={(event) => setName(event.target.value)} />
          </Field>
          {!snapshot ? (
            <Field id="clone-keep" label={t('snapshots.keepSnapshot')} hint={t('snapshots.keepSnapshotHint')}>
              <label className="checkbox-row" htmlFor="clone-keep-input">
                <input id="clone-keep-input" type="checkbox" checked={keepSnapshot} onChange={(event) => setKeepSnapshot(event.target.checked)} />
                <span>{t('snapshots.keepSnapshotLabel')}</span>
              </label>
            </Field>
          ) : null}
          <Field id="clone-wait" label={t('backups.mode')} hint={t('snapshots.waitHint')}>
            <label className="checkbox-row" htmlFor="clone-wait-input">
              <input id="clone-wait-input" type="checkbox" checked={wait} onChange={(event) => setWait(event.target.checked)} />
              <span>{t('snapshots.waitLabel')}</span>
            </label>
          </Field>
        </>
      )}
      {error ? (
        <p className="field-error" role="alert">
          {error}
        </p>
      ) : null}
    </Modal>
  );
}

const emptyScheduleDraft = () => ({ name: '', cron: '@daily', KeepLast: '', KeepHourly: '', KeepDaily: '7', KeepWeekly: '', enabled: true });

/** Create a schedule, or edit `schedule` (its name is fixed: a PUT to another name would make a second one). */
export function ScheduleModal({ open, container, schedule = null, onClose, onSaved }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const [draft, setDraft] = useState(emptyScheduleDraft);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);

  useEffect(() => {
    if (!open) return;
    setError(null);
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
    } else {
      setDraft(emptyScheduleDraft());
    }
  }, [open, schedule]);

  const set = (field, value) => setDraft((previous) => ({ ...previous, [field]: value }));

  const submit = async () => {
    const nameError = validateSnapshotName(draft.name);
    if (nameError) {
      setError(t(nameError));
      return;
    }
    if (!looksLikeCron(draft.cron)) {
      setError(t('snapshots.cronInvalid'));
      return;
    }
    if (!KEEP_RULES.every(([field]) => validKeep(draft[field]))) {
      setError(t('snapshots.keepInvalid', KEEP_LIMITS));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const saved = await client.putSnapshotSchedule(container, draft.name.trim(), {
        cron: draft.cron.trim(),
        keepLast: draft.KeepLast,
        keepHourly: draft.KeepHourly,
        keepDaily: draft.KeepDaily,
        keepWeekly: draft.KeepWeekly,
        enabled: draft.enabled,
      });
      notify(t('snapshots.scheduleSaved', { name: saved?.Name ?? draft.name }), 'success');
      await onSaved?.(saved);
      onClose();
    } catch (caught) {
      setError(caught.message);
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
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={() => void submit()} disabled={busy}>
            {busy ? t('snapshots.saving') : t('common.save')}
          </KeepFocusButton>
        </>
      }
    >
      <Field id="schedule-name" label={t('common.name')} hint={schedule ? t('snapshots.scheduleNameFixed') : t('snapshots.scheduleNameHint')}>
        <input id="schedule-name" type="text" maxLength={128} spellCheck={false} value={draft.name} disabled={Boolean(schedule)} onChange={(event) => set('name', event.target.value)} />
      </Field>
      <Field id="schedule-cron" label={t('snapshots.cron')} hint={t('snapshots.cronHint')}>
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
          {KEEP_RULES.map(([field, labelKey]) => (
            <Field key={field} id={`schedule-${field}`} label={t(labelKey)}>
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
      <Field id="schedule-enabled" label={t('snapshots.enabled')} hint={t('snapshots.enabledHint')}>
        <label className="checkbox-row" htmlFor="schedule-enabled-input">
          <input id="schedule-enabled-input" type="checkbox" checked={draft.enabled} onChange={(event) => set('enabled', event.target.checked)} />
          <span>{t('snapshots.enabledLabel')}</span>
        </label>
      </Field>
      {error ? (
        <p className="field-error" role="alert">
          {error}
        </p>
      ) : null}
    </Modal>
  );
}
