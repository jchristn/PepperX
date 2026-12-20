/**
 * Object versioning (S3_VERSIONING_PLAN.md, V14 and V15): a container's versioning state and retention, and the
 * versions of its objects.
 *
 * A container is `Unversioned`, `Enabled`, or `Suspended`; once enabled it can be suspended but never returned to
 * unversioned, so Enable asks first. Every version is addressed by its version ID (the literal `null` for a version
 * written while versioning was off or suspended). Reading a delete marker by its version ID answers 405, so markers
 * offer no download. A structured value (a hash, a list, and the other Redis types) keeps every version as strings
 * do (D10); its versions read as the JSON envelope a read of the current value returns, so they offer View, which
 * shows that envelope, and download it. Deleting a version or a marker by its ID is permanent; deleting the latest marker brings the
 * object back ("Undelete").
 *
 * The same file serves the Warden dashboard, whose data plane context supplies `mayDo(resourceType, operation)`:
 * reading versions needs `Object:Read`, restoring one `Object:Update`, deleting one (or undeleting)
 * `ObjectVersion:Delete`, and changing versioning or retention `Container:Update`. A PepperX node has no
 * permissions, so without `mayDo` everything is offered.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import {
  ENVELOPE_CONTENT_TYPE,
  RETENTION_LIMITS,
  isDeleteMarkerError,
  versionIdOf,
} from '@utils/api.js';
import { formatKeyRef, isBinaryKey, isEmptyKey, keyId, objectKeyOf, resolveKey } from '@utils/keys.js';
import ActionMenu from './ActionMenu.jsx';
import { Badge } from './Badges.jsx';
import ConfirmModal from './ConfirmModal.jsx';
import { CopyableId } from './CopyButton.jsx';
import DataTable from './DataTable.jsx';
import { Field } from './FilterBar.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import KeyLabel from './KeyLabel.jsx';
import Modal from './Modal.jsx';

/** Versions read per page in the version listing and in one object's history. */
export const VERSION_PAGE_SIZE = 100;

/** What the versioning permissions allow, from the data plane's `mayDo` (Warden) or everything (a PepperX node). */
export function useVersionPermissions() {
  const { mayDo } = useApp();
  const allowed = (resourceType, operation) => (typeof mayDo === 'function' ? mayDo(resourceType, operation) : true);
  return {
    read: allowed('Object', 'Read'),
    restore: allowed('Object', 'Update'),
    purge: allowed('ObjectVersion', 'Delete'),
    configure: allowed('Container', 'Update'),
  };
}

/** The badge tone of a versioning state. */
export function versioningTone(state) {
  if (state === 'Enabled') return 'success';
  if (state === 'Suspended') return 'warning';
  return 'neutral';
}

/** A container's versioning state as a badge. */
export function VersioningBadge({ state }) {
  const { t } = useTranslation();
  const shown = state || 'Unversioned';
  return <Badge tone={versioningTone(shown)}>{t(`versioning.state.${shown}`, { defaultValue: shown })}</Badge>;
}

/** Turn stored retention into editable form state (null becomes an empty string). */
export function retentionToDraft(retention) {
  const text = (value) => (value === undefined || value === null ? '' : String(value));
  return {
    days: text(retention?.NoncurrentVersionExpirationDays),
    newer: text(retention?.NewerNoncurrentVersions),
    cleanup: Boolean(retention?.ExpiredObjectDeleteMarkerCleanup),
  };
}

/** Turn form state into the retention request body (an empty field clears the value). */
export function retentionToRequest(draft) {
  const number = (value) => (String(value ?? '').trim() === '' ? null : Number(value));
  return {
    NoncurrentVersionExpirationDays: number(draft.days),
    NewerNoncurrentVersions: number(draft.newer),
    ExpiredObjectDeleteMarkerCleanup: Boolean(draft.cleanup),
  };
}

/** Validate a retention draft: each number is empty or a whole number in its range. Returns `{ days, newer }` errors. */
export function validateRetentionDraft(draft, t) {
  const check = (value, { min, max }) => {
    const trimmed = String(value ?? '').trim();
    if (trimmed === '') return null;
    const parsed = Number(trimmed);
    return Number.isInteger(parsed) && parsed >= min && parsed <= max ? null : t('versioning.retentionRange', { min, max });
  };
  const errors = {
    days: check(draft.days, RETENTION_LIMITS.noncurrentDays),
    newer: check(draft.newer, RETENTION_LIMITS.newerNoncurrentVersions),
  };
  return errors.days || errors.newer ? errors : null;
}

/** Whether a listing row is a version of a structured value (an older node's rows carry no `ValueType`: strings). */
export function isStructuredVersion(version) {
  return Boolean(version && !version.IsDeleteMarker && version.ValueType && version.ValueType !== 'String');
}

/**
 * Read one version of a structured value: the JSON envelope the server returns for it, exactly as for the current
 * value (`application/vnd.pepperx.value+json`). Resolves to `{ envelope, text }`, the text pretty-printed; a body of
 * another content type (a string version) resolves to its text as sent.
 */
export async function readVersionEnvelope(client, container, objectKey, versionId) {
  const response = await client.readObject(container, objectKey, { versionId });
  const contentType = (response.headers?.get('Content-Type') || '').toLowerCase();
  const body = await response.text();
  if (!contentType.startsWith(ENVELOPE_CONTENT_TYPE)) return { envelope: null, text: body };
  const envelope = JSON.parse(body);
  return { envelope, text: JSON.stringify(envelope, null, 2) };
}

/**
 * Download one version: through the client's own credentialed download when it has one (Warden, where a plain link
 * carries no token), otherwise by opening the node's URL. A delete marker cannot be read (405), so that failure
 * names it.
 */
export function downloadVersion({ client, container, objectKey, versionId, notify, t }) {
  if (typeof client.downloadObject === 'function') {
    return client
      .downloadObject(container, objectKey, undefined, { versionId })
      .catch((caught) => notify(isDeleteMarkerError(caught) ? t('versioning.markerNotReadable') : caught.message, 'danger'));
  }
  window.open(client.objectUrl(container, objectKey, versionId), '_blank', 'noopener');
  return Promise.resolve();
}

/**
 * The versioning section of a container's detail: the state with Enable and Suspend, the noncurrent counters, and
 * the retention settings. Changes are applied at once (each is its own request), not with the detail's Save.
 */
export function ContainerVersioningSection({ container, editable = false, onChanged = null }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const formatters = useFormatters();
  const permissions = useVersionPermissions();

  const [state, setState] = useState(container?.VersioningState ?? 'Unversioned');
  const [retention, setRetention] = useState(() => retentionToDraft(container));
  const [draft, setDraft] = useState(() => retentionToDraft(container));
  const [errors, setErrors] = useState(null);
  const [confirm, setConfirm] = useState(null);
  const [saving, setSaving] = useState(false);

  useEffect(() => {
    setState(container?.VersioningState ?? 'Unversioned');
    setRetention(retentionToDraft(container));
    setDraft(retentionToDraft(container));
    setErrors(null);
    setConfirm(null);
  }, [container]);

  if (!container || container.VersioningState === undefined) return null;

  const changeState = async () => {
    const next = confirm;
    try {
      const answer = await client.setVersioning(container.Name, next);
      setState(answer?.State ?? next);
      setConfirm(null);
      notify(t(next === 'Enabled' ? 'versioning.enabledToast' : 'versioning.suspendedToast', { name: container.Name }), 'success');
      await onChanged?.();
    } catch (caught) {
      setConfirm(null);
      notify(caught.message, 'danger');
    }
  };

  const saveRetention = async () => {
    const invalid = validateRetentionDraft(draft, t);
    if (invalid) {
      setErrors(invalid);
      return;
    }
    setSaving(true);
    try {
      const stored = await client.setRetention(container.Name, retentionToRequest(draft));
      const next = retentionToDraft(stored ?? retentionToRequest(draft));
      setRetention(next);
      setDraft(next);
      notify(t('versioning.retentionSaved'), 'success');
      await onChanged?.();
    } catch (caught) {
      if (caught.status === 400) setErrors({ days: caught.message, newer: null });
      else notify(caught.message, 'danger');
    } finally {
      setSaving(false);
    }
  };

  const days = retention.days === '' ? t('versioning.notSet') : t('versioning.daysValue', { count: Number(retention.days) });
  const newer = retention.newer === '' ? t('versioning.notSet') : formatters.number(Number(retention.newer));

  return (
    <>
      <h3 className="detail-heading">{t('versioning.section')}</h3>
      <dl className="detail-grid">
        <dt>{t('versioning.stateLabel')}</dt>
        <dd>
          <VersioningBadge state={state} />
        </dd>
        <dt>{t('versioning.noncurrentVersions')}</dt>
        <dd>{formatters.number(container.NoncurrentVersionCount ?? 0)}</dd>
        <dt>{t('versioning.noncurrentBytes')}</dt>
        <dd>{formatters.bytes(container.NoncurrentBytes ?? 0)}</dd>
        <dt>{t('versioning.deleteMarkers')}</dt>
        <dd>{formatters.number(container.DeleteMarkerCount ?? 0)}</dd>
      </dl>
      <p className="field-hint">{t(`versioning.stateHint.${state}`, { defaultValue: '' })}</p>
      {permissions.configure ? (
        <div className="row">
          {state !== 'Enabled' ? (
            <button type="button" className="button-secondary" onClick={() => setConfirm('Enabled')}>
              {t('versioning.enable')}
            </button>
          ) : null}
          {state === 'Enabled' ? (
            <button type="button" className="button-secondary" onClick={() => setConfirm('Suspended')}>
              {t('versioning.suspend')}
            </button>
          ) : null}
        </div>
      ) : null}

      <h3 className="detail-heading">{t('versioning.retention')}</h3>
      <p className="muted">{t('versioning.retentionHint')}</p>
      {editable && permissions.configure ? (
        <>
          <Field
            id="retention-days"
            label={t('versioning.retentionDays')}
            hint={t('versioning.retentionDaysHint')}
            error={errors?.days}
          >
            <input
              id="retention-days"
              type="number"
              min={RETENTION_LIMITS.noncurrentDays.min}
              max={RETENTION_LIMITS.noncurrentDays.max}
              step="1"
              value={draft.days}
              placeholder={t('versioning.notSet')}
              onChange={(event) => {
                setDraft({ ...draft, days: event.target.value });
                setErrors(null);
              }}
            />
          </Field>
          <Field
            id="retention-newer"
            label={t('versioning.retentionNewer')}
            hint={t('versioning.retentionNewerHint')}
            error={errors?.newer}
          >
            <input
              id="retention-newer"
              type="number"
              min={RETENTION_LIMITS.newerNoncurrentVersions.min}
              max={RETENTION_LIMITS.newerNoncurrentVersions.max}
              step="1"
              value={draft.newer}
              placeholder={t('versioning.notSet')}
              onChange={(event) => {
                setDraft({ ...draft, newer: event.target.value });
                setErrors(null);
              }}
            />
          </Field>
          <Field id="retention-cleanup-input" label={t('versioning.retentionCleanup')} hint={t('versioning.retentionCleanupHint')}>
            <label className="checkbox-row" htmlFor="retention-cleanup-input">
              <input
                id="retention-cleanup-input"
                type="checkbox"
                checked={draft.cleanup}
                onChange={(event) => setDraft({ ...draft, cleanup: event.target.checked })}
              />
              <span>{draft.cleanup ? t('common.yes') : t('common.no')}</span>
            </label>
          </Field>
          <div className="row">
            <KeepFocusButton className="button-secondary" onClick={() => void saveRetention()} disabled={saving}>
              {saving ? t('common.loading') : t('versioning.saveRetention')}
            </KeepFocusButton>
          </div>
        </>
      ) : (
        <dl className="detail-grid">
          <dt>{t('versioning.retentionDays')}</dt>
          <dd>{days}</dd>
          <dt>{t('versioning.retentionNewer')}</dt>
          <dd>{newer}</dd>
          <dt>{t('versioning.retentionCleanup')}</dt>
          <dd>{retention.cleanup ? t('common.yes') : t('common.no')}</dd>
        </dl>
      )}

      <ConfirmModal
        open={Boolean(confirm)}
        danger={confirm === 'Enabled'}
        title={confirm === 'Enabled' ? t('versioning.enableTitle') : t('versioning.suspendTitle')}
        message={
          confirm === 'Enabled'
            ? t('versioning.enableConfirm', { name: container.Name })
            : t('versioning.suspendConfirm', { name: container.Name })
        }
        detail={confirm === 'Enabled' ? t('versioning.enableDetail') : t('versioning.suspendDetail')}
        confirmLabel={confirm === 'Enabled' ? t('versioning.enable') : t('versioning.suspend')}
        onConfirm={changeState}
        onCancel={() => setConfirm(null)}
      />
    </>
  );
}

/**
 * The actions on a version row and the dialogs they open: view (a structured version's envelope), download, restore
 * as current, undelete (the latest version is a delete marker), and delete permanently. `onDone` runs after any change.
 */
function useVersionActions({ container, onDone, onOpenHistory = null }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();
  const permissions = useVersionPermissions();
  const [purgeTarget, setPurgeTarget] = useState(null);
  const [viewTarget, setViewTarget] = useState(null);

  const restore = async (version) => {
    try {
      const answer = await client.restoreVersion(container, objectKeyOf(version), versionIdOf(version));
      notify(t('versioning.restored', { key: formatKeyRef(objectKeyOf(version)).text, version: answer?.VersionId ?? '' }), 'success');
      await onDone?.();
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const undelete = async (version) => {
    try {
      await client.deleteObject(container, objectKeyOf(version), { versionId: versionIdOf(version) });
      notify(t('versioning.undeleted', { key: formatKeyRef(objectKeyOf(version)).text }), 'success');
      await onDone?.();
    } catch (caught) {
      notify(caught.message, 'danger');
    }
  };

  const view = async (version) => {
    const versionId = versionIdOf(version);
    setViewTarget({ version, loading: true, text: '', error: null });
    try {
      const read = await readVersionEnvelope(client, container, objectKeyOf(version), versionId);
      setViewTarget({ version, loading: false, text: read.text, error: null });
    } catch (caught) {
      const message = isDeleteMarkerError(caught) ? t('versioning.markerNotReadable') : caught.message;
      setViewTarget({ version, loading: false, text: '', error: message });
    }
  };

  const purge = async () => {
    const version = purgeTarget;
    try {
      await client.deleteObject(container, objectKeyOf(version), { versionId: versionIdOf(version) });
      setPurgeTarget(null);
      notify(t('versioning.purged'), 'success');
      await onDone?.();
    } catch (caught) {
      setPurgeTarget(null);
      notify(caught.message, 'danger');
    }
  };

  const itemsFor = (version) => {
    const marker = Boolean(version.IsDeleteMarker);
    return [
      {
        key: 'history',
        label: t('versioning.versions'),
        hidden: !onOpenHistory,
        onClick: () => onOpenHistory?.(objectKeyOf(version)),
      },
      {
        key: 'view',
        label: t('versioning.view'),
        hidden: !isStructuredVersion(version) || !permissions.read,
        onClick: () => void view(version),
      },
      {
        key: 'download',
        label: isStructuredVersion(version) ? t('viewer.downloadEnvelope') : t('objects.downloadPayload'),
        hidden: marker || !permissions.read,
        onClick: () =>
          void downloadVersion({ client, container, objectKey: objectKeyOf(version), versionId: versionIdOf(version), notify, t }),
      },
      {
        key: 'restore',
        label: t('versioning.restore'),
        hidden: marker || version.IsLatest || !permissions.restore,
        onClick: () => void restore(version),
      },
      {
        key: 'undelete',
        label: t('versioning.undelete'),
        hidden: !(marker && version.IsLatest) || !permissions.purge,
        onClick: () => void undelete(version),
      },
      {
        key: 'purge',
        label: t('versioning.purge'),
        variant: 'danger',
        hidden: !permissions.purge,
        onClick: () => setPurgeTarget(version),
      },
    ];
  };

  const dialogs = (
    <>
    <Modal
      open={Boolean(viewTarget)}
      onClose={() => setViewTarget(null)}
      title={viewTarget ? t('versioning.viewTitle', { version: versionIdOf(viewTarget.version) }) : ''}
      subtitle={viewTarget ? <KeyLabel item={objectKeyOf(viewTarget.version)} /> : null}
      size="large"
      footer={
        <>
          {viewTarget && permissions.read ? (
            <button
              type="button"
              className="button-secondary"
              onClick={() =>
                void downloadVersion({
                  client,
                  container,
                  objectKey: objectKeyOf(viewTarget.version),
                  versionId: versionIdOf(viewTarget.version),
                  notify,
                  t,
                })
              }
            >
              {t('viewer.downloadEnvelope')}
            </button>
          ) : null}
          <button type="button" className="button-primary" onClick={() => setViewTarget(null)}>
            {t('common.close')}
          </button>
        </>
      }
    >
      {viewTarget ? (
        <>
          <p className="muted">
            {t('versioning.viewHint', { type: viewTarget.version.ValueType ?? '' })}
          </p>
          {viewTarget.loading ? <p className="muted">{t('common.loading')}</p> : null}
          {viewTarget.error ? (
            <p className="field-error" role="alert">
              {viewTarget.error}
            </p>
          ) : null}
          {!viewTarget.loading && !viewTarget.error ? (
            <pre className="value-pre" data-testid="version-envelope">
              {viewTarget.text}
            </pre>
          ) : null}
        </>
      ) : null}
    </Modal>
    <ConfirmModal
      open={Boolean(purgeTarget)}
      danger
      title={t('versioning.purgeTitle')}
      message={
        purgeTarget
          ? t(purgeTarget.IsDeleteMarker ? 'versioning.purgeMarkerConfirm' : 'versioning.purgeConfirm', {
              key: formatKeyRef(objectKeyOf(purgeTarget)).text,
              version: versionIdOf(purgeTarget),
            })
          : ''
      }
      detail={t('versioning.purgeDetail')}
      confirmLabel={t('versioning.purge')}
      onConfirm={purge}
      onCancel={() => setPurgeTarget(null)}
    />
    </>
  );

  return { itemsFor, dialogs };
}

/** The columns every version table shares; `withKey` adds the object key first. */
function useVersionColumns({ withKey, itemsFor }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  return [
    ...(withKey ? [{ key: 'Key', label: t('objects.key'), render: (item) => <KeyLabel item={item} className="mono" /> }] : []),
    {
      key: 'VersionId',
      label: t('versioning.versionId'),
      render: (item) => <CopyableId value={versionIdOf(item)} truncate={12} />,
    },
    {
      key: 'Flags',
      label: t('common.status'),
      render: (item) => (
        <span className="chip-list">
          {item.IsLatest ? <Badge tone="success">{t('versioning.latest')}</Badge> : <Badge tone="neutral">{t('versioning.noncurrent')}</Badge>}
          {item.IsDeleteMarker ? <Badge tone="warning">{t('versioning.deleteMarker')}</Badge> : null}
        </span>
      ),
    },
    {
      key: 'SizeBytes',
      label: t('objects.size'),
      align: 'right',
      render: (item) => (item.IsDeleteMarker ? <span className="muted">-</span> : formatters.bytes(item.SizeBytes ?? 0)),
    },
    {
      key: 'Etag',
      label: t('versioning.etag'),
      render: (item) =>
        item.Etag ? (
          <code className="mono" title={item.Etag}>
            {item.Etag.length > 12 ? `${item.Etag.slice(0, 12)}...` : item.Etag}
          </code>
        ) : (
          <span className="muted">-</span>
        ),
    },
    {
      key: 'CreatedUtc',
      label: t('objects.created'),
      render: (item) => <span title={formatters.dateTime(item.CreatedUtc)}>{formatters.relative(item.CreatedUtc)}</span>,
    },
    {
      key: 'actions',
      label: '',
      style: { width: '48px' },
      render: (item) => <ActionMenu items={itemsFor(item)} />,
    },
  ];
}

/** Paging controls for a listing that pages by markers (no total): Previous goes back through the markers seen. */
function MarkerPager({ loading, canPrevious, canNext, onPrevious, onNext, onRefresh }) {
  const { t } = useTranslation();
  return (
    <div className="table-pagination">
      <span className="table-pagination-summary">
        <button type="button" className="button-secondary" onClick={onRefresh} disabled={loading}>
          {t('common.refresh')}
        </button>
      </span>
      <div className="table-pagination-controls">
        <button type="button" className="button-secondary" disabled={loading || !canPrevious} onClick={onPrevious}>
          {t('query.previous')}
        </button>
        <button type="button" className="button-secondary" disabled={loading || !canNext} onClick={onNext}>
          {t('query.next')}
        </button>
      </div>
    </div>
  );
}

/**
 * Every version and delete marker in a container (the Objects page's "Show versions"), paged by key and version
 * markers. A key whose latest version is a delete marker is listed here (it is missing from the object listing) with
 * an Undelete action.
 */
export function VersionListing({ container, prefix = '', onOpenHistory = null, onChanged = null }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const [markers, setMarkers] = useState([null]);
  const [page, setPage] = useState(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);

  const current = markers[markers.length - 1];

  const load = useCallback(async () => {
    if (!client || !container) return;
    setLoading(true);
    setError(null);
    try {
      setPage(
        await client.listVersions(container, {
          prefix: prefix || undefined,
          keyMarker: current?.keyMarker ?? undefined,
          versionIdMarker: current?.versionIdMarker ?? undefined,
          maxResults: VERSION_PAGE_SIZE,
        }),
      );
    } catch (caught) {
      setError(caught);
    } finally {
      setLoading(false);
    }
  }, [client, container, prefix, current]);

  useEffect(() => {
    setMarkers([null]);
  }, [container, prefix]);

  useEffect(() => {
    void load();
  }, [load]);

  const { itemsFor, dialogs } = useVersionActions({
    container,
    onOpenHistory,
    onDone: async () => {
      await load();
      await onChanged?.();
    },
  });
  const columns = useVersionColumns({ withKey: true, itemsFor });

  return (
    <div className="table-frame">
      <MarkerPager
        loading={loading}
        canPrevious={markers.length > 1}
        canNext={Boolean(page?.isTruncated && page?.nextKeyMarker !== null)}
        onPrevious={() => setMarkers((previous) => previous.slice(0, -1))}
        onNext={() =>
          setMarkers((previous) => [...previous, { keyMarker: page.nextKeyMarker, versionIdMarker: page.nextVersionIdMarker }])
        }
        onRefresh={() => void load()}
      />
      {error ? <p className="field-error card-padded" role="alert">{error.message}</p> : null}
      <DataTable
        columns={columns}
        items={page?.items ?? []}
        loading={loading && !page}
        emptyMessage={t('versioning.emptyListing')}
        rowId={(item) => `${keyId(objectKeyOf(item))}|${versionIdOf(item)}`}
        attached
      />
      {dialogs}
    </div>
  );
}

/** Why one object's history cannot be opened from a row, or null when it can. */
export function versionHistoryGate(objectKey, t) {
  if (isEmptyKey(objectKey)) return { disabled: true, title: t('keys.emptyActionHint') };
  if (isBinaryKey(objectKey)) return { disabled: true, title: t('versioning.binaryKeyHint') };
  return {};
}

/**
 * One object's versions, newest first, in a dialog: what the Objects page's "Versions" action opens. The listing is
 * filtered by the key as a prefix and keeps only that key's rows; "Load more" follows the markers while the key goes on.
 */
export function ObjectVersionsModal({ container, objectKey, onClose, onChanged = null }) {
  const { t } = useTranslation();
  const { client } = useApp();
  const [versions, setVersions] = useState([]);
  const [next, setNext] = useState(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState(null);

  const open = objectKey !== null && objectKey !== undefined;
  const wanted = keyId(objectKey);
  const text = resolveKey(objectKey)?.text ?? '';

  const fetchPage = useCallback(
    async (marker) => {
      const page = await client.listVersions(container, {
        prefix: text,
        keyMarker: marker?.keyMarker ?? undefined,
        versionIdMarker: marker?.versionIdMarker ?? undefined,
        maxResults: VERSION_PAGE_SIZE,
      });
      const mine = page.items.filter((item) => keyId(objectKeyOf(item)) === wanted);
      // The key is the first one its own prefix lists (keys sort in byte order), so once a page reaches another key
      // this one has no more versions.
      const passed = page.items.some((item) => keyId(objectKeyOf(item)) !== wanted);
      const more = page.isTruncated && !passed;
      return { mine, next: more ? { keyMarker: page.nextKeyMarker, versionIdMarker: page.nextVersionIdMarker } : null };
    },
    [client, container, text, wanted],
  );

  const load = useCallback(async () => {
    if (!open) return;
    setLoading(true);
    setError(null);
    try {
      const first = await fetchPage(null);
      setVersions(first.mine);
      setNext(first.next);
    } catch (caught) {
      setError(caught);
    } finally {
      setLoading(false);
    }
  }, [open, fetchPage]);

  useEffect(() => {
    setVersions([]);
    setNext(null);
    void load();
  }, [load]);

  const loadMore = async () => {
    setLoading(true);
    try {
      const page = await fetchPage(next);
      setVersions((previous) => [...previous, ...page.mine]);
      setNext(page.next);
    } catch (caught) {
      setError(caught);
    } finally {
      setLoading(false);
    }
  };

  const { itemsFor, dialogs } = useVersionActions({
    container,
    onDone: async () => {
      await load();
      await onChanged?.();
    },
  });
  const columns = useVersionColumns({ withKey: false, itemsFor });

  if (!open) return null;

  return (
    <>
      <Modal
        open={open}
        onClose={onClose}
        title={t('versioning.historyTitle')}
        subtitle={<KeyLabel value={text} />}
        size="xlarge"
        footer={
          <>
            {next ? (
              <button type="button" className="button-secondary" onClick={() => void loadMore()} disabled={loading}>
                {t('versioning.loadMore')}
              </button>
            ) : null}
            <button type="button" className="button-secondary" onClick={() => void load()} disabled={loading}>
              {t('common.refresh')}
            </button>
            <button type="button" className="button-primary" onClick={onClose}>
              {t('common.close')}
            </button>
          </>
        }
      >
        <p className="muted">{t('versioning.historyHint')}</p>
        {error ? <p className="field-error" role="alert">{error.message}</p> : null}
        <DataTable
          columns={columns}
          items={versions}
          loading={loading && versions.length === 0}
          emptyMessage={t('versioning.emptyHistory')}
          rowId={(item) => versionIdOf(item)}
        />
      </Modal>
      {dialogs}
    </>
  );
}
