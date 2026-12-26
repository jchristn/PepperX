/**
 * Page configurations for the administration records (W16.7), rendered by `ResourcePage`.
 *
 * Each configuration names its collection in `COLLECTIONS` (`../../api/wardenApi.js`), its columns, its form
 * fields, who may change it, and any record-specific actions. Labels are i18n keys; enum values are shown through
 * `enumLabel`, so the wire values never reach the screen raw.
 */

import React from 'react';

import { Badge } from '@components/Badges.jsx';
import ConfirmModal from '@components/ConfirmModal.jsx';
import { CopyableId } from '@components/CopyButton.jsx';
import { denialCount, groupDenials } from '../../auditGroups.js';
import { enumLabel, enumList, personName } from '../../format.js';
import SecretDialog from '../../components/SecretDialog.jsx';
import ClientCertificatesDialog from '../../components/ClientCertificatesDialog.jsx';
import SmbPasswordDialog from '../../components/SmbPasswordDialog.jsx';
import { POSIX_ID_MAX, POSIX_ID_MIN, posixIdProblem } from '../../fileProtocols.js';
import { NukeTenantDialog, NukeUserDialog, PromptDialog, TENANT_HAS_CONTAINERS, TenantHasContainersDialog } from '../../components/AdminDialogs.jsx';
import { pathFor } from '../../navigation.js';
import { S3ConnectDialog } from '../../components/S3Connect.jsx';
import { S3_REQUEST_TYPES, S3_STATUS_CODES, requestTypeLabel, statusLabel, virtualHostEndpoint } from '../../s3.js';
import { wardenConfig } from '../../config.js';
import { PROTOCOLS } from '../RequestHistoryView.jsx';

export const RESOURCE_TYPES = [
  'All', 'Account', 'Tenant', 'Admin', 'User', 'Credential', 'Session', 'Role', 'Permission', 'Assignment', 'Audit',
  'Container', 'Object', 'ObjectVersion', 'SearchIndex', 'Channel', 'Script', 'Backup', 'Snapshot', 'SnapshotContent', 'Analytics', 'RequestHistory', 'Node', 'Proxy', 'Settings',
];
export const OPERATION_TYPES = ['All', 'Create', 'Read', 'Write', 'Update', 'Delete', 'Execute', 'Admin'];
export const AUTH_MODES = ['DirectHeader', 'SignedRequest', 'SessionExchange', 'Hybrid'];
export const SCOPES = ['Tenant', 'Resource'];

/** Frontend container states (`ContainerStateEnum`: `provisioning`, `active`, `deleting`). */
const STATE_TONES = { active: 'success', provisioning: 'info', deleting: 'warning' };

/** `AuditEventTypeEnum`, for the Audit page's event filter. */
export const AUDIT_EVENTS = [
  'authSuccess', 'authFailure', 'adminApiKeyUsed', 'rateLimited', 'tenantConflict', 'sessionIssued', 'sessionRefreshed', 'sessionRevoked',
  'sessionExpired', 'logout', 'credentialCreated', 'credentialRotated', 'credentialDisabled', 'credentialEnabled', 'credentialDeleted',
  'credentialUsed', 'userCreated', 'userUpdated', 'userDisabled', 'userDeleted', 'passwordChanged', 'administratorCreated',
  'administratorUpdated', 'administratorDeleted', 'tenantCreated', 'tenantUpdated', 'tenantDeleted', 'roleCreated', 'roleUpdated',
  'roleDeleted', 'permissionCreated', 'permissionUpdated', 'permissionDeleted', 'rolePermissionMapped', 'rolePermissionUnmapped',
  'roleAssigned', 'roleUnassigned', 'credentialScopeGranted', 'credentialScopeRevoked', 'authorizationDenied', 'authorizationBypass',
  'settingsChanged', 'configurationWarning', 'restartRequested', 'containerProvisioned', 'containerProvisionFailed', 'containerDeleted',
  'containerAdopted', 'containerReleased', 'reconcileFinding', 'auditPurged', 'accountCreated', 'accountUpdated', 'accountDeleted',
  'tenantNuked', 'tenantNukeIncomplete', 'userNuked', 'objectVersionDeleted', 'scriptManaged',
  'nodeDrained', 'nodeUndrained', 'containerPolicyChanged', 'protectionPolicyPublished', 'storageNodeStateChanged',
  'snapshotCreated', 'snapshotDeleted', 'snapshotRolledBack', 'snapshotRestored', 'containerCloned',
  // FP9: NFS through Warden.
  'fileProtocolsUpdated', 'clientCertificateRegistered', 'clientCertificateUpdated', 'clientCertificateRemoved',
  'kerberosRealmCreated', 'kerberosRealmUpdated', 'kerberosRealmDeleted', 'kerberosKeytabUploaded', 'kerberosKeytabRemoved',
  'kerberosPrincipalMapped', 'kerberosPrincipalUnmapped', 'posixIdsChanged',
  // FP10: SMB through Warden.
  'smbPasswordSet', 'smbPasswordRemoved',
  // FP29.2: what NFS and SMB clients are offered of a container.
  'containerFileAccessUpdated',
  // FP16.6: open files and locks that an administrator released.
  'fileHoldsReleased',
];

/**
 * Who may nuke a user (D18): a system administrator, or a tenant administrator of the same tenant for a user without
 * `IsAdmin`. Never a protected user or the caller itself. The server decides; this only hides the action.
 */
export function mayNukeUser(whoami, tenantId, user) {
  if (!whoami || !user || user.isProtected) return false;
  if (whoami.userId && whoami.userId === user.id) return false;
  if (whoami.isAdmin) return true;
  return Boolean(whoami.isTenantAdmin) && whoami.tenantId === tenantId && !user.isAdmin;
}

/** Who may edit a user: anyone who may open the page, except that only a system administrator edits an `IsAdmin` user. */
export function mayEditUser(whoami, user) {
  if (!user || user.isProtected) return false;
  return !user.isAdmin || Boolean(whoami?.isAdmin);
}

const options = (values) => values.map((value) => ({ value }));

const id = (ctx) => ({ key: 'id', label: ctx.t('warden.fields.id'), cellClass: 'mono', defaultHidden: true, render: (item) => <CopyableId value={item.id} truncate={18} /> });
const created = (ctx) => ({
  key: 'createdUtc',
  label: ctx.t('warden.fields.created'),
  render: (item) => <span title={item.createdUtc ? ctx.formatters.dateTime(item.createdUtc) : undefined}>{item.createdUtc ? ctx.formatters.relative(item.createdUtc) : ctx.t('warden.common.none')}</span>,
});
const active = (ctx) => ({
  key: 'active',
  label: ctx.t('warden.fields.status'),
  render: (item) => (item.active === false ? <Badge tone="neutral">{ctx.t('warden.common.inactive')}</Badge> : <Badge tone="success">{ctx.t('warden.common.active')}</Badge>),
});
const mono = (ctx, key, labelKey, extra = {}) => ({ key, label: ctx.t(labelKey), cellClass: 'mono', render: (item) => item[key] || ctx.t('warden.common.none'), ...extra });
/** An identifier column: monospaced, with the copy control. */
const idColumn = (ctx, key, labelKey, extra = {}) => ({
  key,
  label: ctx.t(labelKey),
  cellClass: 'mono',
  render: (item) => (item[key] ? <CopyableId value={item[key]} /> : ctx.t('warden.common.none')),
  ...extra,
});
const activeField = { name: 'active', labelKey: 'warden.fields.active', type: 'checkbox', defaultValue: true };

/**
 * FP9.3: the POSIX user and group IDs NFS clients see. Optional: left empty, the server allocates them on create and
 * keeps them on update. 1000 to 2147483646, never 65534 (`nobody`); a uid already used in the tenant answers 409.
 */
const posixFields = (helpKey) => [
  // Unique in the tenant, so Duplicate leaves it for the server to allocate.
  { name: 'posixUid', labelKey: 'warden.fields.posixUid', type: 'number', mono: true, unique: true, min: POSIX_ID_MIN, max: POSIX_ID_MAX, helpKey, validate: posixIdProblem },
  { name: 'posixGid', labelKey: 'warden.fields.posixGid', type: 'number', mono: true, min: POSIX_ID_MIN, max: POSIX_ID_MAX, helpKey: 'warden.help.posixGid', validate: posixIdProblem },
];
const posixColumns = (ctx) => [
  { key: 'posixUid', label: ctx.t('warden.fields.posixUid'), cellClass: 'mono', defaultHidden: true, render: (item) => item.posixUid ?? ctx.t('warden.common.none') },
  { key: 'posixGid', label: ctx.t('warden.fields.posixGid'), cellClass: 'mono', defaultHidden: true, render: (item) => item.posixGid ?? ctx.t('warden.common.none') },
];

/** Open the page that answers "what can this principal do?" for one record. */
const effectiveAction = (ctx, principalType, item) => ({
  key: 'effective',
  label: ctx.t('warden.actions.effectivePermissions'),
  onClick: () => ctx.navigate(`${pathFor('effectivePermissions')}?type=${principalType}&id=${encodeURIComponent(item.id)}`),
});

/** Show a one-time secret from a create or rotate answer (`CredentialSecret`: `{ credential, secretKey }`). */
const showSecret = (ctx, answer) => {
  const record = answer?.credential || answer || {};
  if (!answer?.secretKey) return;
  ctx.openDialog(<SecretDialog accessKey={record.accessKey} secretKey={answer.secretKey} onClose={() => ctx.openDialog(null)} />);
};

/** A confirmation that runs `action` and reloads. */
const confirmThen = (ctx, { titleKey, messageKey, values = {}, confirmKey, danger = true, action, successKey }) => {
  ctx.openDialog(
    <ConfirmModal
      open
      danger={danger}
      title={ctx.t(titleKey, values)}
      message={ctx.t(messageKey, values)}
      confirmLabel={ctx.t(confirmKey)}
      onCancel={() => ctx.openDialog(null)}
      onConfirm={async () => {
        try {
          const answer = await action();
          ctx.openDialog(null);
          if (successKey) ctx.notify(ctx.t(successKey), 'success');
          await ctx.reload();
          return answer;
        } catch (error) {
          ctx.openDialog(null);
          ctx.notify(error?.message || ctx.t('warden.states.failed'), 'danger');
          return null;
        }
      }}
    />,
  );
};

// ------------------------------------------------------------------------------------------- Provision

/** The tenant nuke dialog; afterwards the list reloads and a nuked active tenant is cleared. */
const openTenantNuke = (ctx, tenant) =>
  ctx.openDialog(
    <NukeTenantDialog
      tenant={tenant}
      api={ctx.api}
      onDone={() => {
        if (ctx.auth.tenantId === tenant.id) ctx.auth.setActiveTenant(null);
        ctx.notify(ctx.t('warden.toasts.tenantNuked', { name: tenant.name }), 'success');
      }}
      onClose={() => {
        ctx.openDialog(null);
        void ctx.reload();
      }}
    />,
  );

/**
 * S22.4: a credential's S3 connection details. The tenant's own base domain comes from the tenant record (read once
 * the dialog opens; a caller who may not read it gets path-style and the shared domains).
 */
function S3CredentialDialog({ ctx, credential }) {
  const [tenantDomain, setTenantDomain] = React.useState(null);
  React.useEffect(() => {
    let cancelled = false;
    ctx.api
      .collection('tenants')
      .read(ctx.tenantId)
      .then((tenant) => !cancelled && setTenantDomain(tenant?.s3BaseDomain || ''))
      .catch(() => !cancelled && setTenantDomain(''));
    return () => {
      cancelled = true;
    };
  }, [ctx.api, ctx.tenantId]);
  if (tenantDomain === null) return null;
  return (
    <S3ConnectDialog
      api={ctx.api}
      allows={ctx.allows}
      title={ctx.t('warden.s3.dialogTitleCredential', { name: credential.name || credential.accessKey })}
      accessKey={credential.accessKey || ''}
      tenantDomain={tenantDomain}
      onClose={() => ctx.openDialog(null)}
    />
  );
}

export const tenantsConfig = {
  id: 'tenants',
  collection: 'tenants',
  routeLabel: '/v1.0/tenants',
  permissions: { create: 'globalAdmin', update: 'globalAdmin', remove: 'globalAdmin' },
  titleOf: (item) => item?.name,
  typedConfirm: (item) => item?.name,
  deleteDetailKey: 'warden.pages.tenants.deleteDetail',
  // The bootstrap system tenant is the protected one.
  deleteBlocked: (item, ctx) => (item.isProtected ? ctx.t('warden.bulk.systemTenant') : null),
  defaultOrdering: 'NameAscending',
  uniqueFields: ['name'],
  columns: (ctx) => [
    { key: 'name', label: ctx.t('warden.fields.name'), pinned: true, render: (item) => <strong>{item.name}</strong> },
    id(ctx),
    { key: 'region', label: ctx.t('warden.fields.region'), render: (item) => item.region || ctx.t('warden.common.none') },
    mono(ctx, 'restBaseDomain', 'warden.fields.restBaseDomain', { defaultHidden: true }),
    // S22.3: the tenant's S3 base domain as the endpoint a bucket gets (`{bucket}.{domain}` on Warden's S3 port).
    {
      key: 's3BaseDomain',
      label: ctx.t('warden.fields.s3Endpoint'),
      cellClass: 'mono',
      render: (item) =>
        item.s3BaseDomain ? (
          <span title={item.s3BaseDomain}>{virtualHostEndpoint(wardenConfig().s3Url, item.s3BaseDomain, '{bucket}')}</span>
        ) : (
          <span className="muted">{ctx.t('warden.common.none')}</span>
        ),
    },
    active(ctx),
    created(ctx),
  ],
  fields: [
    { name: 'name', labelKey: 'warden.fields.name', type: 'text', required: true, unique: true },
    { name: 'accountId', labelKey: 'warden.fields.account', type: 'text', mono: true, helpKey: 'warden.help.accountId' },
    { name: 'region', labelKey: 'warden.fields.region', type: 'text' },
    { name: 'restBaseDomain', labelKey: 'warden.fields.restBaseDomain', type: 'text', mono: true, helpKey: 'warden.help.restBaseDomain' },
    { name: 's3BaseDomain', labelKey: 'warden.fields.s3BaseDomain', type: 'text', mono: true, helpKey: 'warden.help.s3BaseDomain' },
    activeField,
  ],
  rowActions: (item, ctx) => [
    {
      key: 'switch',
      label: ctx.t('warden.actions.switchTenant'),
      onClick: () => {
        ctx.auth.setActiveTenant(item.id);
        ctx.notify(ctx.t('warden.toasts.tenantSwitched', { name: item.name }), 'info');
      },
    },
    {
      key: 's3',
      label: ctx.t('warden.actions.s3Connect'),
      onClick: () =>
        ctx.openDialog(
          <S3ConnectDialog
            api={ctx.api}
            allows={ctx.allows}
            title={ctx.t('warden.s3.dialogTitleTenant', { name: item.name })}
            tenantDomain={item.s3BaseDomain || ''}
            onClose={() => ctx.openDialog(null)}
          />,
        ),
    },
    {
      key: 'nuke',
      label: ctx.t('warden.actions.nukeTenant'),
      variant: 'danger',
      hidden: !ctx.allows('globalAdmin') || item.isProtected,
      onClick: () => openTenantNuke(ctx, item),
    },
  ],
  /** D18: a tenant with containers cannot be deleted. Explain, and offer the registry or the nuke. */
  onDeleteError: (error, item, ctx) => {
    if (error?.code !== TENANT_HAS_CONTAINERS) return false;
    ctx.openDialog(
      <TenantHasContainersDialog
        tenant={item}
        count={error.details?.containerCount}
        onClose={() => ctx.openDialog(null)}
        onOpenRegistry={() => {
          ctx.openDialog(null);
          ctx.auth.setActiveTenant(item.id);
          ctx.navigate(pathFor('registry'));
        }}
        onNuke={ctx.allows('globalAdmin') && !item.isProtected ? () => openTenantNuke(ctx, item) : null}
      />,
    );
    return true;
  },
};

export const accountsConfig = {
  id: 'accounts',
  collection: 'accounts',
  routeLabel: '/v1.0/accounts',
  permissions: { create: 'globalAdmin', update: 'globalAdmin', remove: 'globalAdmin' },
  titleOf: (item) => item?.name,
  defaultOrdering: 'NameAscending',
  columns: (ctx) => [
    { key: 'name', label: ctx.t('warden.fields.name'), pinned: true, render: (item) => <strong>{item.name}</strong> },
    id(ctx),
    active(ctx),
    created(ctx),
  ],
  fields: [{ name: 'name', labelKey: 'warden.fields.name', type: 'text', required: true }, activeField],
};

export const administratorsConfig = {
  id: 'administrators',
  collection: 'admins',
  routeLabel: '/v1.0/admins',
  permissions: { create: 'globalAdmin', update: 'globalAdmin', remove: 'globalAdmin' },
  titleOf: (item) => personName(item),
  // An administrator cannot delete itself (403), and a protected one cannot be deleted (409).
  deleteBlocked: (item, ctx) => {
    if (item.isProtected) return ctx.t('warden.bulk.protected');
    const whoami = ctx.auth.whoami;
    if (whoami?.principalId === item.id && String(whoami?.principalType || '').toLowerCase() === 'administrator') return ctx.t('warden.bulk.self');
    return null;
  },
  uniqueFields: ['email'],
  columns: (ctx) => [
    { key: 'name', label: ctx.t('warden.fields.name'), pinned: true, render: (item) => <strong>{personName(item)}</strong> },
    { key: 'email', label: ctx.t('warden.fields.email'), render: (item) => item.email },
    id(ctx),
    active(ctx),
    created(ctx),
  ],
  fields: [
    { name: 'firstName', labelKey: 'warden.fields.firstName', type: 'text' },
    { name: 'lastName', labelKey: 'warden.fields.lastName', type: 'text' },
    { name: 'email', labelKey: 'warden.fields.email', type: 'email', required: true, unique: true },
    { name: 'password', labelKey: 'warden.fields.password', type: 'password', required: 'create', helpKey: 'warden.help.password' },
    { name: 'telephone', labelKey: 'warden.fields.telephone', type: 'text' },
    activeField,
  ],
};

export const usersConfig = {
  id: 'users',
  collection: 'users',
  tenantScoped: true,
  routeLabel: '/v1.0/tenants/{tenantGuid}/users',
  titleOf: (item) => personName(item),
  uniqueFields: ['email', 'posixUid'],
  columns: (ctx) => [
    { key: 'name', label: ctx.t('warden.fields.name'), pinned: true, render: (item) => <strong>{personName(item)}</strong> },
    { key: 'email', label: ctx.t('warden.fields.email'), render: (item) => item.email },
    {
      key: 'role',
      label: ctx.t('warden.fields.administration'),
      render: (item) =>
        item.isAdmin ? (
          <Badge tone="danger">{ctx.t('warden.roles.globalAdmin')}</Badge>
        ) : item.isTenantAdmin ? (
          <Badge tone="warning">{ctx.t('warden.roles.tenantAdmin')}</Badge>
        ) : (
          <span className="muted">{ctx.t('warden.common.none')}</span>
        ),
    },
    ...posixColumns(ctx),
    {
      // FP10.2a: never the password, only when it was set.
      key: 'smbPasswordSetUtc',
      label: ctx.t('warden.fields.smbPassword'),
      defaultHidden: true,
      render: (item) => (item.smbPasswordSetUtc ? <span title={ctx.formatters.dateTime(item.smbPasswordSetUtc)}>{ctx.formatters.relative(item.smbPasswordSetUtc)}</span> : ctx.t('warden.common.none')),
    },
    id(ctx),
    active(ctx),
    created(ctx),
  ],
  // D18: only a system administrator sets IsAdmin; a system or tenant administrator sets IsTenantAdmin. A caller who
  // may not set a flag does not see it, and the server keeps its current value.
  fields: (ctx) => [
    { name: 'firstName', labelKey: 'warden.fields.firstName', type: 'text' },
    { name: 'lastName', labelKey: 'warden.fields.lastName', type: 'text' },
    { name: 'email', labelKey: 'warden.fields.email', type: 'email', required: true, unique: true },
    { name: 'password', labelKey: 'warden.fields.password', type: 'password', required: 'create', helpKey: 'warden.help.password' },
    ...(ctx.allows('tenantAdmin') ? [{ name: 'isTenantAdmin', labelKey: 'warden.fields.isTenantAdmin', type: 'checkbox', helpKey: 'warden.help.isTenantAdmin' }] : []),
    ...(ctx.allows('globalAdmin') ? [{ name: 'isAdmin', labelKey: 'warden.fields.isAdmin', type: 'checkbox', helpKey: 'warden.help.isAdmin' }] : []),
    ...posixFields('warden.help.posixUidUser'),
    activeField,
  ],
  editable: (item, ctx) => mayEditUser(ctx.auth.whoami, item),
  deleteBlocked: (item, ctx) => {
    if (item.isProtected) return ctx.t('warden.bulk.protected');
    if (item.id === ctx.auth.whoami?.userId) return ctx.t('warden.bulk.self');
    if (!mayEditUser(ctx.auth.whoami, item)) return ctx.t('warden.bulk.adminOnly');
    return null;
  },
  rowActions: (item, ctx) => [
    effectiveAction(ctx, 'User', item),
    {
      key: 'smbPassword',
      label: ctx.t('warden.actions.smbPassword'),
      hidden: !ctx.allows('tenantAdmin') || !mayEditUser(ctx.auth.whoami, item),
      onClick: () =>
        ctx.openDialog(
          <SmbPasswordDialog api={ctx.api} tenantId={ctx.tenantId} user={item} name={personName(item)} notify={ctx.notify} onChanged={ctx.reload} onClose={() => ctx.openDialog(null)} />,
        ),
    },
    {
      key: 'revokeSessions',
      label: ctx.t('warden.actions.revokeSessions'),
      variant: 'danger',
      onClick: () =>
        confirmThen(ctx, {
          titleKey: 'warden.confirm.revokeSessionsTitle',
          messageKey: 'warden.confirm.revokeSessionsMessage',
          values: { name: personName(item) },
          confirmKey: 'warden.actions.revokeSessions',
          successKey: 'warden.toasts.sessionsRevoked',
          action: () => ctx.api.revokeUserSessions(ctx.tenantId, item.id),
        }),
    },
    {
      key: 'nuke',
      label: ctx.t('warden.actions.nukeUser'),
      variant: 'danger',
      hidden: !mayNukeUser(ctx.auth.whoami, ctx.tenantId, item),
      onClick: () =>
        ctx.openDialog(
          <NukeUserDialog
            user={item}
            tenantId={ctx.tenantId}
            api={ctx.api}
            onDone={() => ctx.notify(ctx.t('warden.toasts.userNuked', { name: personName(item) }), 'success')}
            onClose={() => {
              ctx.openDialog(null);
              void ctx.reload();
            }}
          />,
        ),
    },
  ],
};

export const credentialsConfig = {
  id: 'credentials',
  collection: 'credentials',
  tenantScoped: true,
  routeLabel: '/v1.0/tenants/{tenantGuid}/credentials',
  titleOf: (item) => item?.name,
  duplicable: false,
  defaults: { authMode: 'Hybrid', active: true },
  onCreated: (answer, ctx) => showSecret(ctx, answer),
  columns: (ctx) => [
    { key: 'name', label: ctx.t('warden.fields.name'), pinned: true, render: (item) => <strong>{item.name}</strong> },
    { key: 'accessKey', label: ctx.t('warden.fields.accessKey'), cellClass: 'mono', render: (item) => <CopyableId value={item.accessKey} /> },
    { key: 'authMode', label: ctx.t('warden.fields.authMode'), render: (item) => enumLabel(ctx.t, 'authMode', item.authMode) },
    idColumn(ctx, 'userId', 'warden.fields.owner'),
    {
      key: 'lastUsedUtc',
      label: ctx.t('warden.fields.lastUsed'),
      render: (item) => (item.lastUsedUtc ? ctx.formatters.relative(item.lastUsedUtc) : ctx.t('warden.common.never')),
    },
    { key: 'expiresUtc', label: ctx.t('warden.fields.expires'), defaultHidden: true, render: (item) => (item.expiresUtc ? ctx.formatters.dateTime(item.expiresUtc) : ctx.t('warden.common.never')) },
    ...posixColumns(ctx),
    id(ctx),
    active(ctx),
    created(ctx),
  ],
  fields: [
    { name: 'name', labelKey: 'warden.fields.name', type: 'text', required: true },
    { name: 'userId', labelKey: 'warden.fields.ownerUser', type: 'user', required: true, mono: true, createOnly: true, helpKey: 'warden.help.credentialOwner' },
    { name: 'authMode', labelKey: 'warden.fields.authMode', type: 'select', required: true, enumFamily: 'authMode', options: options(AUTH_MODES), helpKey: 'warden.help.authMode' },
    { name: 'expiresUtc', labelKey: 'warden.fields.expires', type: 'text', mono: true, helpKey: 'warden.help.expires' },
    ...posixFields('warden.help.posixUidCredential'),
    activeField,
  ],
  rowActions: (item, ctx) => [
    effectiveAction(ctx, 'Credential', item),
    {
      // FP15.3: the SMB commands with this access key filled in.
      key: 'connectSmb',
      label: ctx.t('warden.actions.connectSmb'),
      onClick: () => ctx.navigate(`${pathFor('connect')}?accessKey=${encodeURIComponent(item.accessKey)}`),
    },
    {
      // FP9.2: the certificates an NFS client presents over mutual TLS to act as this credential.
      key: 'certificates',
      label: ctx.t('warden.actions.clientCertificates'),
      onClick: () =>
        ctx.openDialog(
          <ClientCertificatesDialog
            api={ctx.api}
            tenantId={ctx.tenantId}
            credential={item}
            canChange={ctx.allows('tenantAdmin')}
            notify={ctx.notify}
            onClose={() => ctx.openDialog(null)}
          />,
        ),
    },
    {
      key: 's3',
      label: ctx.t('warden.actions.s3Connect'),
      onClick: () => ctx.openDialog(<S3CredentialDialog ctx={ctx} credential={item} />),
    },
    {
      key: 'rotate',
      label: ctx.t('warden.actions.rotate'),
      hidden: !ctx.allows('tenantAdmin'),
      onClick: () =>
        confirmThen(ctx, {
          titleKey: 'warden.confirm.rotateTitle',
          messageKey: 'warden.confirm.rotateMessage',
          values: { name: item.name },
          confirmKey: 'warden.actions.rotate',
          action: async () => {
            const answer = await ctx.api.rotateCredential(ctx.tenantId, item.id);
            window.setTimeout(() => showSecret(ctx, answer), 0);
            return answer;
          },
        }),
    },
  ],
};

export const registryConfig = {
  id: 'registry',
  collection: 'registry',
  tenantScoped: true,
  routeLabel: '/v1.0/tenants/{tenantGuid}/containers',
  planItem: 'W7',
  permissions: { create: 'globalAdmin', update: 'globalAdmin', remove: 'globalAdmin' },
  titleOf: (item) => item?.name,
  duplicable: false,
  defaultOrdering: 'NameAscending',
  columns: (ctx) => [
    { key: 'name', label: ctx.t('warden.fields.name'), pinned: true, render: (item) => <strong>{item.name}</strong> },
    mono(ctx, 'backendName', 'warden.fields.backendName'),
    { key: 'respIndex', label: ctx.t('warden.fields.respIndex'), render: (item) => (item.respIndex ?? ctx.t('warden.common.none')) },
    {
      key: 'state',
      label: ctx.t('warden.fields.status'),
      render: (item) => <Badge tone={STATE_TONES[String(item.state || '').toLowerCase()] || 'neutral'}>{enumLabel(ctx.t, 'containerState', item.state)}</Badge>,
    },
    id(ctx),
    created(ctx),
  ],
  fields: [
    { name: 'name', labelKey: 'warden.fields.name', type: 'text', required: true, readOnly: true },
    { name: 'backendName', labelKey: 'warden.fields.backendName', type: 'text', mono: true, readOnly: true },
    { name: 'respIndex', labelKey: 'warden.fields.respIndex', type: 'number', readOnly: true },
  ],
  rowActions: (item, ctx) => [
    {
      key: 'respIndex',
      label: ctx.t('warden.actions.setRespIndex'),
      hidden: !ctx.allows('tenantAdmin'),
      onClick: () =>
        ctx.openDialog(
          <PromptDialog
            title={ctx.t('warden.pages.registry.respIndexTitle', { name: item.name })}
            help={ctx.t('warden.pages.registry.respIndexHelp')}
            label={ctx.t('warden.fields.respIndex')}
            type="number"
            min={0}
            initialValue={item.respIndex ?? ''}
            actionLabel={ctx.t('warden.common.save')}
            onClose={() => ctx.openDialog(null)}
            run={async (index) => {
              await ctx.api.setRespIndex(ctx.tenantId, item.id, index);
              ctx.openDialog(null);
              ctx.notify(ctx.t('warden.toasts.saved'), 'success');
              await ctx.reload();
            }}
          />,
        ),
    },
    {
      key: 'release',
      label: ctx.t('warden.actions.release'),
      variant: 'danger',
      hidden: !ctx.allows('globalAdmin'),
      onClick: () =>
        confirmThen(ctx, {
          titleKey: 'warden.confirm.releaseTitle',
          messageKey: 'warden.confirm.releaseMessage',
          values: { name: item.name },
          confirmKey: 'warden.actions.release',
          successKey: 'warden.toasts.released',
          action: () => ctx.api.releaseContainer(ctx.tenantId, item.id),
        }),
    },
  ],
};

export const findingsConfig = {
  id: 'findings',
  collection: 'findings',
  routeLabel: '/v1.0/containers/findings',
  planItem: 'W7',
  permissions: { create: 'nobody', update: 'nobody', remove: 'nobody' },
  titleOf: (item) => item?.name || item?.backendName,
  rowId: (item) => `${item.kind}:${item.backendName || ''}:${item.containerId || ''}:${item.detectedUtc || ''}`,
  duplicable: false,
  columns: (ctx) => [
    {
      key: 'kind',
      label: ctx.t('warden.fields.kind'),
      pinned: true,
      render: (item) => <Badge tone={/completed/i.test(item.kind) ? 'success' : 'warning'}>{enumLabel(ctx.t, 'findingKind', item.kind)}</Badge>,
    },
    { key: 'name', label: ctx.t('warden.fields.name'), render: (item) => item.name || ctx.t('warden.common.none') },
    mono(ctx, 'backendName', 'warden.fields.backendName'),
    idColumn(ctx, 'tenantId', 'warden.fields.tenant'),
    idColumn(ctx, 'containerId', 'warden.fields.container', { defaultHidden: true }),
    {
      key: 'detectedUtc',
      label: ctx.t('warden.fields.detected'),
      render: (item) => (item.detectedUtc ? <span title={ctx.formatters.dateTime(item.detectedUtc)}>{ctx.formatters.relative(item.detectedUtc)}</span> : ctx.t('warden.common.none')),
    },
  ],
  fields: [
    { name: 'kind', labelKey: 'warden.fields.kind', type: 'text', enumFamily: 'findingKind' },
    { name: 'name', labelKey: 'warden.fields.name', type: 'text' },
    { name: 'backendName', labelKey: 'warden.fields.backendName', type: 'text', mono: true },
    { name: 'tenantId', labelKey: 'warden.fields.tenant', type: 'text', mono: true },
    { name: 'containerId', labelKey: 'warden.fields.container', type: 'text', mono: true },
    { name: 'detectedUtc', labelKey: 'warden.fields.detected', type: 'text', mono: true },
  ],
  headerActions: (ctx) => (
    <button
      type="button"
      className="button-secondary"
      onClick={async () => {
        try {
          await ctx.api.findings({ refresh: true });
          await ctx.reload();
        } catch (error) {
          ctx.notify(error?.message || ctx.t('warden.states.failed'), 'danger');
        }
      }}
    >
      {ctx.t('warden.actions.reconcile')}
    </button>
  ),
};

// ------------------------------------------------------------------------------------------- Govern

export const rolesConfig = {
  id: 'roles',
  collection: 'roles',
  tenantScoped: true,
  routeLabel: '/v1.0/tenants/{tenantGuid}/roles',
  titleOf: (item) => item?.name,
  defaultOrdering: 'NameAscending',
  editable: (item) => !item.isBuiltIn && !item.isProtected,
  deleteBlocked: (item, ctx) => (item.isBuiltIn ? ctx.t('warden.bulk.builtIn') : item.isProtected ? ctx.t('warden.bulk.protected') : null),
  uniqueFields: ['name'],
  columns: (ctx) => [
    {
      key: 'name',
      label: ctx.t('warden.fields.name'),
      pinned: true,
      render: (item) => (
        <span className="row">
          <strong>{item.name}</strong>
          {item.isBuiltIn ? <Badge tone="info">{ctx.t('warden.pages.roles.builtIn')}</Badge> : null}
        </span>
      ),
    },
    { key: 'description', label: ctx.t('warden.fields.description'), render: (item) => item.description || ctx.t('warden.common.none') },
    id(ctx),
    created(ctx),
  ],
  fields: [
    { name: 'name', labelKey: 'warden.fields.name', type: 'text', required: true, unique: true },
    { name: 'description', labelKey: 'warden.fields.description', type: 'textarea' },
  ],
  rowActions: (item, ctx) => [
    {
      key: 'clone',
      label: ctx.t('warden.actions.clone'),
      hidden: !ctx.allows('tenantAdmin'),
      onClick: () =>
        ctx.openDialog(
          <PromptDialog
            title={ctx.t('warden.confirm.cloneTitle', { name: item.name })}
            help={ctx.t('warden.confirm.cloneMessage', { name: item.name })}
            label={ctx.t('warden.fields.name')}
            initialValue={ctx.t('warden.pages.roles.cloneName', { name: item.name })}
            actionLabel={ctx.t('warden.actions.clone')}
            onClose={() => ctx.openDialog(null)}
            run={async (name) => {
              await ctx.api.cloneRole(ctx.tenantId, item.id, { name, description: item.description || undefined });
              ctx.openDialog(null);
              ctx.notify(ctx.t('warden.toasts.cloned'), 'success');
              await ctx.reload();
            }}
          />,
        ),
    },
  ],
};

export const permissionsConfig = {
  id: 'permissions',
  collection: 'permissions',
  tenantScoped: true,
  routeLabel: '/v1.0/tenants/{tenantGuid}/permissions',
  titleOf: (item) => item?.name,
  defaultOrdering: 'NameAscending',
  defaults: { permissionType: 'Permit', resourceTypes: [], operationTypes: ['Read'] },
  uniqueFields: ['name'],
  columns: (ctx) => [
    { key: 'name', label: ctx.t('warden.fields.name'), pinned: true, render: (item) => <strong>{item.name}</strong> },
    {
      key: 'permissionType',
      label: ctx.t('warden.fields.effect'),
      render: (item) => (
        <Badge tone={String(item.permissionType).toLowerCase() === 'deny' ? 'danger' : 'success'}>{enumLabel(ctx.t, 'permissionType', item.permissionType)}</Badge>
      ),
    },
    { key: 'resourceTypes', label: ctx.t('warden.fields.resourceTypes'), render: (item) => enumList(ctx.t, ctx.formatters, 'resourceType', item.resourceTypes) },
    { key: 'operationTypes', label: ctx.t('warden.fields.operationTypes'), render: (item) => enumList(ctx.t, ctx.formatters, 'operationType', item.operationTypes) },
    id(ctx),
    created(ctx),
  ],
  fields: [
    { name: 'name', labelKey: 'warden.fields.name', type: 'text', required: true, unique: true },
    { name: 'permissionType', labelKey: 'warden.fields.effect', type: 'select', required: true, enumFamily: 'permissionType', options: options(['Permit', 'Deny']), helpKey: 'warden.help.effect' },
    { name: 'resourceTypes', labelKey: 'warden.fields.resourceTypes', type: 'multiselect', required: true, enumFamily: 'resourceType', options: options(RESOURCE_TYPES) },
    { name: 'operationTypes', labelKey: 'warden.fields.operationTypes', type: 'multiselect', required: true, enumFamily: 'operationType', options: options(OPERATION_TYPES), helpKey: 'warden.help.operationTypes' },
  ],
};

export const rolePermissionsConfig = {
  id: 'rolePermissions',
  collection: 'rolePermissionMaps',
  tenantScoped: true,
  routeLabel: '/v1.0/tenants/{tenantGuid}/rolepermissionmaps',
  titleOf: (item) => item?.id,
  editable: () => false,
  duplicable: false,
  columns: (ctx) => [
    idColumn(ctx, 'roleId', 'warden.fields.role', { pinned: true }),
    idColumn(ctx, 'permissionId', 'warden.fields.permission'),
    id(ctx),
    created(ctx),
  ],
  fields: [
    { name: 'roleId', labelKey: 'warden.fields.role', type: 'text', required: true, mono: true, helpKey: 'warden.help.roleId' },
    { name: 'permissionId', labelKey: 'warden.fields.permission', type: 'text', required: true, mono: true, helpKey: 'warden.help.permissionId' },
  ],
};

const scopeColumns = (ctx) => [
  { key: 'resourceScope', label: ctx.t('warden.fields.scope'), render: (item) => enumLabel(ctx.t, 'scope', item.resourceScope) },
  idColumn(ctx, 'resourceId', 'warden.fields.resource'),
];
const scopeFields = [
  { name: 'resourceScope', labelKey: 'warden.fields.scope', type: 'select', required: true, enumFamily: 'scope', options: options(SCOPES) },
  { name: 'resourceId', labelKey: 'warden.fields.resource', type: 'text', mono: true, helpKey: 'warden.help.resourceId' },
];
const roleColumn = (ctx) => ({ key: 'role', label: ctx.t('warden.fields.role'), render: (item) => item.roleName || <CopyableId value={item.roleId} /> });
const roleFields = [
  { name: 'roleId', labelKey: 'warden.fields.role', type: 'text', mono: true, helpKey: 'warden.help.roleIdOrName' },
  { name: 'roleName', labelKey: 'warden.fields.roleName', type: 'text' },
];

export const userRoleAssignmentsConfig = {
  id: 'userRoleAssignments',
  collection: 'userRoleAssignments',
  tenantScoped: true,
  routeLabel: '/v1.0/tenants/{tenantGuid}/userroleassignments',
  titleOf: (item) => item?.id,
  defaults: { resourceScope: 'Tenant', inheritsToChildren: true },
  columns: (ctx) => [idColumn(ctx, 'userId', 'warden.fields.user', { pinned: true }), roleColumn(ctx), ...scopeColumns(ctx), id(ctx), created(ctx)],
  fields: [
    { name: 'userId', labelKey: 'warden.fields.user', type: 'text', required: true, mono: true },
    ...roleFields,
    ...scopeFields,
    { name: 'inheritsToChildren', labelKey: 'warden.fields.inheritsToChildren', type: 'checkbox', defaultValue: true },
  ],
};

export const userRoleMapsConfig = {
  id: 'userRoleMaps',
  collection: 'userRoleMaps',
  tenantScoped: true,
  routeLabel: '/v1.0/tenants/{tenantGuid}/userrolemaps',
  titleOf: (item) => item?.id,
  editable: () => false,
  duplicable: false,
  columns: (ctx) => [idColumn(ctx, 'userId', 'warden.fields.user', { pinned: true }), idColumn(ctx, 'roleId', 'warden.fields.role'), id(ctx), created(ctx)],
  fields: [
    { name: 'userId', labelKey: 'warden.fields.user', type: 'text', required: true, mono: true },
    { name: 'roleId', labelKey: 'warden.fields.role', type: 'text', required: true, mono: true },
  ],
};

export const credentialScopeAssignmentsConfig = {
  id: 'credentialScopeAssignments',
  collection: 'credentialScopeAssignments',
  tenantScoped: true,
  routeLabel: '/v1.0/tenants/{tenantGuid}/credentialscopeassignments',
  titleOf: (item) => item?.id,
  defaults: { resourceScope: 'Tenant' },
  columns: (ctx) => [idColumn(ctx, 'credentialId', 'warden.fields.credential', { pinned: true }), roleColumn(ctx), ...scopeColumns(ctx), id(ctx), created(ctx)],
  fields: [{ name: 'credentialId', labelKey: 'warden.fields.credential', type: 'text', required: true, mono: true }, ...roleFields, ...scopeFields],
};

export const sessionsConfig = {
  id: 'sessions',
  collection: 'sessions',
  tenantScoped: true,
  routeLabel: '/v1.0/tenants/{tenantGuid}/sessions',
  titleOf: (item) => item?.id,
  editable: () => false,
  duplicable: false,
  deleteBlocked: (item, ctx) => {
    if (item.revokedUtc) return ctx.t('warden.bulk.revoked');
    const own = ctx.auth.whoami?.sessionId || ctx.auth.session?.sessionId;
    return own && item.id === own ? ctx.t('warden.bulk.ownSession') : null;
  },
  deleteLabelKey: 'warden.actions.revoke',
  bulkLabelKey: 'warden.bulk.revokeSelected',
  bulkConfirmKey: 'warden.bulk.revokeConfirm',
  bulkDoneKey: 'warden.bulk.revokedCount',
  columns: (ctx) => [
    { key: 'principal', label: ctx.t('warden.fields.principal'), pinned: true, render: (item) => <CopyableId value={item.userId || item.credentialId || item.administratorId} /> },
    { key: 'principalType', label: ctx.t('warden.fields.principalType'), render: (item) => enumLabel(ctx.t, 'principalType', item.principalType) },
    { key: 'authScheme', label: ctx.t('warden.fields.scheme'), render: (item) => enumLabel(ctx.t, 'authScheme', item.authScheme) },
    mono(ctx, 'sourceIp', 'warden.fields.sourceIp'),
    { key: 'lastUsedUtc', label: ctx.t('warden.fields.lastUsed'), render: (item) => (item.lastUsedUtc ? ctx.formatters.relative(item.lastUsedUtc) : ctx.t('warden.common.never')) },
    { key: 'expiresUtc', label: ctx.t('warden.fields.expires'), render: (item) => ctx.formatters.dateTime(item.expiresUtc) },
    {
      key: 'state',
      label: ctx.t('warden.fields.status'),
      render: (item) => (item.revokedUtc ? <Badge tone="neutral">{ctx.t('warden.pages.sessions.revoked')}</Badge> : <Badge tone="success">{ctx.t('warden.common.active')}</Badge>),
    },
    id(ctx),
    created(ctx),
  ],
  fields: [
    { name: 'principalType', labelKey: 'warden.fields.principalType', type: 'text', enumFamily: 'principalType' },
    { name: 'authScheme', labelKey: 'warden.fields.scheme', type: 'text', enumFamily: 'authScheme' },
    { name: 'userId', labelKey: 'warden.fields.user', type: 'text', mono: true },
    { name: 'credentialId', labelKey: 'warden.fields.credential', type: 'text', mono: true },
    { name: 'sourceIp', labelKey: 'warden.fields.sourceIp', type: 'text', mono: true },
    { name: 'userAgent', labelKey: 'warden.fields.userAgent', type: 'text' },
    { name: 'revocationReason', labelKey: 'warden.fields.revocationReason', type: 'text' },
  ],
};

/** Audit for one tenant, or across every tenant for a system administrator with none chosen. */
export function auditConfig(allTenants) {
  return {
    id: 'audit',
    collection: allTenants ? 'auditAll' : 'audit',
    tenantScoped: !allTenants,
    routeLabel: allTenants ? '/v1.0/audit' : '/v1.0/tenants/{tenantGuid}/audit',
    permissions: { create: 'nobody', update: 'nobody', remove: allTenants ? 'globalAdmin' : 'tenantAdmin' },
    titleOf: (item) => item?.id,
    editable: () => false,
    duplicable: false,
    // FP29.3: identical denials share a row.
    groupRows: groupDenials,
    groupCount: denialCount,
    groupColumn: 'eventType',
    filterFields: [
      { name: 'eventType', labelKey: 'warden.fields.event', options: AUDIT_EVENTS, enumFamily: 'auditEvent', allKey: 'warden.pages.audit.anyEvent' },
      { name: 'principalId', labelKey: 'warden.fields.principal', mono: true },
      // S22.5: the protocol, the request type (the logical operation; the S3 names are in each label), and the status.
      { name: 'protocol', labelKey: 'warden.fields.protocol', options: PROTOCOLS, enumFamily: 'protocol' },
      { name: 'requestType', labelKey: 'warden.fields.requestType', options: S3_REQUEST_TYPES.map((entry) => ({ value: entry.value, label: requestTypeLabel(entry) })) },
      { name: 'statusCode', labelKey: 'warden.fields.statusCode', options: S3_STATUS_CODES.map((entry) => ({ value: String(entry.code), label: statusLabel(entry) })) },
      ...(allTenants ? [{ name: 'tenantId', labelKey: 'warden.fields.tenant', mono: true }] : []),
    ],
    columns: (ctx) => [
      {
        key: 'createdUtc',
        label: ctx.t('warden.fields.when'),
        pinned: true,
        render: (item) => <span title={ctx.formatters.dateTime(item.createdUtc)}>{ctx.formatters.relative(item.createdUtc)}</span>,
      },
      { key: 'eventType', label: ctx.t('warden.fields.event'), render: (item) => enumLabel(ctx.t, 'auditEvent', item.eventType) },
      idColumn(ctx, 'principalId', 'warden.fields.principal'),
      {
        key: 'outcome',
        label: ctx.t('warden.fields.outcome'),
        render: (item) =>
          item.authorizationResult ? enumLabel(ctx.t, 'authorizationResult', item.authorizationResult) : item.authenticationResult ? enumLabel(ctx.t, 'authenticationResult', item.authenticationResult) : ctx.t('warden.common.none'),
      },
      { key: 'urlPath', label: ctx.t('warden.fields.path'), cellClass: 'mono', render: (item) => (item.httpMethod ? `${item.httpMethod} ${item.urlPath || ''}` : item.urlPath || ctx.t('warden.common.none')) },
      { key: 'requestType', label: ctx.t('warden.fields.requestType'), cellClass: 'mono', defaultHidden: true, render: (item) => item.requestType || ctx.t('warden.common.none') },
      { key: 'statusCode', label: ctx.t('warden.fields.statusCode'), defaultHidden: true, render: (item) => item.statusCode ?? ctx.t('warden.common.none') },
      { key: 'protocol', label: ctx.t('warden.fields.protocol'), defaultHidden: true, render: (item) => (item.protocol ? enumLabel(ctx.t, 'protocol', item.protocol) : ctx.t('warden.common.none')) },
      idColumn(ctx, 'tenantId', 'warden.fields.tenant', { defaultHidden: !allTenants }),
      mono(ctx, 'sourceIp', 'warden.fields.sourceIp', { defaultHidden: true }),
      { key: 'denialReason', label: ctx.t('warden.fields.reason'), defaultHidden: true, render: (item) => item.denialReason || item.bypassReason || ctx.t('warden.common.none') },
    ],
    fields: [
      { name: 'eventType', labelKey: 'warden.fields.event', type: 'text', enumFamily: 'auditEvent' },
      { name: 'principalType', labelKey: 'warden.fields.principalType', type: 'text', enumFamily: 'principalType' },
      { name: 'principalId', labelKey: 'warden.fields.principal', type: 'text', mono: true },
      { name: 'tenantId', labelKey: 'warden.fields.tenant', type: 'text', mono: true },
      { name: 'resourceId', labelKey: 'warden.fields.resource', type: 'text', mono: true },
      { name: 'requestType', labelKey: 'warden.fields.requestType', type: 'text' },
      { name: 'httpMethod', labelKey: 'warden.fields.method', type: 'text' },
      { name: 'urlPath', labelKey: 'warden.fields.path', type: 'text', mono: true },
      { name: 'statusCode', labelKey: 'warden.fields.statusCode', type: 'text' },
      { name: 'statusDescription', labelKey: 'warden.fields.statusDescription', type: 'text' },
      { name: 'details', labelKey: 'warden.fields.details', type: 'text', mono: true },
      { name: 'protocol', labelKey: 'warden.fields.protocol', type: 'text', enumFamily: 'protocol' },
      { name: 'authenticationResult', labelKey: 'warden.fields.authenticationResult', type: 'text', enumFamily: 'authenticationResult' },
      { name: 'authorizationResult', labelKey: 'warden.fields.authorizationResult', type: 'text', enumFamily: 'authorizationResult' },
      { name: 'requiredPermission', labelKey: 'warden.fields.requiredPermission', type: 'text', mono: true },
      { name: 'denialReason', labelKey: 'warden.fields.reason', type: 'text' },
      { name: 'requestId', labelKey: 'warden.fields.requestId', type: 'text', mono: true },
      { name: 'correlationId', labelKey: 'warden.fields.correlationId', type: 'text', mono: true },
      { name: 'sourceIp', labelKey: 'warden.fields.sourceIp', type: 'text', mono: true },
    ],
    headerActions: (ctx) =>
      ctx.allows(allTenants ? 'globalAdmin' : 'tenantAdmin') ? (
        <button
          type="button"
          className="button-secondary"
          onClick={() =>
            confirmThen(ctx, {
              titleKey: 'warden.confirm.pruneTitle',
              messageKey: 'warden.confirm.pruneMessage',
              values: { days: 30 },
              confirmKey: 'warden.actions.prune',
              successKey: 'warden.toasts.pruned',
              action: () => ctx.api.pruneAudit(allTenants ? null : ctx.tenantId, new Date(Date.now() - 30 * 86_400_000).toISOString()),
            })
          }
        >
          {ctx.t('warden.actions.prune')}
        </button>
      ) : null,
  };
}
