/**
 * The per-object fields S3 clients set (S3_IMPROVEMENTS_PLAN.md S23.1, S23.2): shown in the object detail, and set
 * from the upload dialog.
 *
 * The detail names user metadata the way an S3 client sees it (`x-amz-meta-<name>`) with the REST header beside
 * it, decodes RFC 2047 values for reading without hiding the stored form, and shows the flexible checksum with its
 * S3 algorithm and type names and the part count of a multipart object. The checksum and part layout come only from
 * the upload itself, so they are read-only here; user metadata and content headers are set when an object is
 * written, as on Amazon S3, so the upload dialog is where they are edited.
 */

import React from 'react';
import { useTranslation } from 'react-i18next';

import useFormatters from '@hooks/useFormatters.js';
import { Badge } from './Badges.jsx';
import { CopyableId } from './CopyButton.jsx';
import DataTable from './DataTable.jsx';
import { Field } from './FilterBar.jsx';
import {
  CHECKSUM_ALGORITHM_NAMES,
  CHECKSUM_TYPE_NAMES,
  CONTENT_HEADER_FIELDS,
  checksumOf,
  contentHeadersOf,
  hasObjectAttributes,
  userMetadataOf,
} from '@utils/objectAttributes.js';

/** Read-only S3 fields of one object, for the object detail. */
export function ObjectAttributesDetail({ detail }) {
  const { t } = useTranslation();
  const formatters = useFormatters();

  const checksum = checksumOf(detail);
  const headers = contentHeadersOf(detail);
  const metadata = userMetadataOf(detail);

  return (
    <section className="object-attributes" aria-label={t('objectAttributes.section')}>
      <h3 className="detail-heading">{t('objectAttributes.section')}</h3>
      {!hasObjectAttributes(detail) ? <p className="muted">{t('objectAttributes.none')}</p> : null}

      <dl className="detail-grid">
        <dt>{t('objectAttributes.checksum')}</dt>
        <dd>
          {checksum ? (
            <span className="row object-attributes-checksum">
              <Badge tone="info">{checksum.algorithm}</Badge>
              <Badge tone="neutral" title={t('objectAttributes.checksumTypeHint')}>
                {checksum.type}
              </Badge>
              <CopyableId value={checksum.value} truncate={32} />
            </span>
          ) : (
            <span className="muted">{t('objectAttributes.noChecksum')}</span>
          )}
        </dd>
        <dt>{t('objectAttributes.parts')}</dt>
        <dd>
          {detail?.PartCount ? (
            t('objectAttributes.partCount', { count: detail.PartCount, formatted: formatters.number(detail.PartCount) })
          ) : (
            <span className="muted">{t('objectAttributes.singlePart')}</span>
          )}
        </dd>
        {headers.map((entry) => (
          <React.Fragment key={entry.field}>
            <dt>
              <code>{entry.header}</code>
            </dt>
            <dd className="mono break-all">{entry.value}</dd>
          </React.Fragment>
        ))}
      </dl>

      <h3 className="detail-heading">{t('objectAttributes.userMetadata')}</h3>
      {metadata.length ? (
        <DataTable
          columns={[
            { key: 's3Header', label: t('objectAttributes.s3Name'), render: (entry) => <span className="mono">{entry.s3Header}</span> },
            { key: 'restHeader', label: t('objectAttributes.restName'), render: (entry) => <span className="mono muted">{entry.restHeader}</span> },
            {
              key: 'value',
              label: t('objectAttributes.value'),
              cellClass: 'break-all',
              render: (entry) =>
                entry.decoded !== null ? (
                  <>
                    <span>{entry.decoded}</span>
                    <br />
                    <span className="mono muted" title={t('objectAttributes.encodedHint')}>
                      {entry.value}
                    </span>
                  </>
                ) : (
                  <span className="mono">{entry.value}</span>
                ),
            },
          ]}
          items={metadata}
          rowId={(entry) => entry.name}
        />
      ) : (
        <p className="muted">{t('common.none')}</p>
      )}
    </section>
  );
}

/**
 * An in-progress multipart upload's flexible checksum algorithm and type in S3's names (S23.3), or a dash for an
 * upload started without `x-amz-checksum-algorithm`.
 */
export function UploadChecksum({ upload }) {
  const { t } = useTranslation();
  const algorithm = CHECKSUM_ALGORITHM_NAMES[upload?.ChecksumAlgorithm];
  if (!algorithm) {
    return (
      <span className="muted" title={t('multipart.noChecksum')}>
        —
      </span>
    );
  }
  const type = CHECKSUM_TYPE_NAMES[upload.ChecksumType] ?? CHECKSUM_TYPE_NAMES.FullObject;
  return (
    <span className="row">
      <Badge tone="info">{algorithm}</Badge>
      <Badge tone="neutral">{type}</Badge>
    </span>
  );
}

/**
 * User metadata rows (`[{ name, value }]`), kept as an array so a duplicate name stays visible with its error rather
 * than silently replacing the other row.
 */
export function UserMetadataEditor({ rows, onChange, errors = {} }) {
  const { t } = useTranslation();

  const update = (index, field, value) => onChange(rows.map((row, position) => (position === index ? { ...row, [field]: value } : row)));

  return (
    <div className="tag-editor">
      {rows.map((row, index) => (
        // Index-keyed on purpose: the name is what is being edited.
        // eslint-disable-next-line react/no-array-index-key
        <div key={index}>
          <div className="tag-editor-row">
            <input
              type="text"
              value={row.name}
              spellCheck={false}
              aria-label={t('objectAttributes.metadataName')}
              placeholder={t('objectAttributes.metadataName')}
              aria-invalid={errors[index] ? 'true' : undefined}
              onChange={(event) => update(index, 'name', event.target.value)}
            />
            <input
              type="text"
              value={row.value}
              aria-label={t('objectAttributes.metadataValue')}
              placeholder={t('objectAttributes.metadataValue')}
              onChange={(event) => update(index, 'value', event.target.value)}
            />
            <button
              type="button"
              className="button-icon"
              onClick={() => onChange(rows.filter((_, position) => position !== index))}
              title={t('common.delete')}
              aria-label={t('common.delete')}
            >
              ×
            </button>
          </div>
          {errors[index] ? <p className="field-error">{t(errors[index].code, errors[index].params)}</p> : null}
        </div>
      ))}
      <button type="button" className="button-secondary" onClick={() => onChange([...rows, { name: '', value: '' }])}>
        {t('objectAttributes.addMetadata')}
      </button>
    </div>
  );
}

/**
 * The upload dialog's S3 fields: the content headers and user metadata. `values` holds the content headers by their
 * `writeObject` option name plus `metadata` (the rows); `errors` is what `buildContentHeaders` and
 * `buildUserMetadata` report.
 */
export function ObjectAttributesFields({ idPrefix, values, onChange, headerErrors = {}, metadataErrors = {}, bytes = 0, maxBytes }) {
  const { t } = useTranslation();
  const formatters = useFormatters();

  return (
    <>
      <p className="field-hint">{t('objectAttributes.uploadHint')}</p>
      {CONTENT_HEADER_FIELDS.map(({ option, header }) => (
        <Field
          key={option}
          id={`${idPrefix}-${option}`}
          label={header}
          hint={t(`objectAttributes.hints.${option}`)}
          error={headerErrors[option] ? t(headerErrors[option].code, headerErrors[option].params) : null}
        >
          <input
            id={`${idPrefix}-${option}`}
            type="text"
            value={values[option] ?? ''}
            spellCheck={false}
            placeholder={t(`objectAttributes.placeholders.${option}`)}
            onChange={(event) => onChange({ ...values, [option]: event.target.value })}
          />
        </Field>
      ))}
      <Field
        id={`${idPrefix}-metadata`}
        label={t('objectAttributes.userMetadata')}
        hint={t('objectAttributes.metadataHint', { bytes: formatters.number(bytes), max: formatters.number(maxBytes) })}
        error={metadataErrors.total ? t(metadataErrors.total.code, metadataErrors.total.params) : null}
      >
        <UserMetadataEditor rows={values.metadata ?? []} onChange={(metadata) => onChange({ ...values, metadata })} errors={metadataErrors} />
      </Field>
    </>
  );
}

export default ObjectAttributesDetail;
