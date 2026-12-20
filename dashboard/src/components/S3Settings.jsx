/**
 * Settings, S3 section (S3_IMPROVEMENTS_PLAN.md S23.4): the region, anonymous access, and CORS origins for reference,
 * and the editable S3 settings: base domains for virtual-hosted-style addressing, the default checksum, chunk
 * signature verification, the encryption-at-rest attestation, and the user metadata limit. Each says whether it
 * applies at once or at the next start; validation matches the server's, which checks again.
 */

import React, { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useApp } from '@context/AppContext.jsx';
import { useSettingsScope } from '@context/SettingsScope.jsx';
import { withSavedWhere } from '@utils/clusterSettings.js';
import { DEFAULT_CHECKSUM_CHOICES, MAX_USER_METADATA_BYTES_LIMIT, S3_FIELDS, parseBaseDomains, s3Update, toS3Draft, validateS3Draft } from '@utils/s3Settings.js';
import { Card } from './PageHeader.jsx';
import { Badge } from './Badges.jsx';
import KeepFocusButton from './KeepFocusButton.jsx';
import { ScopeOutcome, ScopedField, useLockProps, useSaveLabel } from './SettingsScope.jsx';

function LiveBadge({ live }) {
  const { t } = useTranslation();
  return <Badge tone={live ? 'success' : 'warning'}>{live ? t('settings.appliesLive') : t('settings.needsRestart')}</Badge>;
}

const LIVE = Object.fromEntries(S3_FIELDS.map((field) => [field.name, field.live]));

/** The names of the fields in the API. */
const SENT_AS = Object.fromEntries(S3_FIELDS.map((field) => [field.name, field.update]));

export default function S3Settings({ settings, onSaved }) {
  const { t } = useTranslation();
  const { notify } = useApp();
  const scope = useSettingsScope();
  const lockProps = useLockProps();

  const [edited, setDraft] = useState(() => toS3Draft(settings));
  const [errors, setErrors] = useState({});
  const [saving, setSaving] = useState(false);
  const [report, setReport] = useState(null);
  const saveLabel = useSaveLabel(saving);
  const draft = withSavedWhere((name) => scope.lockOf(SENT_AS[name]), edited, toS3Draft(settings));

  useEffect(() => {
    setDraft(toS3Draft(settings));
    setErrors({});
  }, [settings]);

  // A node without the S3 block (an older build) shows nothing rather than an empty form.
  if (!settings?.S3 || !draft) return null;
  const s3 = settings.S3;

  const set = (name, value) => {
    setDraft((previous) => ({ ...previous, [name]: value }));
    setErrors((previous) => ({ ...previous, [name]: undefined }));
  };

  const update = s3Update(settings, draft);
  const changed = Object.keys(update).length > 0;

  const save = async () => {
    const found = validateS3Draft(draft);
    setErrors(found);
    if (Object.keys(found).length > 0 || !changed) return;
    setSaving(true);
    try {
      const result = await scope.save('s3', update, { saved: t('settings.s3Saved') });
      setReport(result?.Cluster ? null : { live: result?.AppliedLive ?? [], restart: result?.RestartRequired ?? [] });
      onSaved?.(result);
    } catch (caught) {
      notify(caught.message, 'danger');
    } finally {
      setSaving(false);
    }
  };

  const errorText = (name) => (errors[name] ? t(errors[name].code, errors[name].params) : null);
  const label = (name) => (
    <>
      {t(`settings.s3Field.${name}`)} <LiveBadge live={LIVE[name]} />
    </>
  );
  const domains = parseBaseDomains(draft.BaseDomains);

  return (
    <Card
      title={t('settings.s3Section')}
      help={t('settings.s3SectionHint')}
      actions={
        <KeepFocusButton className="button-primary" onClick={() => void save()} disabled={saving || !changed || !scope.isReady}>
          {saveLabel}
        </KeepFocusButton>
      }
    >
      <dl className="detail-grid card-padded">
        <dt>{t('settings.s3Region')}</dt>
        <dd className="mono">{s3.Region || '—'}</dd>
        <dt>{t('settings.s3Anonymous')}</dt>
        <dd>
          <Badge tone={s3.AllowAnonymous ? 'warning' : 'success'}>{s3.AllowAnonymous ? t('settings.s3AnonymousOn') : t('settings.s3AnonymousOff')}</Badge>
        </dd>
        <dt>{t('settings.s3CorsOrigins')}</dt>
        <dd className="mono break-all">{s3.CorsOrigins?.length ? s3.CorsOrigins.join(', ') : <span className="muted">{t('common.none')}</span>}</dd>
      </dl>

      <div className="settings-form">
        <ScopedField name={SENT_AS.BaseDomains} id="s3-BaseDomains" label={label('BaseDomains')} hint={t('settings.s3Hint.BaseDomains')} error={errorText('BaseDomains')}>
          <textarea
            id="s3-BaseDomains"
            rows={3}
            spellCheck={false}
            placeholder="s3.example.com"
            value={draft.BaseDomains}
            onChange={(event) => set('BaseDomains', event.target.value)}
            {...lockProps(SENT_AS.BaseDomains)}
          />
        </ScopedField>
        {domains.length && !errors.BaseDomains ? (
          <p className="field-hint">{t('settings.s3VirtualHostExample', { host: `my-bucket.${domains[0]}` })}</p>
        ) : null}

        <ScopedField name={SENT_AS.DefaultChecksumAlgorithm} id="s3-DefaultChecksumAlgorithm" label={label('DefaultChecksumAlgorithm')} hint={t('settings.s3Hint.DefaultChecksumAlgorithm')} error={errorText('DefaultChecksumAlgorithm')}>
          <select id="s3-DefaultChecksumAlgorithm" value={draft.DefaultChecksumAlgorithm} onChange={(event) => set('DefaultChecksumAlgorithm', event.target.value)} {...lockProps(SENT_AS.DefaultChecksumAlgorithm)}>
            {DEFAULT_CHECKSUM_CHOICES.map((choice) => (
              <option key={choice} value={choice}>
                {t(`settings.s3Checksum.${choice}`)}
              </option>
            ))}
          </select>
        </ScopedField>

        <ScopedField name={SENT_AS.VerifyChunkSignatures} id="s3-VerifyChunkSignatures" label={label('VerifyChunkSignatures')} hint={t('settings.s3Hint.VerifyChunkSignatures')}>
          <label className="checkbox-row" htmlFor="s3-VerifyChunkSignatures-input">
            <input
              id="s3-VerifyChunkSignatures-input"
              type="checkbox"
              checked={draft.VerifyChunkSignatures}
              onChange={(event) => set('VerifyChunkSignatures', event.target.checked)}
              {...lockProps(SENT_AS.VerifyChunkSignatures)}
            />
            <span>{t('common.yes')}</span>
          </label>
        </ScopedField>
        {s3.AllowAnonymous ? <p className="field-hint">{t('settings.s3ChunkAnonymous')}</p> : null}

        <ScopedField name={SENT_AS.AttestEncryptionAtRest} id="s3-AttestEncryptionAtRest" label={label('AttestEncryptionAtRest')} hint={t('settings.s3Hint.AttestEncryptionAtRest')}>
          <label className="checkbox-row" htmlFor="s3-AttestEncryptionAtRest-input">
            <input
              id="s3-AttestEncryptionAtRest-input"
              type="checkbox"
              checked={draft.AttestEncryptionAtRest}
              onChange={(event) => set('AttestEncryptionAtRest', event.target.checked)}
              {...lockProps(SENT_AS.AttestEncryptionAtRest)}
            />
            <span>{t('common.yes')}</span>
          </label>
        </ScopedField>
        {draft.AttestEncryptionAtRest && !s3.AttestEncryptionAtRest ? (
          <p className="banner banner-warning" role="alert">
            {t('settings.s3AttestWarning')}
          </p>
        ) : null}

        <ScopedField name={SENT_AS.MaxUserMetadataBytes} id="s3-MaxUserMetadataBytes" label={label('MaxUserMetadataBytes')} hint={t('settings.s3Hint.MaxUserMetadataBytes')} error={errorText('MaxUserMetadataBytes')}>
          <input
            id="s3-MaxUserMetadataBytes"
            type="number"
            min="0"
            max={MAX_USER_METADATA_BYTES_LIMIT}
            step="1"
            value={draft.MaxUserMetadataBytes}
            onChange={(event) => set('MaxUserMetadataBytes', event.target.value)}
            {...lockProps(SENT_AS.MaxUserMetadataBytes)}
          />
        </ScopedField>
      </div>

      <ScopeOutcome section="s3" />
      {report ? (
        <div className="card-padded settings-report" role="status">
          {report.live.length ? (
            <p>
              <LiveBadge live /> {report.live.join(', ')}
            </p>
          ) : null}
          {report.restart.length ? (
            <p>
              <LiveBadge live={false} /> {report.restart.join(', ')}
            </p>
          ) : null}
        </div>
      ) : null}
    </Card>
  );
}
