/**
 * Models for PepperX.Warden's management API (see {@link WardenManagementClient}).
 *
 * Every type is prefixed with `Warden` so it never clashes with the PepperX data-plane types. Records use Warden's
 * camelCase field names; timestamps (fields ending in `Utc`) are parsed into `Date` objects. Warden leaves null fields
 * out of its answers, so nullable fields are optional. Enumerations are typed as the values the server sends today,
 * but any other string is accepted so a newer server never breaks parsing.
 */

import type { FileStateRange } from './file-holds.js';

// ------------------------------------------------------------------------------------- enumerations

/** Sort order of an enumeration. */
export type WardenEnumerationOrder = 'createdAscending' | 'createdDescending' | 'nameAscending' | 'nameDescending' | (string & {});

/** How a credential authenticates. */
export type WardenAuthMode = 'directHeader' | 'signedRequest' | 'sessionExchange' | 'hybrid' | (string & {});

/** The kind of caller. */
export type WardenPrincipalType = 'administrator' | 'user' | 'credential' | (string & {});

/** Whether a grant covers the whole tenant or one resource. */
export type WardenResourceScope = 'tenant' | 'resource' | (string & {});

/** Whether a permission allows or denies. */
export type WardenPermissionType = 'permit' | 'deny' | (string & {});

/** Resource types a permission names. */
export type WardenResourceType =
  | 'all'
  | 'account'
  | 'tenant'
  | 'admin'
  | 'user'
  | 'credential'
  | 'session'
  | 'role'
  | 'permission'
  | 'assignment'
  | 'audit'
  | 'container'
  | 'object'
  | 'searchIndex'
  | 'channel'
  | 'backup'
  | 'analytics'
  | 'requestHistory'
  | 'node'
  | 'proxy'
  | 'settings'
  | 'objectVersion'
  | 'script'
  | 'snapshot'
  | 'snapshotContent'
  | (string & {});

/** Operation types a permission names. */
export type WardenOperationType = 'all' | 'create' | 'read' | 'write' | 'update' | 'delete' | 'execute' | 'admin' | (string & {});

/** Who may choose a protection policy, system administrators aside. */
export type WardenPublicationScope = 'none' | 'all' | 'tenants' | (string & {});

/** State of a container in Warden's registry. */
export type WardenContainerState = 'provisioning' | 'active' | 'deleting' | (string & {});

/** The protocol a request arrived on. */
export type WardenProtocol = 'management' | 'rest' | 's3' | 'webSocket' | 'mcpHttp' | 'mcpTcp' | 'resp' | 'nfs' | 'smb' | (string & {});

/** How a request authenticated, for example `accessKeySignature`, `clientCertificate` and `kerberos` on NFS, or `ntlmAccessKey` and `ntlmSmbPassword` on SMB. */
export type WardenAuthScheme =
  | 'bearerToken'
  | 'xToken'
  | 'passwordHeaders'
  | 'accessKeySecret'
  | 'accessKeySignature'
  | 'adminApiKey'
  | 'clientCertificate'
  | 'kerberos'
  | 'ntlmAccessKey'
  | 'ntlmSmbPassword'
  | (string & {});

/** Whether a tenant accepts an NFS authentication method: not at all, as one choice, or as the only one. */
export type WardenFileAuthMode = 'off' | 'allowed' | 'required' | (string & {});

/** A Kerberos protection level for NFS: authentication only, with integrity, or with privacy (encryption). */
export type WardenKerberosFlavor = 'krb5' | 'krb5i' | 'krb5p' | (string & {});

/** An NFS authentication method a system can allow: mutual TLS with a client certificate, or Kerberos. */
export type WardenNfsAuthMethod = 'tls' | 'kerberos' | (string & {});

/**
 * An SMB sign-in method a system can allow: a credential's access key and secret key, a user's ID and SMB password, or
 * Kerberos (not available in this version of Warden).
 */
export type WardenSmbAuthMethod = 'accessKey' | 'password' | 'kerberos' | (string & {});

/** A tenant's encryption policy for SMB 3, `preferred` unless the tenant changes it. SMB 2 sessions are signed and never encrypted. */
export type WardenSmbEncryption = 'off' | 'preferred' | 'required' | (string & {});

/**
 * How a Kerberos principal without an explicit mapping finds its user: never (`explicit`), by the user whose email is
 * the whole principal (`principalAsEmail`), or by the user whose email is `name@mappingDomain` (`nameAtDomain`).
 */
export type WardenPrincipalMappingRule = 'explicit' | 'principalAsEmail' | 'nameAtDomain' | (string & {});

/** Kind of a reconciliation finding. */
export type WardenReconcileFindingKind =
  | 'orphaned'
  | 'missingBackend'
  | 'provisionCompleted'
  | 'provisionRolledBack'
  | 'deleteCompleted'
  | 'deleteRolledBack'
  | (string & {});

/** An audit event type, for example `tenantNuked` or `authFailure`. */
export type WardenAuditEventType =
  | 'authSuccess'
  | 'authFailure'
  | 'adminApiKeyUsed'
  | 'rateLimited'
  | 'tenantConflict'
  | 'sessionIssued'
  | 'sessionRefreshed'
  | 'sessionRevoked'
  | 'sessionExpired'
  | 'logout'
  | 'credentialCreated'
  | 'credentialRotated'
  | 'credentialDisabled'
  | 'credentialEnabled'
  | 'credentialDeleted'
  | 'credentialUsed'
  | 'userCreated'
  | 'userUpdated'
  | 'userDisabled'
  | 'userDeleted'
  | 'passwordChanged'
  | 'administratorCreated'
  | 'administratorUpdated'
  | 'administratorDeleted'
  | 'tenantCreated'
  | 'tenantUpdated'
  | 'tenantDeleted'
  | 'roleCreated'
  | 'roleUpdated'
  | 'roleDeleted'
  | 'permissionCreated'
  | 'permissionUpdated'
  | 'permissionDeleted'
  | 'rolePermissionMapped'
  | 'rolePermissionUnmapped'
  | 'roleAssigned'
  | 'roleUnassigned'
  | 'credentialScopeGranted'
  | 'credentialScopeRevoked'
  | 'authorizationDenied'
  | 'authorizationBypass'
  | 'settingsChanged'
  | 'configurationWarning'
  | 'restartRequested'
  | 'containerProvisioned'
  | 'containerProvisionFailed'
  | 'containerDeleted'
  | 'containerAdopted'
  | 'containerReleased'
  | 'reconcileFinding'
  | 'auditPurged'
  | 'accountCreated'
  | 'accountUpdated'
  | 'accountDeleted'
  | 'tenantNuked'
  | 'tenantNukeIncomplete'
  | 'userNuked'
  | 'objectVersionDeleted'
  | 'scriptManaged'
  | 'containerPolicyChanged'
  | 'protectionPolicyPublished'
  | 'storageNodeStateChanged'
  | 'fileProtocolsUpdated'
  | 'fileHoldsReleased'
  | 'clientCertificateRegistered'
  | 'clientCertificateUpdated'
  | 'clientCertificateRemoved'
  | 'kerberosRealmCreated'
  | 'kerberosRealmUpdated'
  | 'kerberosRealmDeleted'
  | 'kerberosKeytabUploaded'
  | 'kerberosKeytabRemoved'
  | 'kerberosPrincipalMapped'
  | 'kerberosPrincipalUnmapped'
  | 'posixIdsChanged'
  | 'smbPasswordSet'
  | 'smbPasswordRemoved'
  | 'containerFileAccessUpdated'
  | (string & {});

// ------------------------------------------------------------------------------------- paging

/** Paging and filtering for `POST <collection>/enumerate`. */
export interface WardenEnumerationQuery {
  /** Records per page, 1 to 1000. */
  maxResults?: number;
  /** Records to skip before the first one returned. */
  skip?: number;
  /** The `continuationToken` of the previous page. */
  continuationToken?: string;
  ordering?: WardenEnumerationOrder;
  createdAfterUtc?: Date | string;
  createdBeforeUtc?: Date | string;
  /** Free-text filter on the record's name or email. */
  search?: string;
}

/** Paging for `GET <collection>` (sent as query parameters). */
export interface WardenListQuery {
  maxResults?: number;
  skip?: number;
  continuationToken?: string;
  ordering?: WardenEnumerationOrder;
  search?: string;
}

/** One page of records. */
export interface WardenEnumerationResult<T> {
  success: boolean;
  maxResults: number;
  skip: number;
  /** Pass back to read the next page; null on the last page. */
  continuationToken?: string | null;
  endOfResults: boolean;
  totalRecords: number;
  recordsRemaining: number;
  totalMs: number;
  objects: T[];
}

// ------------------------------------------------------------------------------------- health

/** `GET /v1.0/api/health`. */
export interface WardenHealth {
  status: string;
  product: string;
  version: string;
  startTimeUtc?: Date | null;
  uptimeMs: number;
}

/** One readiness check. */
export interface WardenReadinessCheck {
  name: string;
  ready: boolean;
  detail?: string | null;
  degraded: boolean;
  durationMs: number;
}

/** `GET /v1.0/api/ready` (returned on 503 too). */
export interface WardenReadiness {
  ready: boolean;
  draining: boolean;
  timestampUtc?: Date | null;
  checks: WardenReadinessCheck[];
}

// ------------------------------------------------------------------------------------- system records

/** An account: the top-level owner of tenants and administrators. */
export interface WardenAccount {
  id: string;
  name: string;
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create or update an account. Fields left unset keep their values on update. */
export interface WardenAccountRequest {
  name?: string;
  active?: boolean;
}

/** A system administrator. */
export interface WardenAdministrator {
  id: string;
  accountId: string;
  firstName?: string | null;
  lastName?: string | null;
  email: string;
  telephone?: string | null;
  additionalData?: string | null;
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create or update an administrator. */
export interface WardenAdministratorRequest {
  accountId?: string;
  firstName?: string;
  lastName?: string;
  email?: string;
  password?: string;
  telephone?: string;
  active?: boolean;
}

/** A tenant. */
export interface WardenTenant {
  id: string;
  /** The owning account; absent when the tenant has none. */
  accountId?: string | null;
  parentId?: string | null;
  name: string;
  region?: string | null;
  s3BaseDomain?: string | null;
  restBaseDomain?: string | null;
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create or update a tenant. */
export interface WardenTenantRequest {
  name?: string;
  accountId?: string;
  parentId?: string;
  region?: string;
  restBaseDomain?: string;
  s3BaseDomain?: string;
  active?: boolean;
}

/** A container Warden could not delete during a tenant nuke. */
export interface WardenNukeRemainingContainer {
  containerId: string;
  name: string;
  backendName: string;
  state: WardenContainerState;
  reason?: string | null;
}

/** What a tenant nuke deleted. */
export interface WardenTenantNukeResult {
  tenantId: string;
  tenantName: string;
  /** False when some containers remain (the server then answers 503 `TenantNukeIncomplete`). */
  completed: boolean;
  containersDeleted: number;
  remainingContainers: WardenNukeRemainingContainer[];
  /** Nodes on which the scripts and function libraries could not be removed yet, with the reason. Absent before 0.4.0. */
  scriptFailures?: string[];
  respIndexesDeleted: number;
  usersDeleted: number;
  credentialsDeleted: number;
  sessionsDeleted: number;
  rolesDeleted: number;
  permissionsDeleted: number;
  rolePermissionMapsDeleted: number;
  userRoleAssignmentsDeleted: number;
  userRoleMapsDeleted: number;
  credentialScopeAssignmentsDeleted: number;
  requestHistoryDeleted: number;
  auditRecordsDeleted: number;
  auditRecordId?: string | null;
}

// ------------------------------------------------------------------------------------- tenant records

/** A user in a tenant. */
export interface WardenUser {
  id: string;
  tenantId: string;
  firstName?: string | null;
  lastName?: string | null;
  email: string;
  /** A system administrator; only system administrators may grant it. */
  isAdmin: boolean;
  /** Administers its tenant. */
  isTenantAdmin: boolean;
  /** POSIX uid NFS clients see as the owner of what it creates; null until allocated. */
  posixUid?: number | null;
  /** POSIX gid; null until allocated. */
  posixGid?: number | null;
  /** When the user's SMB password was last set; null when it has none. The password is never returned. */
  smbPasswordSetUtc?: Date | null;
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create or update a user. */
export interface WardenUserRequest {
  firstName?: string;
  lastName?: string;
  email?: string;
  password?: string;
  isAdmin?: boolean;
  isTenantAdmin?: boolean;
  /** POSIX uid, 1000 to 2147483646 and not 65534, unique in the tenant; unset keeps it (allocated on create). */
  posixUid?: number;
  /** POSIX gid, 1000 to 2147483646 and not 65534; unset keeps it. */
  posixGid?: number;
  active?: boolean;
}

/** What a user nuke deleted. */
export interface WardenUserNukeResult {
  tenantId: string;
  userId: string;
  email: string;
  credentialsDeleted: number;
  credentialScopeAssignmentsDeleted: number;
  sessionsDeleted: number;
  userRoleAssignmentsDeleted: number;
  userRoleMapsDeleted: number;
  requestHistoryDeleted: number;
  auditRecordId?: string | null;
}

/** A credential (access key). Its secret key is shown only when it is created or rotated. */
export interface WardenCredential {
  id: string;
  tenantId: string;
  userId: string;
  name?: string | null;
  accessKey: string;
  secretKeyLast4?: string | null;
  authMode: WardenAuthMode;
  lastUsedUtc?: Date | null;
  expiresUtc?: Date | null;
  /** POSIX uid NFS clients see as the owner of what it creates; null until allocated. */
  posixUid?: number | null;
  /** POSIX gid; null until allocated. */
  posixGid?: number | null;
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create or update a credential. */
export interface WardenCredentialRequest {
  userId?: string;
  name?: string;
  authMode?: WardenAuthMode;
  expiresUtc?: Date | string;
  /** POSIX uid, 1000 to 2147483646 and not 65534, unique in the tenant; unset keeps it (allocated on create). */
  posixUid?: number;
  /** POSIX gid, 1000 to 2147483646 and not 65534; unset keeps it. */
  posixGid?: number;
  active?: boolean;
}

/** A credential with its secret key, returned once by create and rotate. */
export interface WardenCredentialSecret {
  credential: WardenCredential;
  secretKey: string;
}

/** A session issued by `POST /v1.0/token`. */
export interface WardenSession {
  id: string;
  tenantId?: string | null;
  accountId?: string | null;
  administratorId?: string | null;
  userId?: string | null;
  credentialId?: string | null;
  principalType: WardenPrincipalType;
  authScheme?: WardenAuthScheme | null;
  sourceIp?: string | null;
  userAgent?: string | null;
  expiresUtc?: Date | null;
  lastUsedUtc?: Date | null;
  revokedUtc?: Date | null;
  revocationReason?: string | null;
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** A role. */
export interface WardenRole {
  id: string;
  tenantId: string;
  name: string;
  description?: string | null;
  isBuiltIn: boolean;
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create, update, or clone a role. */
export interface WardenRoleRequest {
  name?: string;
  description?: string;
  active?: boolean;
}

/** A permission: a permit or deny rule over resource and operation types. */
export interface WardenPermission {
  id: string;
  tenantId: string;
  name: string;
  permissionType: WardenPermissionType;
  resourceTypes: WardenResourceType[];
  operationTypes: WardenOperationType[];
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create or update a permission. */
export interface WardenPermissionRequest {
  name?: string;
  permissionType?: WardenPermissionType;
  resourceTypes?: WardenResourceType[];
  operationTypes?: WardenOperationType[];
  active?: boolean;
}

/** Maps a permission into a role. */
export interface WardenRolePermissionMap {
  id: string;
  tenantId: string;
  roleId: string;
  permissionId: string;
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create or update a role-permission map. */
export interface WardenRolePermissionMapRequest {
  roleId?: string;
  permissionId?: string;
  active?: boolean;
}

/** Assigns a role to a user, for the whole tenant or one resource. */
export interface WardenUserRoleAssignment {
  id: string;
  tenantId: string;
  userId: string;
  roleId?: string | null;
  roleName?: string | null;
  resourceScope: WardenResourceScope;
  resourceId?: string | null;
  inheritsToChildren: boolean;
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create or update a user role assignment. `roleName` may name a built-in role instead of `roleId`. */
export interface WardenUserRoleAssignmentRequest {
  userId?: string;
  roleId?: string;
  roleName?: string;
  resourceScope?: WardenResourceScope;
  resourceId?: string;
  inheritsToChildren?: boolean;
  active?: boolean;
}

/** Maps a user to a role. */
export interface WardenUserRoleMap {
  id: string;
  tenantId: string;
  userId: string;
  roleId: string;
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create or update a user role map. */
export interface WardenUserRoleMapRequest {
  userId?: string;
  roleId?: string;
  active?: boolean;
}

/** Grants a credential a role (a credential's rights are also capped by its owner's). */
export interface WardenCredentialScopeAssignment {
  id: string;
  tenantId: string;
  credentialId: string;
  roleId?: string | null;
  roleName?: string | null;
  resourceScope: WardenResourceScope;
  resourceId?: string | null;
  resourceTypes?: WardenResourceType[] | null;
  operationTypes?: WardenOperationType[] | null;
  isProtected: boolean;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create or update a credential scope assignment. */
export interface WardenCredentialScopeAssignmentRequest {
  credentialId?: string;
  roleId?: string;
  roleName?: string;
  resourceScope?: WardenResourceScope;
  resourceId?: string;
  resourceTypes?: WardenResourceType[];
  operationTypes?: WardenOperationType[];
  active?: boolean;
}

/** One effective grant. */
export interface WardenPermissionSummary {
  name: string;
  type: WardenPermissionType;
  resourceTypes: WardenResourceType[];
  operationTypes: WardenOperationType[];
  scope: WardenResourceScope;
  resourceId?: string | null;
  role?: string | null;
}

/** A user's or credential's effective permissions. */
export interface WardenEffectivePermissions {
  tenantId: string;
  principalType: WardenPrincipalType;
  principalId: string;
  fullAccess: boolean;
  bypass?: string | null;
  roles: string[];
  permissions: WardenPermissionSummary[];
}

/** How NFS and SMB clients may use a container. It only takes away: tenant settings and roles still decide. */
export interface WardenContainerFileAccess {
  /** Offered over NFS. Default true. */
  nfs: boolean;
  /** Offered over SMB. Default true. */
  smb: boolean;
  /** Every NFS and SMB client may only read, administrators included. Default false. */
  readOnly: boolean;
}

/** A container in Warden's frontend registry. */
export interface WardenContainer {
  id: string;
  tenantId: string;
  name: string;
  backendName: string;
  createdBy?: string | null;
  state: WardenContainerState;
  respIndex?: number | null;
  /** Absent from a Warden that does not know the setting. */
  fileAccess?: WardenContainerFileAccess;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** A protection policy that a tenant may choose for its containers. */
export interface WardenTenantProtectionPolicy {
  /** For `ProtectionPolicyId` when a container is created, and `PolicyId` of its protection. */
  id: string;
  name: string;
  scheme: 'replication' | 'erasureCoding' | (string & {});
  /** Copies, or absent with erasure coding. */
  copies?: number | null;
  /** Data shards, or absent with copies. */
  dataShards?: number | null;
  /** Parity shards, or absent with copies. */
  parityShards?: number | null;
  /** What two shards of an object never share. */
  failureDomainLevel: 'zone' | 'rack' | 'host' | (string & {});
  /** Bytes stored for each byte of data. */
  storageOverhead: number;
  /** Whether containers that name no policy follow this one. */
  isDefault: boolean;
  /** Whether the storage can hold the policy at the moment. */
  available: boolean;
}

/** Which tenants may choose a protection policy. */
export interface WardenProtectionPolicyPublication {
  policyId: string;
  policyName: string;
  scope: WardenPublicationScope;
  /** The tenants, when `scope` is `tenants`. */
  tenantIds: string[];
}

/** Body of `PUT /v1.0/protection-policies/{policyId}/publication`. */
export interface WardenProtectionPolicyPublicationRequest {
  scope: WardenPublicationScope;
  /** 1 to 1000 tenants, when `scope` is `tenants`. */
  tenantIds?: string[];
}

// ------------------------------------------------------------------------------------- file protocols

/** A tenant's NFS settings. */
export interface WardenNfsTenantSettings {
  /** Whether the tenant offers NFS. Default false. */
  enabled: boolean;
  /** Mutual TLS with a client certificate registered on a credential. */
  tls: WardenFileAuthMode;
  /** Kerberos (RPCSEC_GSS) with a principal of one of the tenant's realms. */
  kerberos: WardenFileAuthMode;
  /** The weakest Kerberos flavor accepted. */
  kerberosMinimumFlavor: WardenKerberosFlavor;
  /** Read-only: the flavors accepted, from the minimum up; empty when Kerberos is off. */
  kerberosFlavors: WardenKerberosFlavor[];
}

/** A tenant's SMB settings. Guest and anonymous sessions are never accepted. */
export interface WardenSmbTenantSettings {
  /** Whether the tenant offers SMB. Default false. */
  enabled: boolean;
  /** Access key as the user name, secret key as the password. */
  accessKey: boolean;
  /** User ID as the user name, SMB password as the password. */
  password: boolean;
  /** A Kerberos ticket. A Warden whose `system.smbKerberosAvailable` is false refuses to turn it on. */
  kerberos: boolean;
  /** Default `preferred`. */
  encryption: WardenSmbEncryption;
}

/** What the system allows for file protocols (read-only). */
export interface WardenFileProtocolLimits {
  /** Whether Warden's NFS listener is enabled (`dataPlane.nfs.enabled`). */
  nfsListening: boolean;
  /** The NFS methods a tenant may turn on (`files.allowedNfsMethods`). */
  allowedNfsMethods: WardenNfsAuthMethod[];
  /** The host names clients mount. */
  nfsHostnames: string[];
  nfsPort: number;
  /** Whether Warden's SMB listener is enabled (`dataPlane.smb.enabled`). */
  smbListening: boolean;
  /** The SMB sign-in methods a tenant may turn on (`files.allowedSmbMethods`). */
  allowedSmbMethods: WardenSmbAuthMethod[];
  /** Whether this version of Warden can accept Kerberos over SMB. */
  smbKerberosAvailable: boolean;
  /** The host names SMB clients connect to. */
  smbHostnames: string[];
  smbPort: number;
  /** The lowest SMB dialect accepted, for example `2.0.2`. */
  smbMinDialect: string;
}

/** A tenant's file-protocol settings (`GET /v1.0/tenants/{tenantId}/file-protocols`). */
export interface WardenTenantFileProtocols {
  tenantId: string;
  nfs: WardenNfsTenantSettings;
  smb: WardenSmbTenantSettings;
  /** What the system allows; read-only. */
  system?: WardenFileProtocolLimits | null;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** How a tenant's clients connect over NFS: the settings in force. */
export interface WardenNfsConnect {
  /** Whether the tenant offers NFS with a method the system allows. */
  enabled: boolean;
  /** Whether Warden's NFS listener is on. While it is off nobody can connect. */
  listening: boolean;
  tls: WardenFileAuthMode;
  kerberos: WardenFileAuthMode;
  /** The flavors a client may mount with, weakest first; empty when Kerberos is off. */
  kerberosFlavors: WardenKerberosFlavor[];
  /** Empty when none are configured: use Warden's own. */
  hostnames: string[];
  port: number;
}

/** How a tenant's clients connect over SMB: the settings in force. */
export interface WardenSmbConnect {
  /** Whether the tenant offers SMB with a method the system allows. */
  enabled: boolean;
  /** Whether Warden's SMB listener is on. While it is off nobody can connect. */
  listening: boolean;
  accessKey: boolean;
  password: boolean;
  kerberos: boolean;
  encryption: WardenSmbEncryption;
  /** Empty when none are configured: use Warden's own. */
  hostnames: string[];
  port: number;
  /** The lowest SMB dialect accepted, for example `2.0.2`. */
  minDialect: string;
}

/** What anyone of a tenant needs to connect (`GET /v1.0/tenants/{tenantId}/file-protocols/connect`). */
export interface WardenFileProtocolsConnect {
  tenantId: string;
  nfs: WardenNfsConnect;
  smb: WardenSmbConnect;
}

/** A change to a tenant's NFS settings: fields left unset keep their values. */
export interface WardenNfsTenantSettingsRequest {
  /** Turning NFS on needs `tls` or `kerberos` other than `off`; AUTH_SYS alone is never accepted. */
  enabled?: boolean;
  tls?: WardenFileAuthMode;
  kerberos?: WardenFileAuthMode;
  kerberosMinimumFlavor?: WardenKerberosFlavor;
}

/**
 * A change to a tenant's SMB settings: fields left unset keep their values. Turning SMB on needs `accessKey` or
 * `password`.
 */
export type WardenSmbTenantSettingsRequest = Partial<WardenSmbTenantSettings>;

/** Body of `PUT /v1.0/tenants/{tenantId}/file-protocols`. */
export interface WardenTenantFileProtocolsRequest {
  nfs?: WardenNfsTenantSettingsRequest;
  smb?: WardenSmbTenantSettingsRequest;
}

/** What an NFS or SMB client holds: a file it has open, or the byte ranges one lock owner of it has locked in one file. */
export type WardenFileHoldKind = 'open' | 'lock' | (string & {});

/** File protocol that an open file or a lock belongs to. */
export type WardenFileStateProtocol = 'nfs' | 'smb' | (string & {});

/** What an open does with a file, or does not let others do with it. */
export type WardenFileShareMode = 'none' | 'read' | 'write' | 'both' | (string & {});

/**
 * What became of an open file or lock an administrator released: gone, still to be done by the server that serves the
 * client (which has the order), or still held.
 */
export type WardenFileHoldReleaseOutcome = 'released' | 'pending' | 'failed' | (string & {});

/**
 * An open file, or the locks of one lock owner in one file, that an NFS or SMB client holds in a tenant's container.
 * Warden leaves out a field that is null.
 */
export interface WardenFileHold {
  /** Identifier, to release it with. It stays the same while the client holds the file. */
  id: string;
  kind: WardenFileHoldKind;
  protocol: WardenFileStateProtocol;
  /** `nfs3`, `nfs4.0`, `nfs4.1`, `smb`, or the name a client of the state routes gave. */
  clientProtocol: string;
  /**
   * The client, to release everything it holds with. SMB clients before SMB 2.1 send none and share the ID of 32
   * zeros, which cannot be released by client.
   */
  clientId: string;
  /** Host name, address, or account, as far as the server knows it. */
  clientName?: string | null;
  /** Container, by its name in the tenant. */
  container?: string | null;
  /** The file's object ID; null for a file in a snapshot. */
  objectId?: number | null;
  /** The file's current path. */
  path?: string | null;
  /** The lock owner, or the user who opened the file. */
  owner?: string | null;
  /** What an open may do; `none` for a lock. */
  access: WardenFileShareMode;
  /** What an open keeps others from doing; `none` for a lock. */
  deny: WardenFileShareMode;
  /** The locked ranges; empty for an open. */
  ranges: FileStateRange[];
  /** The server that serves the client: a node, or a Warden. */
  instanceId: string;
  /** The node that recorded it. */
  nodeId: string;
  /** Whether that server still reports. */
  instanceLive: boolean;
  /** When the client took it. */
  sinceUtc: Date;
  /** How long ago that was, in seconds. */
  ageSeconds: number;
  /** When the client last renewed, where the protocol does that. */
  lastSeenUtc?: Date | null;
  /** When it goes away unless the client renews. */
  expiresUtc?: Date | null;
  /** The client lost its connection and may still come back for the file. */
  detached: boolean;
}

/** Filters and paging for `GET .../file-protocols/holds`, which lists the oldest first. */
export interface WardenFileHoldListQuery {
  maxResults?: number;
  skip?: number;
  continuationToken?: string;
  /** Only opens, or only locks. */
  kind?: WardenFileHoldKind;
  /** Only this protocol. */
  protocol?: WardenFileStateProtocol;
  /** Only what this client holds. */
  clientId?: string;
  /** Only what this node recorded. */
  nodeId?: string;
  /** Only files in this container of the tenant. */
  container?: string;
}

/** Filters and paging for `POST .../file-protocols/holds/enumerate`, which lists the oldest first. */
export interface WardenFileHoldQuery extends Omit<WardenFileHoldListQuery, 'container'> {
  /** Only files in these containers of the tenant. */
  containers?: string[];
}

/**
 * Release one open file or lock (`id`), or everything a client holds in the tenant's containers (`clientId`). Exactly
 * one of the two. Meant for a client that is known to be gone: nothing checks that it is. A client that is still there
 * loses its lock or open file without being asked.
 */
export interface WardenFileHoldReleaseRequest {
  /** The `id` of the open or lock to release. */
  id?: string;
  /** The `clientId` of the client whose opens and locks to release. The ID of 32 zeros is refused (400). */
  clientId?: string;
  /** Only in these containers of the tenant; left out, in all of the tenant's. An empty list is sent as it is. */
  containers?: string[];
  /** Why, for the log; up to 256 characters. */
  reason?: string;
}

/** What became of one open file or lock. */
export interface WardenFileHoldReleaseItem {
  /** The open or lock, as it was before the release. */
  hold: WardenFileHold;
  outcome: WardenFileHoldReleaseOutcome;
  /** Why it is pending or failed. */
  message?: string | null;
}

/** The answer to a release: how many opens and locks were released, are pending, or failed, and each of them. */
export interface WardenFileHoldReleaseResult {
  released: number;
  pending: number;
  failed: number;
  items: WardenFileHoldReleaseItem[];
}

/** A TLS client certificate registered on a credential, for NFS over RPC-with-TLS. */
export interface WardenClientCertificate {
  id: string;
  tenantId: string;
  credentialId: string;
  userId: string;
  name: string;
  /** SHA-256 of the certificate, 64 lowercase hex characters. */
  thumbprint: string;
  subject: string;
  issuer: string;
  serialNumber: string;
  notBeforeUtc: Date;
  notAfterUtc: Date;
  certificatePem: string;
  active: boolean;
  lastUsedUtc?: Date | null;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/**
 * Register or update a client certificate. On create `certificatePem` is required (a certificate only, never a private
 * key); on update only `name` and `active` may change.
 */
export interface WardenClientCertificateRequest {
  /** 1 to 256 characters; defaults to the subject's common name. */
  name?: string;
  certificatePem?: string;
  active?: boolean;
}

/** One key of a realm's service keytab (the key itself is never returned). */
export interface WardenKerberosKeytabEntry {
  /** For example `nfs/host.example@CORP.EXAMPLE`. */
  principal: string;
  keyVersion: number;
  encryptionType: number;
  encryptionTypeName: string;
  /** Whether Warden can use this encryption type. */
  supported: boolean;
}

/** A Kerberos realm registered by a tenant. */
export interface WardenKerberosRealm {
  id: string;
  tenantId: string;
  /** Upper case, for example `CORP.EXAMPLE`. */
  realm: string;
  kdcs: string[];
  mappingRule: WardenPrincipalMappingRule;
  /** The domain for `nameAtDomain`. */
  mappingDomain?: string | null;
  hasKeytab: boolean;
  keytabEntries: WardenKerberosKeytabEntry[];
  keytabUploadedUtc?: Date | null;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Create or update a Kerberos realm; fields left unset keep their values. */
export interface WardenKerberosRealmRequest {
  /** Required on create; cannot change. */
  realm?: string;
  /** Up to 16 KDCs. */
  kdcs?: string[];
  mappingRule?: WardenPrincipalMappingRule;
  /** Needed for `nameAtDomain`. */
  mappingDomain?: string;
  active?: boolean;
}

/** A Kerberos principal mapped to a user of the tenant. */
export interface WardenKerberosPrincipalMap {
  id: string;
  tenantId: string;
  realmId: string;
  /** The principal without its realm, for example `alice` or `host/client.example`. */
  principal: string;
  userId: string;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Map a Kerberos principal to a user. */
export interface WardenKerberosPrincipalMapRequest {
  /** The principal without its realm. */
  principal: string;
  userId: string;
}

/** A difference between Warden's registry and the node, found by reconciliation. */
export interface WardenReconcileFinding {
  kind: WardenReconcileFindingKind;
  backendName?: string | null;
  tenantId?: string | null;
  containerId?: string | null;
  name?: string | null;
  detectedUtc?: Date | null;
}

// ------------------------------------------------------------------------------------- audit

/** An audit record. */
export interface WardenAuditRecord {
  id: string;
  eventType: WardenAuditEventType;
  requestId?: string | null;
  correlationId?: string | null;
  traceId?: string | null;
  protocol?: WardenProtocol | null;
  authScheme?: WardenAuthScheme | null;
  principalType?: WardenPrincipalType | null;
  principalId?: string | null;
  sessionId?: string | null;
  tenantId?: string | null;
  resourceId?: string | null;
  userId?: string | null;
  credentialId?: string | null;
  requestType?: string | null;
  httpMethod?: string | null;
  urlPath?: string | null;
  sourceIp?: string | null;
  authenticationResult?: string | null;
  authorizationResult?: string | null;
  denialReason?: string | null;
  bypassReason?: string | null;
  requiredPermission?: string | null;
  resourceType?: string | null;
  statusCode?: number | null;
  statusDescription?: string | null;
  /** More about the event. Holds the source of a loaded function library when Warden is set to keep it. */
  details?: string | null;
  active: boolean;
  createdUtc: Date;
  lastUpdateUtc: Date;
}

/** Filters for `GET .../audit` (sent as query parameters). */
export interface WardenAuditListQuery extends WardenListQuery {
  tenantId?: string;
  eventType?: WardenAuditEventType;
  principalId?: string;
  userId?: string;
  credentialId?: string;
  sessionId?: string;
  resourceId?: string;
  requestId?: string;
  correlationId?: string;
  /** The protocol the request arrived on, for example `s3` (Warden also accepts `S3`). */
  protocol?: WardenProtocol;
  /** The record's request type, matched exactly: for example `ObjectWrite` (an S3 `PutObject`) or `ContainerCreate`. */
  requestType?: string;
  /** The HTTP status code recorded. */
  statusCode?: number;
  fromUtc?: Date | string;
  toUtc?: Date | string;
}

/** Filters and paging for `POST .../audit/enumerate` and `POST .../audit/delete`. */
export interface WardenAuditQuery extends WardenEnumerationQuery {
  tenantId?: string;
  eventTypes?: WardenAuditEventType[];
  principalId?: string;
  userId?: string;
  credentialId?: string;
  sessionId?: string;
  resourceId?: string;
  requestId?: string;
  correlationId?: string;
  protocol?: WardenProtocol;
  /** The record's request type, matched exactly: for example `ObjectWrite` (an S3 `PutObject`) or `ContainerCreate`. */
  requestType?: string;
  /** The HTTP status code recorded. */
  statusCode?: number;
  fromUtc?: Date | string;
  toUtc?: Date | string;
}

// ------------------------------------------------------------------------------------- request history

/** Filters shared by the request-history routes. */
export interface WardenRequestHistoryFilter {
  tenantId?: string;
  userId?: string;
  method?: string;
  statusCode?: number;
  pathContains?: string;
  protocol?: WardenProtocol;
  fromUtc?: Date | string;
  toUtc?: Date | string;
}

/** Filters and paging for `GET /v1.0/api/request-history` (sent as query parameters). */
export interface WardenRequestHistoryListQuery extends WardenRequestHistoryFilter {
  maxResults?: number;
  skip?: number;
  continuationToken?: string;
  ordering?: WardenEnumerationOrder;
}

/** Filters and paging for `POST /v1.0/api/request-history/enumerate`. */
export interface WardenRequestHistoryQuery extends WardenRequestHistoryFilter, WardenEnumerationQuery {}

/** One recorded request. Unknown extra fields are kept. */
export interface WardenRequestHistoryEntry {
  id: string;
  tenantId?: string | null;
  userId?: string | null;
  principalName?: string | null;
  protocol: WardenProtocol;
  method: string;
  path: string;
  url?: string | null;
  statusCode: number;
  durationMs: number;
  sourceIp?: string | null;
  requestHeaders: Record<string, string>;
  requestBody?: string | null;
  requestBodyBytes: number;
  requestBodyTruncated: boolean;
  responseHeaders: Record<string, string>;
  responseBody?: string | null;
  responseBodyBytes: number;
  responseBodyTruncated: boolean;
  createdUtc: Date;
  completedUtc?: Date | null;
  [extra: string]: unknown;
}

/** One time bucket of a request-history summary. */
export interface WardenRequestHistorySummaryBucket {
  bucketStartUtc: Date;
  bucketEndUtc: Date;
  successCount: number;
  failureCount: number;
  /** Entries that record a whole connection, included in the success and failure counts. */
  connectionCount: number;
  /** Average request latency; connection entries are left out. */
  averageDurationMs: number;
}

/** `GET /v1.0/api/request-history/summary`. */
export interface WardenRequestHistorySummary {
  totalCount: number;
  totalSuccess: number;
  totalFailure: number;
  /** Entries that record a whole connection (RESP and MCP over TCP `SESSION`, accepted WebSocket upgrades). */
  totalConnections: number;
  /** Average request latency; connection entries, whose duration is how long they were open, are left out. */
  averageDurationMs: number;
  buckets: WardenRequestHistorySummaryBucket[];
}

// ------------------------------------------------------------------------------------- settings

/** `PUT /v1.0/settings`. */
export interface WardenSettingsUpdateResult {
  /** The settings after the update, secrets masked. */
  settings: Record<string, unknown>;
  /** Settings that took effect immediately. */
  appliedLive: string[];
  /** Settings that take effect after a restart. */
  restartRequired: string[];
  warnings: string[];
  persisted: boolean;
}

/**
 * The S3 data plane's settings (`dataPlane.s3Protocol` in `GET /v1.0/settings` and `warden.json`). The whole section
 * applies live.
 */
export interface WardenS3ProtocolSettings {
  /** Regions accepted in the SigV4 credential scope. Default `["us-west-1"]`. */
  regions: string[];
  /** Service accepted in the credential scope. Default `s3`. */
  service: string;
  /** Allowed clock difference, 1 to 3600 seconds. Default 900. */
  clockSkewSeconds: number;
  /** Longest `X-Amz-Expires` of a presigned URL, 1 to 604800 seconds. Default 604800. */
  maxPresignedExpirySeconds: number;
  /** Response buffer limit for listings. Default 8 MiB. */
  listBufferLimitBytes: number;
  /** Response buffer limit for error bodies. Default 64 KiB. */
  errorBufferLimitBytes: number;
  /** Request body limit for `DeleteObjects`. Default 4 MiB. */
  deleteObjectsBodyLimitBytes: number;
  /**
   * Shared base domains for virtual-hosted requests (`{bucket}.{domain}`), normalized by Warden. An entry that is not
   * a domain name is refused with `400 InvalidSettings`, field `DataPlane.S3Protocol.BaseDomains`.
   */
  baseDomains: string[];
  /** Accept browser-based POST uploads; false refuses them with `403 AccessDenied`. Default true. */
  postObjectEnabled: boolean;
}

/** A change to the S3 data plane's settings: only the fields set are sent. */
export type WardenS3ProtocolSettingsUpdate = Partial<WardenS3ProtocolSettings>;

/** File-protocol settings (`files` in `GET /v1.0/settings`). The section applies live. */
export interface WardenFilesSettings {
  /** The NFS methods tenants may turn on. Default `["tls", "kerberos"]`. */
  allowedNfsMethods: WardenNfsAuthMethod[];
  /** The SMB sign-in methods tenants may turn on. Default `["accessKey", "password"]`. */
  allowedSmbMethods: WardenSmbAuthMethod[];
  /** Enforce POSIX mode bits on NFS. Default false. */
  enforceModeBits: boolean;
  /** First POSIX id allocated to users and credentials, 1000 to 2147483646. Default 100000. */
  posixIdFirst: number;
  /** Last POSIX id allocated. Default 2147483646. */
  posixIdLast: number;
}

/** A change to the file-protocol settings: only the fields set are sent. */
export type WardenFilesSettingsUpdate = Partial<WardenFilesSettings>;

/** PROXY protocol on a listener. */
export interface WardenProxyProtocolSettings {
  enabled: boolean;
  /** The load balancer addresses allowed to send a PROXY header. */
  trustedProxies: string[];
  /** How long to wait for the PROXY header, in milliseconds. Default 5000. */
  headerTimeoutMs: number;
}

/**
 * The NFS listener's settings (`dataPlane.nfs` in `GET /v1.0/settings`). Changes need a restart, except
 * `serverHostnames`, which applies live.
 */
export interface WardenNfsSettings {
  /** Default false. */
  enabled: boolean;
  /** Address to bind. Default `*`. */
  hostname: string;
  /** The host names clients mount (live). */
  serverHostnames: string[];
  /** Default 2049. */
  port: number;
  /** Default 20048. */
  mountPort: number;
  /** Default 32803. */
  lockManagerPort: number;
  /** Default 111; 0 turns it off. */
  rpcBindPort: number;
  /** The status monitor (NSM) port, where an NFSv3 client that restarted says so. Default 0, which picks a free port. */
  nsmPort: number;
  /** Whether that is heard over UDP too. Default false: such a message can be forged, and releases the client's locks. */
  enableNsmUdp: boolean;
  enableV3: boolean;
  enableV40: boolean;
  enableV41: boolean;
  enableV42: boolean;
  pemCertificateFile: string | null;
  pemPrivateKeyFile: string | null;
  clientCaPemFile: string | null;
  /** Default false. */
  requireTls: boolean;
  /** Default 1024. */
  maxConnections: number;
  /** Default 1048576. */
  maxIoBytes: number;
  /** 0 to 10000 milliseconds. Default 1000. */
  attributeCacheMs: number;
  /** Default 30000. */
  nodeTimeoutMs: number;
  /** Default 64. */
  nodeConnections: number;
  /** Silence after which an NFSv3 client that holds locks is checked: 0 (never) or 30 to 86400 seconds. Default 600. */
  lockClientTimeoutSeconds: number;
  /** A hidden `.snapshot` in every folder, for callers with `SnapshotContent:Read`. Default true. */
  snapshotDirectory: boolean;
  proxyProtocol: WardenProxyProtocolSettings;
}

/** A change to the NFS listener's settings: only the fields set are sent. */
export type WardenNfsSettingsUpdate = Partial<Omit<WardenNfsSettings, 'proxyProtocol'>> & {
  proxyProtocol?: Partial<WardenProxyProtocolSettings>;
};

/**
 * The SMB listener's settings (`dataPlane.smb` in `GET /v1.0/settings`). Changes need a restart, except
 * `serverHostnames`, which applies live.
 */
export interface WardenSmbSettings {
  /** Default false. */
  enabled: boolean;
  /** Address to bind. Default `*`. */
  hostname: string;
  /** The host names clients connect to (live). */
  serverHostnames: string[];
  /** Default 445, the only port Windows connects to. */
  port: number;
  /** `2.0.2` (default), `2.1`, `3.0`, `3.0.2`, or `3.1.1`. */
  minDialect: string;
  /** Default `3.1.1`. */
  maxDialect: string;
  /** Default 1024. */
  maxConnections: number;
  /** Default 30000. */
  nodeTimeoutMs: number;
  /** Default 64. */
  nodeConnections: number;
  /** Snapshots as previous versions, for callers with `SnapshotContent:Read`. Default true. */
  previousVersions: boolean;
  /** PROXY headers of a load balancer, for the client's address. */
  proxyProtocol: WardenProxyProtocolSettings;
}

/** A change to the SMB listener's settings: only the fields set are sent. */
export type WardenSmbSettingsUpdate = Partial<Omit<WardenSmbSettings, 'proxyProtocol'>> & {
  proxyProtocol?: Partial<WardenProxyProtocolSettings>;
};

/** One refused field of a `400 InvalidSettings` answer (`details[]`). */
export interface WardenFieldError {
  /** The settings path, for example `DataPlane.S3Protocol.BaseDomains`. */
  field: string;
  message: string;
}
