/**
 * Dialogs for the destructive and multi-step administration actions (D18, W16.7): the tenant nuke and the user nuke
 * (typed confirmation, then the server's counts, with the incomplete-nuke result and a retry), the explanation shown
 * when a tenant delete is refused because containers remain, and the small forms for cloning a role and mapping a
 * RESP index. None of them uses a browser dialog.
 */

import React, { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { CopyableId } from '@components/CopyButton.jsx';
import DataTable from '@components/DataTable.jsx';
import KeepFocusButton from '@components/KeepFocusButton.jsx';
import Modal from '@components/Modal.jsx';
import useFormatters from '@hooks/useFormatters.js';
import { FailureState } from './UnavailableState.jsx';

/** The `TenantNukeResult` counters, in the order the dialog lists them. */
export const TENANT_NUKE_COUNTS = [
  'containersDeleted',
  'respIndexesDeleted',
  'usersDeleted',
  'credentialsDeleted',
  'sessionsDeleted',
  'rolesDeleted',
  'permissionsDeleted',
  'rolePermissionMapsDeleted',
  'userRoleAssignmentsDeleted',
  'userRoleMapsDeleted',
  'credentialScopeAssignmentsDeleted',
  'requestHistoryDeleted',
  'auditRecordsDeleted',
];

/** The `UserNukeResult` counters. */
export const USER_NUKE_COUNTS = [
  'credentialsDeleted',
  'credentialScopeAssignmentsDeleted',
  'sessionsDeleted',
  'userRoleAssignmentsDeleted',
  'userRoleMapsDeleted',
  'requestHistoryDeleted',
];

/** The error code a tenant delete answers while containers remain (409). */
export const TENANT_HAS_CONTAINERS = 'TenantHasContainers';

/** The error code a tenant nuke answers when some backend containers could not be deleted (503). */
export const TENANT_NUKE_INCOMPLETE = 'TenantNukeIncomplete';

function Counts({ result, fields }) {
  const { t } = useTranslation();
  const formatters = useFormatters();
  return (
    <dl className="detail-grid is-compact">
      {fields.map((field) => (
        <React.Fragment key={field}>
          <dt>{t(`warden.nuke.counts.${field}`)}</dt>
          <dd>{formatters.number(Number(result?.[field]) || 0)}</dd>
        </React.Fragment>
      ))}
      {result?.auditRecordId ? (
        <>
          <dt>{t('warden.nuke.auditRecord')}</dt>
          <dd>
            <CopyableId value={result.auditRecordId} />
          </dd>
        </>
      ) : null}
    </dl>
  );
}

/**
 * The typed-confirmation nuke flow shared by tenants and users.
 *
 * @param {object} props
 * @param {string} props.title
 * @param {string} props.warning What will be deleted.
 * @param {string} props.confirmValue The text the operator must type.
 * @param {string} props.confirmLabel The label above the input.
 * @param {string} props.actionLabel
 * @param {() => Promise<object>} props.run Calls the server; resolves with the result.
 * @param {string[]} props.counts Result counters to list.
 * @param {(result: object) => void} [props.onDone] After a complete nuke.
 * @param {() => void} props.onClose
 */
function NukeDialog({ title, warning, confirmValue, confirmLabel, actionLabel, run, counts, onDone, onClose }) {
  const { t } = useTranslation();
  const [typed, setTyped] = useState('');
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState(null);
  const [incomplete, setIncomplete] = useState(null);
  const [failure, setFailure] = useState(null);

  const execute = async () => {
    setBusy(true);
    setFailure(null);
    try {
      const answer = await run();
      setIncomplete(null);
      setResult(answer || {});
      onDone?.(answer || {});
    } catch (error) {
      if (error?.code === TENANT_NUKE_INCOMPLETE) {
        setIncomplete({ message: error.message, result: error.details || {} });
      } else {
        setFailure(error);
      }
    } finally {
      setBusy(false);
    }
  };

  const started = Boolean(result || incomplete);
  const remaining = incomplete?.result?.remainingContainers || [];
  const scriptFailures = incomplete?.result?.scriptFailures || [];
  const remainingColumns = [
    { key: 'name', label: t('warden.fields.name'), render: (item) => item.name || item.containerId },
    { key: 'backendName', label: t('warden.fields.backendName'), cellClass: 'mono', render: (item) => item.backendName || t('warden.common.none') },
    { key: 'reason', label: t('warden.fields.reason'), render: (item) => item.reason || t('warden.common.none') },
  ];

  const footer = result ? (
    <button type="button" className="button-primary" onClick={onClose}>
      {t('warden.common.close')}
    </button>
  ) : (
    <>
      <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
        {started ? t('warden.common.close') : t('warden.common.cancel')}
      </button>
      <KeepFocusButton className="button-danger" onClick={() => void execute()} disabled={busy || (!started && typed !== confirmValue)}>
        {busy ? t('warden.nuke.running') : incomplete ? t('warden.nuke.retry') : actionLabel}
      </KeepFocusButton>
    </>
  );

  return (
    <Modal open onClose={busy ? () => {} : onClose} title={title} size="medium" footer={footer}>
      <div className="stack">
        {result ? (
          <>
            <div className="banner banner-info" role="status">
              {t('warden.nuke.completed')}
            </div>
            <Counts result={result} fields={counts} />
          </>
        ) : incomplete ? (
          <>
            <div className="banner banner-warning" role="alert">
              <span>
                <strong>{t('warden.nuke.incompleteTitle')}</strong> {t('warden.nuke.incompleteMessage', { count: remaining.length })}
              </span>
            </div>
            {remaining.length ? <DataTable columns={remainingColumns} items={remaining} rowId={(item) => item.containerId || item.backendName || item.name} /> : null}
            {scriptFailures.length ? (
              <div>
                <p>{t('warden.nuke.scriptFailures')}</p>
                <ul>
                  {scriptFailures.map((failure) => (
                    <li key={failure}>{failure}</li>
                  ))}
                </ul>
              </div>
            ) : null}
            <Counts result={incomplete.result} fields={counts} />
          </>
        ) : (
          <>
            <div className="banner banner-danger" role="alert">
              <span>{warning}</span>
            </div>
            <p className="confirm-detail">{t('warden.nuke.irreversible')}</p>
            <div className="form-field">
              <label htmlFor="nuke-confirm">{confirmLabel}</label>
              <code className="mono warden-confirm-value">{confirmValue}</code>
              <input id="nuke-confirm" className="mono" type="text" value={typed} autoComplete="off" spellCheck={false} onChange={(event) => setTyped(event.target.value)} />
            </div>
          </>
        )}
        {failure ? <FailureState error={failure} /> : null}
      </div>
    </Modal>
  );
}

/** System administrators only: delete a tenant and all of its data. */
export function NukeTenantDialog({ tenant, api, onClose, onDone }) {
  const { t } = useTranslation();
  return (
    <NukeDialog
      title={t('warden.nuke.tenantTitle', { name: tenant.name })}
      warning={t('warden.nuke.tenantWarning', { name: tenant.name })}
      confirmValue={tenant.id}
      confirmLabel={t('warden.nuke.typeTenantId')}
      actionLabel={t('warden.actions.nukeTenant')}
      run={() => api.nukeTenant(tenant.id, tenant.id)}
      counts={TENANT_NUKE_COUNTS}
      onDone={onDone}
      onClose={onClose}
    />
  );
}

/** System administrators, or a tenant administrator in its own tenant: delete a user and everything it owns. */
export function NukeUserDialog({ user, tenantId, api, onClose, onDone }) {
  const { t } = useTranslation();
  const confirmValue = user.email || user.id;
  return (
    <NukeDialog
      title={t('warden.nuke.userTitle', { name: confirmValue })}
      warning={t('warden.nuke.userWarning', { name: confirmValue })}
      confirmValue={confirmValue}
      confirmLabel={t(user.email ? 'warden.nuke.typeUserEmail' : 'warden.nuke.typeUserId')}
      actionLabel={t('warden.actions.nukeUser')}
      run={() => api.nukeUser(tenantId, user.id)}
      counts={USER_NUKE_COUNTS}
      onDone={onDone}
      onClose={onClose}
    />
  );
}

/**
 * A tenant delete refused with 409 `TenantHasContainers`: say why, and offer the ways out (the container registry,
 * or for system administrators the nuke).
 */
export function TenantHasContainersDialog({ tenant, count, onOpenRegistry, onNuke, onClose }) {
  const { t } = useTranslation();
  return (
    <Modal
      open
      onClose={onClose}
      title={t('warden.tenantDelete.title', { name: tenant.name })}
      size="small"
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose}>
            {t('warden.common.close')}
          </button>
          <button type="button" className="button-secondary" onClick={onOpenRegistry}>
            {t('warden.tenantDelete.openRegistry')}
          </button>
          {onNuke ? (
            <button type="button" className="button-danger" onClick={onNuke}>
              {t('warden.actions.nukeTenant')}
            </button>
          ) : null}
        </>
      }
    >
      <div className="stack">
        <div className="banner banner-warning" role="alert">
          <span>{t('warden.tenantDelete.message', { count: Number(count) || 0, name: tenant.name })}</span>
        </div>
        <p className="confirm-detail">{t('warden.tenantDelete.howTo')}</p>
      </div>
    </Modal>
  );
}

/** A one-field form in a dialog (clone a role under a new name, map a RESP index). */
export function PromptDialog({ title, help, label, initialValue = '', type = 'text', min, max, actionLabel, run, onClose, mono = false }) {
  const { t } = useTranslation();
  const [value, setValue] = useState(initialValue);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState(null);

  const submit = async (event) => {
    event?.preventDefault();
    setBusy(true);
    setFailure(null);
    try {
      await run(type === 'number' ? Number(value) : value.trim());
    } catch (error) {
      setFailure(error);
    } finally {
      setBusy(false);
    }
  };

  const empty = String(value).trim() === '';
  return (
    <Modal
      open
      onClose={onClose}
      title={title}
      size="small"
      footer={
        <>
          <button type="button" className="button-secondary" onClick={onClose} disabled={busy}>
            {t('warden.common.cancel')}
          </button>
          <KeepFocusButton type="submit" form="warden-prompt-form" className="button-primary" disabled={busy || empty}>
            {busy ? t('warden.common.saving') : actionLabel}
          </KeepFocusButton>
        </>
      }
    >
      <form id="warden-prompt-form" className="stack" onSubmit={submit}>
        {help ? <p className="muted">{help}</p> : null}
        {failure ? <FailureState error={failure} /> : null}
        <div className="form-field">
          <label htmlFor="warden-prompt-value">{label}</label>
          <input
            id="warden-prompt-value"
            type={type}
            min={min}
            max={max}
            className={mono ? 'mono' : undefined}
            value={value}
            autoComplete="off"
            onChange={(event) => setValue(event.target.value)}
          />
        </div>
      </form>
    </Modal>
  );
}
