/**
 * Object view and edit modals.
 *
 * Shared between the container's object list and cross-container search, which is why they live here
 * rather than beside one view; both take an explicit container name, so the same components serve a
 * scoped listing and a search result identically.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import useFormatters from '@hooks/useFormatters.js';
import Modal from './Modal.jsx';
import JsonViewer from './JsonViewer.jsx';
import { CopyableId } from './CopyButton.jsx';
import { ChipInput, Field, TagEditor, cleanTags } from './FilterBar.jsx';
import { DownloadIcon } from './Icons.jsx';
import { Badge } from './Badges.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import KeyLabel from './KeyLabel.jsx';
import { emptyKeyGate, formatKeyRef, keyId, objectKeyOf } from '@utils/keys.js';
import { expiryStatus } from '../i18n/formatters.js';
import { EXPIRY_CONDITIONS, buildExpiryRequest, toDateTimeLocal } from '@utils/expiry.js';

/**
 * An object's expiry, shown as the absolute time plus a relative hint, or "Never" when it has none.
 * `compact` drops the absolute time to a tooltip for dense table cells.
 */
export function ExpiryValue({ value, compact = false }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const status = expiryStatus(value);

  if (status === 'never') return <span className="muted">{t('expiry.never')}</span>;
  if (status === 'expired') {
    return (
      <Badge tone="warning" title={formatters.dateTime(value)}>
        {t('expiry.expired')}
      </Badge>
    );
  }
  if (compact) return <span title={formatters.dateTime(value)}>{formatters.relative(value)}</span>;
  return (
    <span>
      {formatters.dateTime(value)}{' '}
      <span className="muted">({t('expiry.relative', { relative: formatters.relative(value) })})</span>
    </span>
  );
}

/**
 * Set, change, or clear one object's expiry through PUT /object/expiry.
 *
 * The outcome goes through the app's toasts: Applied, not applied (a condition was not met), or the
 * server's error. `onChanged` runs after every attempt that reached the server, so the caller can
 * re-read the object; after a 404 the object is gone and the caller should close its view.
 */
export function ObjectExpiryEditor({ container, objectKey, currentExpiresUtc = null, onChanged = null }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();

  const [mode, setMode] = useState('ttl');
  const [ttlSeconds, setTtlSeconds] = useState('');
  const [expiresAt, setExpiresAt] = useState(() => toDateTimeLocal(currentExpiresUtc));
  const [condition, setCondition] = useState('Always');
  const [error, setError] = useState(null);
  const [busy, setBusy] = useState(false);
  // Expiry goes through an object route, which cannot address the empty key (D40).
  const gate = emptyKeyGate(objectKey, t);

  const apply = async (requestMode) => {
    const built = buildExpiryRequest({ mode: requestMode, ttlSeconds, expiresAt, condition });
    if (built.error) {
      setError(t(built.error));
      return;
    }

    setBusy(true);
    try {
      const result = await client.updateObjectExpiry(container, objectKey, built.body);
      if (!result?.Applied) notify(t('expiry.notApplied'), 'warning');
      else notify(t(requestMode === 'never' ? 'expiry.cleared' : 'expiry.updated'), 'success');
      await onChanged?.(result);
    } catch (caught) {
      if (caught.status === 404) {
        notify(t('expiry.gone'), 'danger');
        await onChanged?.(null);
      } else if (caught.status === 400) {
        setError(caught.message);
      } else {
        notify(caught.message, 'danger');
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="expiry-editor">
      <div className="settings-form">
        <Field id="expiry-mode" label={t('expiry.mode')}>
          <select
            id="expiry-mode"
            value={mode}
            onChange={(event) => {
              setMode(event.target.value);
              setError(null);
            }}
          >
            <option value="ttl">{t('expiry.modeTtl')}</option>
            <option value="at">{t('expiry.modeAt')}</option>
          </select>
        </Field>

        {mode === 'ttl' ? (
          <Field id="expiry-ttl" label={t('expiry.ttlSeconds')} hint={t('expiry.ttlHint')} error={error}>
            <input
              id="expiry-ttl"
              type="number"
              min="1"
              step="1"
              value={ttlSeconds}
              onChange={(event) => {
                setTtlSeconds(event.target.value);
                setError(null);
              }}
            />
          </Field>
        ) : (
          <Field id="expiry-at" label={t('expiry.expiresAt')} hint={t('expiry.expiresAtHint')} error={error}>
            <input
              id="expiry-at"
              type="datetime-local"
              value={expiresAt}
              onChange={(event) => {
                setExpiresAt(event.target.value);
                setError(null);
              }}
            />
          </Field>
        )}

        <Field id="expiry-condition" label={t('expiry.condition')} hint={t('expiry.conditionHint')}>
          <select id="expiry-condition" value={condition} onChange={(event) => setCondition(event.target.value)}>
            {EXPIRY_CONDITIONS.map((entry) => (
              <option key={entry} value={entry}>
                {t(`expiry.condition${entry}`)}
              </option>
            ))}
          </select>
        </Field>
      </div>

      <div className="row">
        <KeepFocusButton className="button-primary" onClick={() => void apply(mode)} disabled={busy || gate.disabled} title={gate.title}>
          {t('expiry.set')}
        </KeepFocusButton>
        <KeepFocusButton className="button-secondary" onClick={() => void apply('never')} disabled={busy || gate.disabled} title={gate.title}>
          {t('expiry.clear')}
        </KeepFocusButton>
      </div>
      {gate.disabled ? <p className="field-hint">{t('keys.emptyActionHint')}</p> : null}
    </div>
  );
}

/** Full metadata for one object, read-only, including its freeform JSON. */
export function ObjectDetailModal({ detail, container, onClose, onDelete = null, onExpiryChanged = null }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();

  if (!detail) return null;

  const objectKey = objectKeyOf(detail);
  const gate = emptyKeyGate(objectKey, t);
  // Warden: a client that downloads with its own credentials gets a button; a plain link would answer 401.
  const credentialedDownload = typeof client.downloadObject === 'function';

  return (
    <Modal
      open={Boolean(detail)}
      onClose={onClose}
      title={t('objects.detailTitle')}
      subtitle={formatKeyRef(objectKey).kind === 'text' ? <CopyableId value={detail.Key} /> : <KeyLabel item={objectKey} />}
      size="full"
      footer={
        <>
          {gate.disabled ? (
            <button type="button" className="button-secondary" {...gate}>
              <DownloadIcon size={16} />
              {t('objects.downloadPayload')}
            </button>
          ) : credentialedDownload ? (
            <button
              type="button"
              className="button-secondary"
              onClick={() => void client.downloadObject(container, objectKey).catch((caught) => notify(caught.message, 'danger'))}
            >
              <DownloadIcon size={16} />
              {t('objects.downloadPayload')}
            </button>
          ) : (
            <a className="button-secondary" href={client.objectUrl(container, objectKey)} target="_blank" rel="noreferrer">
              <DownloadIcon size={16} />
              {t('objects.downloadPayload')}
            </a>
          )}
          {onDelete ? (
            <button type="button" className="button-danger" onClick={() => onDelete(detail)} {...gate}>
              {t('common.delete')}
            </button>
          ) : null}
        </>
      }
    >
      <ObjectDetailBody detail={detail} container={container} onExpiryChanged={onExpiryChanged} />
    </Modal>
  );
}

/**
 * An object's file attributes (archive/FILE_PROTOCOLS_PLAN.md FP1.6, FP4.7, FP4.9), read-only: object ID, mode, owner, group,
 * times, link count, change counter, and Windows attributes; one that the server leaves out is not shown. Renders
 * nothing when the metadata carries no `FileAttributes` block (a structured value, a delete marker, or an older server).
 */
export function FileAttributesDetail({ attributes }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  if (!attributes) return null;

  const time = (value) => (value ? formatters.dateTime(value) : null);
  const windows = attributes.DosAttributes?.map((name) => t(`fileAttributes.windows.${name}`, { defaultValue: name })).join(', ');
  const optional = [
    ['accessed', time(attributes.AccessedUtc)],
    ['changed', time(attributes.ChangedUtc)],
    ['created', time(attributes.BirthUtc)],
    ['linkCount', attributes.LinkCount],
    ['changeCounter', attributes.ChangeCounter],
    ['windowsAttributes', windows],
  ].filter(([, value]) => value !== undefined && value !== null && value !== '');

  return (
    <>
      <h3 className="detail-heading">{t('fileAttributes.section')}</h3>
      <dl className="detail-grid" aria-label={t('fileAttributes.section')}>
        <dt>{t('fileAttributes.objectId')}</dt>
        <dd className="mono">{attributes.ObjectId}</dd>
        <dt>{t('fileAttributes.mode')}</dt>
        <dd className="mono">{attributes.Mode}</dd>
        <dt>{t('fileAttributes.owner')}</dt>
        <dd className="mono">{attributes.Uid}</dd>
        <dt>{t('fileAttributes.group')}</dt>
        <dd className="mono">{attributes.Gid}</dd>
        <dt>{t('fileAttributes.modified')}</dt>
        <dd>{time(attributes.ModifiedUtc)}</dd>
        {optional.map(([name, value]) => (
          <React.Fragment key={name}>
            <dt>{t(`fileAttributes.${name}`)}</dt>
            <dd>{value}</dd>
          </React.Fragment>
        ))}
      </dl>
    </>
  );
}

/**
 * The body of the object detail: identity, size, checksum, expiry (with its editor), file attributes, labels,
 * tags, and the metadata object. Shared by the detail modal and the value modal's Details tab.
 */
export function ObjectDetailBody({ detail, container, onExpiryChanged = null }) {
  const { t } = useTranslation();
  const formatters = useFormatters();

  return (
    <>
      <dl className="detail-grid">
        <dt>{t('objects.key')}</dt>
        <dd>
          <KeyLabel item={detail} />
        </dd>
        <dt>{t('search.container')}</dt>
        <dd>{detail.ContainerName || container}</dd>
        <dt>{t('objects.size')}</dt>
        <dd>{formatters.bytes(detail.SizeBytes)}</dd>
        <dt>{t('objects.contentType')}</dt>
        <dd>{detail.ContentType || '-'}</dd>
        <dt>{t('objects.extentId')}</dt>
        <dd>
          <CopyableId value={detail.ExtentId} />
        </dd>
        <dt>{t('objects.checksum')}</dt>
        <dd>
          <CopyableId value={detail.Sha256} truncate={24} />
        </dd>
        <dt>{t('objects.created')}</dt>
        <dd title={formatters.dateTime(detail.CreatedUtc)}>{formatters.dateTime(detail.CreatedUtc)}</dd>
        <dt>{t('expiry.label')}</dt>
        <dd>
          <ExpiryValue value={detail.ExpiresUtc} />
        </dd>
      </dl>

      <FileAttributesDetail attributes={detail.FileAttributes} />

      <h3 className="detail-heading">{t('expiry.section')}</h3>
      <ObjectExpiryEditor
        // Remount per object so the form never carries one object's draft over to another.
        key={`${detail.ContainerName || container}/${keyId(objectKeyOf(detail))}`}
        container={detail.ContainerName || container}
        objectKey={objectKeyOf(detail)}
        currentExpiresUtc={detail.ExpiresUtc}
        onChanged={onExpiryChanged}
      />

      <h3 className="detail-heading">{t('objects.labels')}</h3>
      {detail.Labels?.length ? (
        <div className="chip-list">
          {detail.Labels.map((label) => (
            <span className="chip is-static" key={label}>
              {label}
            </span>
          ))}
        </div>
      ) : (
        <p className="muted">{t('common.none')}</p>
      )}

      <h3 className="detail-heading">{t('containers.tags')}</h3>
      {Object.keys(detail.Tags ?? {}).length ? (
        <div className="chip-list">
          {Object.entries(detail.Tags).map(([key, value]) => (
            <span className="chip is-static" key={key}>
              {key}={value}
            </span>
          ))}
        </div>
      ) : (
        <p className="muted">{t('common.none')}</p>
      )}

      <h3 className="detail-heading">{t('objects.metadataObject')}</h3>
      <JsonViewer value={detail.Object} emptyMessage={t('objects.noMetadataObject')} maxHeight="320px" />
    </>
  );
}

/**
 * Metadata-only update, which the server implements as a rewrite of the same payload.
 *
 * This is the Edit counterpart of {@link ObjectDetailModal}: same object, same layout intent, with
 * the fields that can change (labels, tags, and the freeform object) made writable.
 */
export function EditMetadataModal({ target, container, onClose, onSaved }) {
  const { t } = useTranslation();
  const { client, notify } = useApp();

  const [labels, setLabels] = useState([]);
  const [tags, setTags] = useState({});
  const [metadataText, setMetadataText] = useState('');
  const [jsonError, setJsonError] = useState(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!target) return;
    setLabels(target.Labels ?? []);
    setTags({ ...(target.Tags ?? {}) });
    setMetadataText(target.Object ? JSON.stringify(target.Object, null, 2) : '');
    setJsonError(null);
  }, [target]);

  if (!target) return null;

  const submit = async () => {
    let metadataObject = null;
    if (metadataText.trim()) {
      try {
        metadataObject = JSON.parse(metadataText);
      } catch {
        setJsonError(t('objects.metadataObjectInvalid'));
        return;
      }
    }

    setBusy(true);
    try {
      await client.updateObjectMetadata(container, objectKeyOf(target), {
        Labels: labels,
        Tags: cleanTags(tags),
        Object: metadataObject,
        // A null Object means "leave it alone" to the server, so emptying the box needs an explicit
        // clear instead.
        ClearObject: metadataObject === null,
      });
      notify(t('common.save'), 'success');
      await onSaved();
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={Boolean(target)}
      onClose={onClose}
      title={t('objects.editMetadataTitle', { key: formatKeyRef(objectKeyOf(target)).text })}
      subtitle={t('objects.editMetadataHint')}
      size="large"
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('common.cancel')}
          </button>
          <KeepFocusButton className="button-primary" onClick={submit} disabled={busy}>
            {t('common.save')}
          </KeepFocusButton>
        </>
      }
    >
      <Field id="edit-labels" label={t('objects.labels')}>
        <ChipInput id="edit-labels" values={labels} onChange={setLabels} placeholder={t('objects.labelsPlaceholder')} />
      </Field>

      <Field id="edit-tags" label={t('containers.tags')}>
        <TagEditor
          tags={tags}
          onChange={setTags}
          keyLabel={t('containers.tagKey')}
          valueLabel={t('containers.tagValue')}
          addLabel={t('containers.addTag')}
        />
      </Field>

      <Field id="edit-object" label={t('objects.metadataObject')} error={jsonError}>
        <textarea
          id="edit-object"
          rows={8}
          value={metadataText}
          spellCheck={false}
          onChange={(event) => {
            setMetadataText(event.target.value);
            setJsonError(null);
          }}
        />
      </Field>
    </Modal>
  );
}
