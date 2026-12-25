/**
 * A credential's client certificates (FP9.2): an NFS client presenting one over RPC-with-TLS (mutual TLS) acts as the
 * credential. Lists them (name, thumbprint, subject, issuer, validity, last used, status), registers one from pasted
 * PEM or a chosen `.pem`/`.crt` file, renames, enables or disables, and removes them. Only the certificate is ever
 * sent: text holding a private key is refused in the browser, before anything leaves it, and the server refuses it too.
 */

import React, { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

import ActionMenu from '@components/ActionMenu.jsx';
import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import DataTable from '@components/DataTable.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { MAX_CERTIFICATES, certificateProblem, readFileText } from '../fileProtocols.js';
import { PromptDialog } from './AdminDialogs.jsx';
import { FailureState, UnavailableState } from './UnavailableState.jsx';

/** Whether a certificate is outside its validity window now. */
export function certificateExpired(certificate, now = Date.now()) {
  const after = Date.parse(certificate?.notAfterUtc);
  return Number.isFinite(after) && after < now;
}

function RegisterForm({ busy, failure, onRegister, onCancel }) {
  const { t } = useTranslation();
  const [name, setName] = useState('');
  const [pem, setPem] = useState('');
  const [touched, setTouched] = useState(false);
  const [fileError, setFileError] = useState(null);
  const problem = certificateProblem(pem);

  const choose = async (event) => {
    const file = event.target.files?.[0];
    event.target.value = '';
    if (!file) return;
    setFileError(null);
    try {
      setPem(await readFileText(file));
      setTouched(true);
    } catch {
      setFileError(t('warden.certificates.fileUnreadable'));
    }
  };

  return (
    <form
      className="stack"
      onSubmit={(event) => {
        event.preventDefault();
        setTouched(true);
        if (!problem) onRegister({ name: name.trim() || undefined, certificatePem: pem.trim() });
      }}
    >
      <h3 className="detail-heading">{t('warden.certificates.registerTitle')}</h3>
      {failure ? <FailureState error={failure} /> : null}
      <div className="form-field">
        <label htmlFor="certificate-name">{t('warden.fields.name')}</label>
        <input id="certificate-name" value={name} maxLength={256} autoComplete="off" disabled={busy} onChange={(event) => setName(event.target.value)} />
        <p className="field-hint">{t('warden.certificates.nameHelp')}</p>
      </div>
      <div className="form-field">
        <label htmlFor="certificate-pem">
          {t('warden.certificates.pem')}
          <span className="warden-required" aria-hidden="true">
            {' *'}
          </span>
        </label>
        <textarea
          id="certificate-pem"
          className="mono"
          rows={8}
          value={pem}
          spellCheck={false}
          disabled={busy}
          placeholder={t('warden.certificates.pemPlaceholder')}
          onChange={(event) => setPem(event.target.value)}
          onBlur={() => setTouched(true)}
        />
        <p className="field-hint">{t('warden.certificates.pemHelp')}</p>
        {touched && problem ? (
          <p className="field-error" role="alert">
            {t(`warden.certificates.${problem}`)}
          </p>
        ) : null}
      </div>
      <div className="form-field">
        <label htmlFor="certificate-file">{t('warden.certificates.file')}</label>
        <input id="certificate-file" type="file" accept=".pem,.crt,.cer,application/x-pem-file" disabled={busy} onChange={(event) => void choose(event)} />
        {fileError ? <p className="field-error">{fileError}</p> : null}
      </div>
      <div className="row">
        <button type="button" className="button-secondary" onClick={onCancel} disabled={busy}>
          {t('warden.common.cancel')}
        </button>
        <KeepFocusButton type="submit" className="button-primary" disabled={busy || (touched && Boolean(problem))}>
          {busy ? t('warden.common.saving') : t('warden.certificates.register')}
        </KeepFocusButton>
      </div>
    </form>
  );
}

/**
 * @param {object} props
 * @param {object} props.api The Warden client.
 * @param {string} props.tenantId
 * @param {object} props.credential The `Credential` record.
 * @param {boolean} props.canChange Whether the caller may change the credential's certificates.
 * @param {Function} props.notify `(message, tone)`.
 * @param {Function} props.onClose
 */
export default function ClientCertificatesDialog({ api, tenantId, credential, canChange, notify, onClose }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  const [items, setItems] = useState([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState(null);
  const [registering, setRegistering] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState(null);
  const [renaming, setRenaming] = useState(null);
  const [removing, setRemoving] = useState(null);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      setItems(await api.clientCertificates(tenantId, credential.id));
    } catch (caught) {
      setError(caught);
    } finally {
      setLoading(false);
    }
  }, [api, tenantId, credential.id]);

  useEffect(() => {
    void load();
  }, [load]);

  const register = async (body) => {
    setBusy(true);
    setFailure(null);
    try {
      await api.registerClientCertificate(tenantId, credential.id, body);
      notify(t('warden.certificates.registered'), 'success');
      setRegistering(false);
      await load();
    } catch (caught) {
      setFailure(caught);
    } finally {
      setBusy(false);
    }
  };

  const update = async (certificate, body, messageKey) => {
    try {
      await api.updateClientCertificate(tenantId, credential.id, certificate.id, body);
      notify(t(messageKey), 'success');
      await load();
    } catch (caught) {
      notify(caught?.message || t('warden.states.failed'), 'danger');
    }
  };

  const remove = async () => {
    const certificate = removing;
    try {
      await api.removeClientCertificate(tenantId, credential.id, certificate.id);
      setRemoving(null);
      notify(t('warden.certificates.removed'), 'success');
      await load();
    } catch (caught) {
      setRemoving(null);
      notify(caught?.message || t('warden.states.failed'), 'danger');
    }
  };

  const columns = [
    {
      key: 'name',
      label: t('warden.fields.name'),
      required: true,
      render: (item) => <strong>{item.name}</strong>,
    },
    { key: 'thumbprint', label: t('warden.certificates.thumbprint'), cellClass: 'mono', render: (item) => <CopyableId value={item.thumbprint} truncate={16} /> },
    { key: 'subject', label: t('warden.certificates.subject'), cellClass: 'mono break-all', render: (item) => item.subject || t('warden.common.none') },
    { key: 'issuer', label: t('warden.certificates.issuer'), cellClass: 'mono break-all', defaultHidden: true, render: (item) => item.issuer || t('warden.common.none') },
    {
      key: 'validity',
      label: t('warden.certificates.validity'),
      render: (item) => (
        <span className="stack">
          <span>{t('warden.certificates.validFrom', { date: item.notBeforeUtc ? formatters.dateTime(item.notBeforeUtc) : t('warden.common.none') })}</span>
          <span>{t('warden.certificates.validTo', { date: item.notAfterUtc ? formatters.dateTime(item.notAfterUtc) : t('warden.common.none') })}</span>
        </span>
      ),
    },
    {
      key: 'lastUsedUtc',
      label: t('warden.fields.lastUsed'),
      render: (item) => (item.lastUsedUtc ? <span title={formatters.dateTime(item.lastUsedUtc)}>{formatters.relative(item.lastUsedUtc)}</span> : t('warden.common.never')),
    },
    {
      key: 'active',
      label: t('warden.fields.status'),
      render: (item) =>
        certificateExpired(item) ? (
          <Badge tone="danger">{t('warden.certificates.expired')}</Badge>
        ) : item.active === false ? (
          <Badge tone="neutral">{t('warden.common.inactive')}</Badge>
        ) : (
          <Badge tone="success">{t('warden.common.active')}</Badge>
        ),
    },
    {
      key: '__actions',
      label: <span className="visually-hidden">{t('warden.table.actions')}</span>,
      style: { width: 48 },
      render: (item) => (
        <ActionMenu
          label={t('warden.table.actionsFor', { name: item.name })}
          items={[
            { key: 'rename', label: t('warden.certificates.rename'), hidden: !canChange, onClick: () => setRenaming(item) },
            item.active === false
              ? { key: 'enable', label: t('warden.certificates.enable'), hidden: !canChange, onClick: () => void update(item, { active: true }, 'warden.certificates.enabled') }
              : { key: 'disable', label: t('warden.certificates.disable'), hidden: !canChange, onClick: () => void update(item, { active: false }, 'warden.certificates.disabled') },
            { key: 'remove', label: t('warden.certificates.remove'), variant: 'danger', hidden: !canChange, onClick: () => setRemoving(item) },
          ]}
        />
      ),
    },
  ];

  const full = items.length >= MAX_CERTIFICATES;

  return (
    <>
      <Modal
        open
        onClose={onClose}
        size="large"
        title={t('warden.certificates.title', { name: credential.name || credential.accessKey })}
        footer={
          <button type="button" className="button-secondary" onClick={onClose}>
            {t('warden.common.close')}
          </button>
        }
      >
        <div className="stack">
          <p className="muted">{t('warden.certificates.summary')}</p>
          <div className="banner banner-warning" role="note">
            {t('warden.certificates.privateKeyWarning')}
          </div>
          {error?.isMissingRoute ? <UnavailableState route="GET /v1.0/tenants/{tenantGuid}/credentials/{credentialGuid}/certificates" planItem="FP9" /> : null}
          {error && !error.isMissingRoute ? <FailureState error={error} onRetry={() => void load()} /> : null}
          {!error ? (
            <DataTable columns={columns} items={items} loading={loading} emptyMessage={t('warden.certificates.empty')} columnsKey="warden.clientCertificates" />
          ) : null}
          {canChange && !error && !registering ? (
            <div className="row">
              <button type="button" className="button-primary" disabled={full} onClick={() => setRegistering(true)}>
                {t('warden.certificates.add')}
              </button>
              {full ? <span className="field-hint">{t('warden.certificates.full', { count: MAX_CERTIFICATES })}</span> : null}
            </div>
          ) : null}
          {registering ? (
            <RegisterForm
              busy={busy}
              failure={failure}
              onRegister={(body) => void register(body)}
              onCancel={() => {
                setRegistering(false);
                setFailure(null);
              }}
            />
          ) : null}
        </div>
      </Modal>

      {renaming ? (
        <PromptDialog
          title={t('warden.certificates.renameTitle')}
          label={t('warden.fields.name')}
          initialValue={renaming.name || ''}
          actionLabel={t('warden.common.save')}
          onClose={() => setRenaming(null)}
          run={async (name) => {
            await api.updateClientCertificate(tenantId, credential.id, renaming.id, { name });
            setRenaming(null);
            notify(t('warden.toasts.saved'), 'success');
            await load();
          }}
        />
      ) : null}

      <ConfirmModal
        open={Boolean(removing)}
        danger
        title={t('warden.certificates.removeTitle')}
        message={t('warden.certificates.removeMessage', { name: removing?.name || '' })}
        confirmLabel={t('warden.certificates.remove')}
        onConfirm={remove}
        onCancel={() => setRemoving(null)}
      />
    </>
  );
}
